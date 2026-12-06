// DustinBridge v5 - dual-lane relay for Dustin RO web game + OpenKore XKoreProxy.
//
//   Role A (WS :6901):      game ──ws──> bridge ──raw TCP──> OpenKore proxy (127.0.0.1:7001)
//   Role B (raw TCP :6902): OpenKore ──raw──> bridge ──wss──> m.dustin-ro.com:8443/103.253.74.188:6900
//
// The game's own WS shim rewrites wss://m.dustin-ro.com:8443/<ip:port> to ws://127.0.0.1:<gameWsPort>/<ip:port>
// so every game hop (login/char/map) lands on the bridge and is forwarded into Kore's listener.
//
// Multi-window: each DustinWeb window claims a slot N (mutex DustinKore_SlotN)
// and gets its own bridge instance (ports 6901+2N / 6902+2N, log bridgeN.log).
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

class DustinBridge
{
    // Slot 0 = original ports (6901/6902/7001) for backward compatibility.
    static int slot;
    internal static void SetSlot(int n) { if (!running) slot = n; }
    static int GameWsPort { get { return 6901 + 2 * slot; } }    // Role A: game connects here
    static int KoreUpPort { get { return 6902 + 2 * slot; } }    // Role B: OpenKore master connection goes here
    static int KoreProxyPort { get { return 7001 + 2 * slot; } } // OpenKore XKoreProxy listener
    const string WsHost = "m.dustin-ro.com";
    const int WsPort = 8443;
    const string LoginPath = "/103.253.74.188:6900";
    const string Origin = "https://m.dustin-ro.com";
    const int Chunk = 0x8000;

    static RandomNumberGenerator rng = RandomNumberGenerator.Create();
    static object logLock = new object();
    static object sendLock = new object();
    static object koreSlotLock = new object();
    static Socket koreSlot; // single active game<->kore lane (Kore accepts one client at a time)

    // Every socket the relay owns right now. StopCore() walks this collection
    // so a window close can never leave a half-open lane behind: OpenKore's
    // XKoreProxy accepts one client at a time and only re-opens its listener
    // after the previous socket is CLOSED, so a leaked lane makes the next
    // login hang or come back as "already logged in".
    static readonly ConcurrentDictionary<int, Socket> liveSockets = new ConcurrentDictionary<int, Socket>();
    static int liveSeq;

    static void Track(Socket s)
    {
        if (s == null) return;
        liveSockets[Interlocked.Increment(ref liveSeq)] = s;
    }

    static void Untrack(Socket s)
    {
        if (s == null) return;
        foreach (var kv in liveSockets)
        {
            if (ReferenceEquals(kv.Value, s))
            {
                Socket gone;
                liveSockets.TryRemove(kv.Key, out gone);
            }
        }
    }

    // Shutdown() is what releases a Receive() parked in another thread, so a
    // lane that ends on one side terminates the other side immediately.
    static void KillSocket(Socket s)
    {
        if (s == null) return;
        try { if (s.Connected) s.Shutdown(SocketShutdown.Both); } catch { }
        try { s.Close(); } catch { }
        Untrack(s);
    }

    // Bounded wait for readability. Poll() also returns true when the peer has
    // closed, which is exactly how the pump learns the lane is over.
    static bool Readable(Socket s, int ms)
    {
        try { return s.Poll(ms * 1000, SelectMode.SelectRead); }
        catch { return false; }
    }

    // Connect to the OpenKore proxy. Kore (XKoreProxy mode 3) serves one
    // client at a time and only re-opens its listener once the previous
    // client socket is closed, so drop any previous lane first and retry
    // until Kore is listening again.
    static Socket ConnectKore()
    {
        lock (koreSlotLock)
        {
            if (koreSlot != null)
            {
                Log("RoleA: new hop - dropping previous kore lane");
                try { koreSlot.Close(); } catch { }
                koreSlot = null;
            }
        }
        for (int i = 0; i < 60; i++)
        {
            Socket kore = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                kore.Connect(IPAddress.Loopback, KoreProxyPort);
                lock (koreSlotLock) { koreSlot = kore; }
                if (i > 0) Log("RoleA: kore proxy accepted the new hop after " + (i * 100) + " ms");
                return kore;
            }
            catch
            {
                try { kore.Close(); } catch { }
                Thread.Sleep(100);
            }
        }
        throw new IOException("OpenKore proxy at 127.0.0.1:" + KoreProxyPort + " did not accept the hop within 6s");
    }

    static void Log(string s)
    {
        lock (logLock)
        {
            // Note: intentionally NO Console.WriteLine here. Writing to a
            // Windows console can block forever when the console enters
            // selection mode, which would freeze every relay lane. The
            // bridge log file is the single source of truth (bridge.log for
            // slot 0, bridgeN.log for slot N so windows never interleave).
            string logName = slot == 0 ? "bridge.log" : "bridge" + slot + ".log";
            try { File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, logName), "[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] " + s + "\r\n"); } catch { }
        }
    }

    // ==== lifecycle for in-process hosting (DustinBridge.dll) ====
    static volatile bool running;
    static TcpListener listenerA, listenerB;

    internal static bool IsRunningFlag { get { return running; } }

    internal static void StartCore()
    {
        if (running) return;
        liveSockets.Clear();
        try
        {
            listenerA = new TcpListener(IPAddress.Loopback, GameWsPort);
            listenerA.Start();
        }
        catch (Exception ex)
        {
            running = false;
            Log("bridge start failed: port " + GameWsPort + " busy (" + ex.Message + ")");
            return;
        }
        try
        {
            listenerB = new TcpListener(IPAddress.Loopback, KoreUpPort);
            listenerB.Start();
        }
        catch (Exception ex)
        {
            running = false;
            Log("bridge start failed: port " + KoreUpPort + " busy (" + ex.Message + ")");
            try { listenerA.Stop(); } catch { }
            return;
        }
        running = true;
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        Log("Role A: WS " + GameWsPort + " -> raw TCP " + KoreProxyPort + " (OpenKore proxy)");
        Log("Role B: raw TCP " + KoreUpPort + " -> wss://" + WsHost + ":" + WsPort + LoginPath);
        Log("bridge started");
        new Thread(RoleALoop) { IsBackground = true }.Start(listenerA);
        new Thread(RoleBAcceptLoop) { IsBackground = true }.Start(listenerB);
    }

    internal static void StopCore()
    {
        if (!running) return;
        running = false;
        Log("bridge stopping");
        try { listenerA.Stop(); } catch { }
        try { listenerB.Stop(); } catch { }
        // Close every live lane. Without this the kore proxy socket stays open
        // after the window is gone, kore keeps the game session registered and
        // the next login is refused with "already logged in".
        foreach (var kv in liveSockets) KillSocket(kv.Value);
        liveSockets.Clear();
        lock (koreSlotLock)
        {
            try { koreSlot.Close(); } catch { }
            koreSlot = null;
        }
    }

    // standalone exe entry (ignored when compiled as /target:library)
    static void Main()
    {
        StartCore();
        Thread.Sleep(Timeout.Infinite);
    }

    // ─────────────────────────── Role A ───────────────────────────

    static void RoleALoop(object obj)
    {
        var listener = (TcpListener)obj;
        while (running)
        {
            Socket c;
            try { c = listener.AcceptSocket(); }
            catch { break; }
            Track(c);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { RoleAPump(c); }
                catch (Exception ex) { Log("RoleA error: " + ex.GetType().Name + ": " + ex.Message); }
                finally { try { c.Close(); } catch { } Untrack(c); }
            });
        }
        Log("RoleA: accept loop ended");
    }

    // ─────────────────────────── Role B ───────────────────────────

    static void RoleBAcceptLoop(object obj)
    {
        var listener = (TcpListener)obj;
        while (running)
        {
            Socket c;
            try { c = listener.AcceptSocket(); }
            catch { break; }
            Track(c);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { RoleBPump(c); }
                catch (Exception ex) { Log("RoleB error: " + ex.GetType().Name + ": " + ex.Message); }
                finally { try { c.Close(); } catch { } Untrack(c); }
            });
        }
        Log("RoleB: accept loop ended");
    }

    static void RoleAPump(Socket gameSock)
    {
        string path = ReadLocalWsRequest(gameSock);
        if (path == null) { Log("RoleA: not a WS request - drop"); return; }
        Log("RoleA: game hop " + path);

        Socket kore;
        try { kore = ConnectKore(); }
        catch (Exception ex)
        {
            Log("RoleA: cannot reach OpenKore proxy at 127.0.0.1:" + KoreProxyPort + " (" + ex.Message + ")");
            return;
        }
        Track(kore);
        Log("RoleA: bridging game WS <-> OpenKore proxy");

        var reader = new Thread(delegate() { wsToKore(gameSock, kore); });
        reader.IsBackground = true;
        reader.Start();

        // kore raw bytes -> game WS frames (server->client, unmasked)
        byte[] buf = new byte[Chunk];
        while (reader.IsAlive)
        {
            // Bounded poll instead of a blocking Receive(). A Receive() parked
            // here is what used to keep the lane (and the game session) alive
            // after the window closed, so the next login was refused.
            if (!Readable(kore, 200)) continue;
            int n = 0;
            try { n = kore.Receive(buf, SocketFlags.None); }
            catch (Exception exk) { Log("RoleA: kore lane read failed (" + exk.GetType().Name + ")"); break; }
            if (n <= 0) { Log("RoleA: kore closed the lane"); break; }
            Log("<-K " + Hex(buf, n));
            if (!SendServerFrame(gameSock, buf, n, 0x2)) { Log("RoleA: game socket died"); break; }
        }
        Log("RoleA: closed");
        try { SendServerFrame(gameSock, new byte[0], 0, 0x8); } catch { }
        KillSocket(kore);
        KillSocket(gameSock);
    }

    // local-side WS handshake; returns requested path
    static string ReadLocalWsRequest(Socket s)
    {
        var sb = new StringBuilder();
        var buf = new byte[1];
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            if (sb.Length > 16 * 1024) return null;
            if (DateTime.UtcNow > deadline) return null;
            if (!Readable(s, 250)) continue;
            int n = s.Receive(buf, SocketFlags.None);
            if (n <= 0) return null;
            sb.Append(Encoding.ASCII.GetString(buf, 0, n));
            if (sb.ToString().EndsWith("\r\n\r\n")) break;
        }
        string req = sb.ToString();
        Log("RoleA: local ws request: " + req.Split('\n')[0].Trim());
        if (req.IndexOf("Upgrade: websocket", StringComparison.OrdinalIgnoreCase) < 0) return null;
        string key = "", m = "Sec-WebSocket-Key:";
        int i = req.IndexOf(m, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        key = req.Substring(i + m.Length).Split('\n')[0].Trim();
        SHA1 sha = SHA1.Create();
        string accept = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        string answer =
            "HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            "Sec-WebSocket-Accept: " + accept + "\r\n\r\n";
        byte[] ab = Encoding.ASCII.GetBytes(answer);
        s.Send(ab, 0, ab.Length, SocketFlags.None);
        int sp = req.IndexOf(' ');
        int sp2 = req.IndexOf(' ', sp + 1);
        if (sp < 1 || sp2 < 0) return null;
        string path = req.Substring(sp + 1, sp2 - sp - 1);
        if (path.Contains(" ")) path = path.Split(' ')[0];
        return path;
    }

    // game WS client frames -> kore raw bytes
    static void wsToKore(Socket gameSock, Socket kore)
    {
        try
        {
            var cbuf = new MemoryStream();
            byte[] buf = new byte[Chunk];
            while (true)
            {
                int n = 0;
                try { n = gameSock.Receive(buf, SocketFlags.None); }
                catch (Exception exg) { Log("RoleA: game reader error (" + exg.GetType().Name + ")"); break; }
                if (n <= 0) { Log("RoleA: game socket died silently"); break; }
                cbuf.Write(buf, 0, n);
                object payloadObj; byte op;
                while (TryReadFrame(cbuf, out payloadObj, out op))
                {
                    byte[] payload = (byte[])payloadObj;
                    if (op == 0x8) { Log("RoleA: game sent close"); return; }
                    if (op == 0x9) { SendServerFrame(gameSock, payload, payload.Length, 0xA); continue; }
                    if (op == 0xA) continue;
                    Log("->G " + Hex(payload, payload.Length));
                    SendAll(kore, payload);
                }
            }
        }
        catch (Exception ex) { Log("RoleA: game reader: " + ex.Message); }
        // No KillSocket(kore) here on purpose. The page opens a new local WS for
        // every server hop (login -> char -> map) and closes the previous one;
        // tearing kore down on that clean close made kore log "Client
        // disconnected" mid-handoff and the char list never arrived ("โปรดรอ").
        // The pump notices a dead reader within 200 ms and closes the lane then.
    }

    static bool TryReadFrame(MemoryStream input, out object payload, out byte opcode)
    {
        payload = null; opcode = 0;
        var data = input.ToArray();
        input.SetLength(0);
        if (data.Length < 2) { input.Write(data, 0, data.Length); return false; }
        byte h0 = data[0], h1 = data[1];
        long len = h1 & 0x7F;
        int off = 2;
        if (len == 126) { if (data.Length < 4) { input.Write(data, 0, data.Length); return false; } len = ((data[2] << 8) | data[3]); off = 4; }
        else if (len == 127) { if (data.Length < 10) { input.Write(data, 0, data.Length); return false; } len = 0; for (int i = 0; i < 8; i++) len = (len << 8) | data[2 + i]; off = 10; }
        bool masked = (h1 & 0x80) != 0;
        if (data.Length < off + 4) { input.Write(data, 0, data.Length); return false; }
        byte[] mask = null;
        if (masked) { mask = new byte[4]; Array.Copy(data, off, mask, 0, 4); off += 4; }
        if (data.Length < off + len) { input.Write(data, 0, data.Length); return false; }
        int consume = off + (int)len;
        byte[] payload2 = new byte[len];
        Array.Copy(data, off, payload2, 0, (int)len);
        if (masked) for (int i = 0; i < payload2.Length; i++) payload2[i] = (byte)(payload2[i] ^ mask[i & 3]);
        if (consume < data.Length) input.Write(data, consume, data.Length - consume);
        opcode = (byte)(h0 & 0x0F);
        payload = payload2;
        return true;
    }

    static bool SendServerFrame(Socket s, byte[] payload, int len, byte opcode)
    {
        try
        {
            var ms = new MemoryStream();
            ms.WriteByte((byte)(0x80 | opcode));
            if (len < 126) ms.WriteByte((byte)len);
            else if (len < 65536) { ms.WriteByte(126); ms.WriteByte((byte)(len >> 8)); ms.WriteByte((byte)(len & 0xFF)); }
            else { ms.WriteByte(127); ms.WriteByte(0); ms.WriteByte(0); ms.WriteByte(0);
                   ms.WriteByte((byte)((len >> 24) & 0xFF)); ms.WriteByte((byte)((len >> 16) & 0xFF));
                   ms.WriteByte((byte)((len >> 8) & 0xFF)); ms.WriteByte((byte)(len & 0xFF)); }
            ms.Write(payload, 0, len);
            byte[] outB = ms.ToArray();
            SendAll(s, outB);
            return true;
        }
        catch { return false; }
    }

    // ─────────────────────────── Role B ───────────────────────────

    static void RoleBPump(Socket kore)
    {
        Log("RoleB: kore upstream connected");
        TcpClient remoteTcp = new TcpClient();
        IPEndPoint ep = Resolve(WsHost, WsPort);
        remoteTcp.Connect(ep);
        SslStream ssl = new SslStream(remoteTcp.GetStream(), false,
            (sender, cert, chain, errors) => { return true; });
        try { ssl.AuthenticateAsClient(WsHost, null, SslProtocols.Tls12, false); }
        catch { ssl.AuthenticateAsClient(WsHost, null, SslProtocols.Default, false); }
        Log("RoleB: TLS ok (" + ssl.SslProtocol + ")");

        WsHandshake(ssl);
        Log("RoleB: wss handshake ok - relaying kore <-> login server");

        var reader = new Thread(delegate() { upstreamToKore(ssl, kore); });
        reader.IsBackground = true;
        reader.Start();

        byte[] buf = new byte[Chunk];
        while (reader.IsAlive)
        {
            if (!Readable(kore, 200)) continue;
            int n = 0;
            try { n = kore.Receive(buf, SocketFlags.None); }
            catch { break; }
            if (n <= 0) break;
            Log("->K " + Hex(buf, n));
            WsSend(ssl, 0x2, buf, n);
        }
        Log("RoleB: closed");
        // Politeness matters here: a WS close frame makes the login server drop
        // the character NOW instead of on its idle timeout (that timeout is the
        // "already logged in" the next window would hit).
        try { WsSend(ssl, 0x8, new byte[0], 0); } catch { }
        try { Thread.Sleep(120); } catch { }
        KillSocket(kore);
        try { ssl.Close(); } catch { }
        try { remoteTcp.Close(); } catch { }
        Log("RoleB: session ended");
    }

    static void WsHandshake(Stream ssl)
    {
        byte[] keyBytes = new byte[16];
        rng.GetBytes(keyBytes);
        string key = Convert.ToBase64String(keyBytes);
        string req =
            "GET " + LoginPath + " HTTP/1.1\r\n" +
            "Host: " + WsHost + ":" + WsPort + "\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            "Sec-WebSocket-Key: " + key + "\r\n" +
            "Sec-WebSocket-Version: 13\r\n" +
            "Origin: " + Origin + "\r\n" +
            "User-Agent: Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/157.0.0.0 Mobile Safari/537.36\r\n" +
            "\r\n";
        byte[] reqBytes = Encoding.ASCII.GetBytes(req);
        ssl.Write(reqBytes, 0, reqBytes.Length);
        ssl.Flush();
        string resp = ReadHttpHeaders(ssl);
        Log("RoleB: upstream handshake: " + resp.Split('\n')[0].Trim());
        if (!resp.StartsWith("HTTP/1.1 101") && !resp.StartsWith("HTTP/1.0 101"))
            throw new IOException("upstream refused: " + resp.Split('\n')[0]);
    }

    // upstream WS frames -> kore raw bytes
    static void upstreamToKore(Stream ssl, Socket kore)
    {
        try
        {
            var accum = new MemoryStream();
            while (true)
            {
                byte[] h = ReadExact(ssl, 2);
                bool fin = (h[0] & 0x80) != 0;
                byte opcode = (byte)(h[0] & 0x0F);
                bool masked = (h[1] & 0x80) != 0;
                long len = h[1] & 0x7F;
                if (len == 126) { byte[] e = ReadExact(ssl, 2); len = (e[0] << 8) | e[1]; }
                else if (len == 127) { byte[] e = ReadExact(ssl, 8); len = 0; for (int i = 0; i < 8; i++) len = (len << 8) | e[i]; }
                byte[] mask = masked ? ReadExact(ssl, 4) : null;
                byte[] data = len > 0 ? ReadExact(ssl, (int)len) : new byte[0];
                if (masked) for (int i = 0; i < data.Length; i++) data[i] = (byte)(data[i] ^ mask[i & 3]);

                if (opcode == 0x8) { Log("RoleB: ws close from server"); return; }
                if (opcode == 0x9)
                {
                    byte[] pong = new byte[data.Length];
                    Array.Copy(data, pong, pong.Length);
                    WsSend(ssl, 0xA, pong, pong.Length);
                    continue;
                }
                if (opcode == 0xA) continue;
                if (opcode != 0x0) { accum.SetLength(0); accum.Write(data, 0, data.Length); }
                else accum.Write(data, 0, data.Length);
                if (!fin) continue;
                byte[] full = accum.ToArray();
                Log("<-K " + Hex(full, full.Length));
                SendAll(kore, full);
                accum.SetLength(0);
            }
        }
        catch (Exception ex) { Log("RoleB: reader: " + ex.Message); }
        // Same reasoning as the RoleA reader: the pump's 200 ms poll ends the
        // lane, so an explicit kill here would only race hop transitions.
    }

    static void WsSend(Stream ssl, byte opcode, byte[] payload, int len)
    {
        var ms = new MemoryStream();
        ms.WriteByte((byte)(0x80 | opcode));
        byte[] mask = new byte[4];
        rng.GetBytes(mask);
        if (len < 126) ms.WriteByte((byte)(0x80 | len));
        else if (len < 65536) { ms.WriteByte((byte)(0x80 | 126)); ms.WriteByte((byte)(len >> 8)); ms.WriteByte((byte)(len & 0xFF)); }
        else { ms.WriteByte((byte)(0x80 | 127)); ms.WriteByte(0); ms.WriteByte(0); ms.WriteByte(0);
               ms.WriteByte((byte)((len >> 24) & 0xFF)); ms.WriteByte((byte)((len >> 16) & 0xFF));
               ms.WriteByte((byte)((len >> 8) & 0xFF)); ms.WriteByte((byte)(len & 0xFF)); }
        ms.Write(mask, 0, 4);
        for (int i = 0; i < len; i++) payload[i] = (byte)(payload[i] ^ mask[i & 3]);
        ms.Write(payload, 0, len);
        byte[] outBuf = ms.ToArray();
        lock (sendLock) { ssl.Write(outBuf, 0, outBuf.Length); ssl.Flush(); }
    }

    static string ReadHttpHeaders(Stream s)
    {
        var sb = new StringBuilder();
        byte[] b = new byte[1];
        while (true)
        {
            int n = s.Read(b, 0, 1);
            if (n <= 0) break;
            sb.Append((char)b[0]);
            if (sb.Length >= 4 && sb[sb.Length - 4] == '\r' && sb[sb.Length - 3] == '\n' &&
                sb[sb.Length - 2] == '\r' && sb[sb.Length - 1] == '\n')
                break;
        }
        return sb.ToString();
    }

    static byte[] ReadExact(Stream s, int count)
    {
        byte[] b = new byte[count];
        int off = 0;
        while (off < count)
        {
            int n = s.Read(b, off, count - off);
            if (n <= 0) throw new IOException("stream closed while reading");
            off += n;
        }
        return b;
    }

    static IPEndPoint Resolve(string host, int port)
    {
        foreach (var ip in Dns.GetHostAddresses(host))
            if (ip.AddressFamily == AddressFamily.InterNetwork)
                return new IPEndPoint(ip, port);
        return new IPEndPoint(Dns.GetHostAddresses(host)[0], port);
    }

    static void SendAll(Socket s, byte[] buf)
    {
        int off = 0;
        while (off < buf.Length)
        {
            int n = s.Send(buf, off, buf.Length - off, SocketFlags.None);
            if (n <= 0) break;
            off += n;
        }
    }

    static string Hex(byte[] b, int n)
    {
        n = Math.Min(n, 64);
        var sb = new StringBuilder(n * 2);
        for (int i = 0; i < n; i++) sb.Append(b[i].ToString("x2"));
        if (b.Length > n) sb.Append("...");
        return sb.ToString();
    }
}

// Public facade for in-process hosting: KoreSettings loads DustinBridge.dll
// and starts/stops the relay inside its own process (no separate exe, no
// zombie bridge processes, no respawn race).
public static class DustinBridgeCore
{
    public static bool IsRunning { get { return DustinBridge.IsRunningFlag; } }
    public static void Start() { Start(0); }
    // slot must be set BEFORE StartCore binds the listeners; ignored while running
    public static void Start(int slot) { DustinBridge.SetSlot(slot); DustinBridge.StartCore(); }
    public static void Stop() { DustinBridge.StopCore(); }
}
