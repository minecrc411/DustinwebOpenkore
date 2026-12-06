// DustinWeb - minimal WebView2 wrapper for the Dustin RO mobile web app (v4: fully headless stack)
using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

class Program
{
    static DateTime lastPageBeat = DateTime.Now;
    static bool pageBeatSeen;
    static DateTime lastPageRecover = DateTime.MinValue;
    static int botSlot; // claimed in Main: which bot stack (bridge ports) this window owns

    // Host-side page watchdog. The page posts a "zHB" heartbeat every 2s;
    // if it stops (page JS hung or renderer died) we reload the page. The
    // in-page auto-recovery then drives the re-login, and the KoreSettings
    // watchdog heals the bot side. Together they cover the "silent freeze"
    // case: game still painting but no command ever reaches the server.
    static void WirePageWatchdog(WebView2 web)
    {
        var core = web.CoreWebView2;
        core.WebMessageReceived += (s2, e2) =>
        {
            try
            {
                if (e2.TryGetWebMessageAsString() == "zHB")
                {
                    lastPageBeat = DateTime.Now;
                    pageBeatSeen = true;
                }
            }
            catch { }
        };
        core.ProcessFailed += (s2, e2) =>
        {
            try
            {
                var k = e2.ProcessFailedKind;
                var r = e2.Reason;
                if (k == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive ||
                    r == CoreWebView2ProcessFailedReason.Crashed)
                {
                    RecoverPage(web, "renderer " + k + " / " + r);
                }
            }
            catch { }
        };
        core.NavigationStarting += (s2, e2) =>
        {
            pageBeatSeen = false;
            lastPageBeat = DateTime.Now;
        };
        var tmr = new Timer { Interval = 3000 };
        tmr.Tick += (s2, e2) =>
        {
            try
            {
                if (pageBeatSeen && (DateTime.Now - lastPageBeat).TotalSeconds > 25)
                    RecoverPage(web, "page heartbeat lost");
            }
            catch { }
        };
        tmr.Start();
    }

    static void RecoverPage(WebView2 web, string why)
    {
        if ((DateTime.Now - lastPageRecover).TotalSeconds < 45) return;
        lastPageRecover = DateTime.Now;
        pageBeatSeen = false;
        lastPageBeat = DateTime.Now;
        try
        {
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "game_watchdog.log"),
                DateTime.Now.ToString("HH:mm:ss") + " reload page: " + why + Environment.NewLine);
        }
        catch { }
        try { web.CoreWebView2.Reload(); } catch { }
    }

    [STAThread]
    static void Main()
    {
        // multi-window: each window claims a free slot (mutex DustinKore_SlotN)
        // and owns its own bot stack - bridge on 6901+2N/6902+2N, kore proxy on
        // 7001+2N, its own control_N/logs_N. No fixed cap: slot numbers grow
        // with every new window (the real limit is machine RAM); slots free up
        // again when a window closes. Slot 0 keeps the original window title
        // so existing tooling can still find it.
        int slot = -1;
        System.Threading.Mutex heldMutex = null;
        for (int n = 0; ; n++)
        {
            bool createdNew;
            var m = new System.Threading.Mutex(true, "DustinKore_Slot" + n, out createdNew);
            if (createdNew) { slot = n; heldMutex = m; break; }
        }
        botSlot = slot;
        GC.KeepAlive(heldMutex);
        // ---- Launcher: one click starts the whole stack ----
        // Order matters: bridge -> OpenKore -> settings UI. The game window
        // itself opens below via the existing form code.
        Application.EnableVisualStyles();
        LaunchThenGame();
        Application.SetCompatibleTextRenderingDefault(false);

        var form = new Form
        {
            Text = slot == 0 ? "Dustin-RO Web" : "Dustin-RO Web #" + (slot + 1),
            Width = 1024,
            Height = 600,
            StartPosition = FormStartPosition.CenterScreen
        };

        var webView = new WebView2 { Dock = DockStyle.Fill };
        form.Controls.Add(webView);

        // Closing the game window shuts down this slot's whole stack. This MUST
        // run synchronously: the old version queued it on the thread pool,
        // Main() returned immediately, the process exited and the work item was
        // destroyed before it reached CloseMainWindow(). KoreSettings + kore
        // therefore survived every close, kept the login-server session open,
        // and the next launch got "already logged in / โปรดรอ".
        form.FormClosed += (s, e) =>
        {
            try
            {
                Func<System.Diagnostics.Process, bool> ours = p =>
                {
                    string t = "";
                    try { t = p.MainWindowTitle ?? ""; } catch { }
                    return botSlot == 0
                        ? t == "DustinKore Control"
                        : t == "DustinKore Control (ช่อง " + botSlot + ")";
                };
                foreach (var p in System.Diagnostics.Process.GetProcessesByName("KoreSettings"))
                {
                    if (ours(p)) { try { p.CloseMainWindow(); } catch { } }
                }
                bool alive = true;
                for (int i = 0; i < 48; i++)   // up to 12 s: WS close + perl kill + orphan sweep
                {
                    System.Threading.Thread.Sleep(250);
                    alive = false;
                    foreach (var p in System.Diagnostics.Process.GetProcessesByName("KoreSettings"))
                    {
                        if (ours(p)) { alive = true; break; }
                    }
                    if (!alive) break;
                }
                if (alive)
                {
                    foreach (var p in System.Diagnostics.Process.GetProcessesByName("KoreSettings"))
                    {
                        if (ours(p)) { try { p.Kill(); } catch { } }
                    }
                }
            }
            catch { }
        };

        form.Shown += (s, e) =>
        {
            try
            {
                // Keep the page's timers running even when the window is
                // minimized / occluded: Chromium throttles background timers,
                // which stops the game's ping and gets the session dropped
                // while the bot idles in the background.
                var envOpt = new Microsoft.Web.WebView2.Core.CoreWebView2EnvironmentOptions();
                envOpt.AdditionalBrowserArguments =
                    "--disable-background-timer-throttling " +
                    "--disable-backgrounding-occluded-windows " +
                    "--disable-renderer-backgrounding " +
                    "--disable-features=IntensiveWakeUpThrottling";
                var tEnv = Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, null, envOpt);
                tEnv.ContinueWith(t =>
                {
                    if (t.IsFaulted)
                    {
                        MessageBox.Show(t.Exception.Flatten().ToString(),
                            "WebView2 init failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }
                    webView.EnsureCoreWebView2Async(t.Result)
                        .ContinueWith(t2 =>
                        {
                            if (t2.IsFaulted)
                            {
                                MessageBox.Show(t2.Exception.Flatten().ToString(),
                                    "WebView2 init failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                            }
                        }, System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext());
                }, System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext());
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.ToString(), "Start failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        };

        webView.CoreWebView2InitializationCompleted += (s, e) =>
        {
            if (webView.CoreWebView2 == null)
            {
                MessageBox.Show("WebView2 engine failed to start (see earlier error).",
                    "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            WirePageWatchdog(webView);
            try
            {
                var settings = webView.CoreWebView2.Settings;

                // Pretend to be an Android phone: same trick the MobieEmulator uses
                settings.UserAgent =
                    "Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 " +
                    "(KHTML, like Gecko) Chrome/157.0.0.0 Mobile Safari/537.36";

                settings.AreDevToolsEnabled = true;
                settings.AreDefaultContextMenusEnabled = true;
                settings.IsZoomControlEnabled = true;

                // The welcome page shows unless the app looks "installed as a PWA"
                // (i.e. display-mode: standalone). We run as a plain browser window,
                // so answer the site's own media query with "yes, standalone".
                // We also fake the Android client-hints API (navigator.userAgentData)
                // and touch points, because the game blocks non-Android devices.
                string standaloneShim = System.String.Join("\n", new string[] {
                    "(function () {",
                    "  try {",
                    "    var orig = window.matchMedia;",
                    "    if (orig) {",
                    "      window.matchMedia = function (q) {",
                    "        var result = orig.call(window, q);",
                    "        if (typeof q === 'string' && q.indexOf('display-mode') !== -1) {",
                    "          try { Object.defineProperty(result, 'matches', { value: true, configurable: true }); } catch (err) {}",
                    "        }",
                    "        return result;",
                    "      };",
                    "    }",
                    "  } catch (err) {}",
                    "  try {",
                    "    // PWA install gate: newer RoPlay (isStandaloneMode) demands a live",
                    "    // service-worker controller even when display-mode says 'standalone',",
                    "    // which silently breaks whenever the worker isn't controlling the",
                    "    // page. navigator.standalone is checked FIRST and short-circuits all",
                    "    // of it - so claim it directly and the gate can never come back.",
                    "    Object.defineProperty(navigator, 'standalone', { get: function () { return true; }, configurable: true });",
                    "  } catch (errSA) {}",
                    "  try {",
                    "    if (!navigator.userAgentData || !navigator.userAgentData.mobile) {",
                    "      var fakeUAD = {",
                    "        brands: [{brand:'Chromium', version:'157'},{brand:'Google Chrome', version:'157'},{brand:'Not=A?Brand', version:'24'}],",
                    "        mobile: true,",
                    "        platform: 'Android',",
                    "        toJSON: function () { return { brands: this.brands, mobile: this.mobile, platform: this.platform }; },",
                    "        getHighEntropyValues: function (keys) {",
                    "          return Promise.resolve({",
                    "            architecture: 'arm',",
                    "            bitness: '64',",
                    "            model: 'LDPlayer Phone',",
                    "            platformVersion: '10.0.0',",
                    "            uaFullVersion: '157.0.8103.38',",
                    "            fullVersionList: [{brand:'Chromium', version:'157.0.8103.38'},{brand:'Google Chrome', version:'157.0.8103.38'},{brand:'Not=A?Brand', version:'24.0.0.0'}],",
                    "            mobile: true,",
                    "            platform: 'Android',",
                    "            wow64: false",
                    "          });",
                    "        }",
                    "      };",
                    "      try { Object.defineProperty(navigator, 'userAgentData', { get: function () { return fakeUAD; }, configurable: true }); } catch (err) {}",
                    "    }",
                    "  } catch (err) {}",
                    "  try {",
                    "    var origGetContext = HTMLCanvasElement.prototype.getContext;",
                    "    function looksDesktop(s) {",
                    "      var lv = (s || '').toLowerCase();",
                    "      return lv.indexOf('angle') !== -1 || lv.indexOf('direct3d') !== -1 || lv.indexOf('d3d') !== -1 || lv.indexOf('nvidia') !== -1 || lv.indexOf('geforce') !== -1 || lv.indexOf('gtx') !== -1 || lv.indexOf('rtx') !== -1 || lv.indexOf('quadro') !== -1 || lv.indexOf('amd') !== -1 || lv.indexOf('radeon') !== -1 || lv.indexOf('intel') !== -1 || lv.indexOf('uhd') !== -1 || lv.indexOf('iris') !== -1 || lv.indexOf('swiftshader') !== -1 || lv.indexOf('llvmpipe') !== -1 || lv.indexOf('virtualbox') !== -1 || lv.indexOf('vmware') !== -1;",
                    "    }",
                    "    function patchGL(gl) {",
                    "      if (!gl || gl.__roPatched) return gl;",
                    "      gl.__roPatched = true;",
                    "      var ogp = gl.getParameter.bind(gl);",
                    "      gl.getParameter = function (p) {",
                    "        var v = ogp(p);",
                    "        if (typeof v === 'string' && v && looksDesktop(v)) return 'Adreno (TM) 640';",
                    "        return v;",
                    "      };",
                    "      return gl;",
                    "    }",
                    "    HTMLCanvasElement.prototype.getContext = function () {",
                    "      var type = arguments[0];",
                    "      var ctx = origGetContext.apply(this, arguments);",
                    "      if (ctx && (type === 'webgl' || type === 'experimental-webgl' || type === 'webgl2')) {",
                    "        try { patchGL(ctx); } catch (e1) {}",
                    "      }",
                    "      return ctx;",
                    "    };",
                    "  } catch (errWGL) {}",
                    "  try {",
                    "    Object.defineProperty(navigator, 'maxTouchPoints', { get: function () { return 5; }, configurable: true });",
                    "    window.ontouchstart = null;",
                    "    Object.defineProperty(navigator, 'platform', { get: function () { return 'Linux armv8l'; }, configurable: true });",
                    "    Object.defineProperty(window.screen, 'width',   { get: function () { return 1080; }, configurable: true });",
                    "    Object.defineProperty(window.screen, 'height',  { get: function () { return 1920; }, configurable: true });",
                    "    Object.defineProperty(window.screen, 'availWidth',  { get: function () { return 1080; }, configurable: true });",
                    "    Object.defineProperty(window.screen, 'availHeight', { get: function () { return 1920; }, configurable: true });",
                    "    Object.defineProperty(window, 'devicePixelRatio', { get: function () { return 3; }, configurable: true });",
                    "  } catch (err) {}",
                    "  try {",
                    "    // --- camera zoom repair ---",
                    "    // The engine saves Camera.zoom to localStorage on every wheel step",
                    "    // and clamps it into a very narrow range; a stuck low value puts the",
                    "    // camera inside the character (black screen). Start every page load",
                    "    // at the default far view; in-session zooming still works.",
                    "    try {",
                    "      var czR = JSON.parse(localStorage.getItem('Camera') || 'null');",
                    "      if (czR && typeof czR === 'object') { czR['zoom'] = 125; czR['indoorZoom'] = 125; localStorage.setItem('Camera', JSON.stringify(czR)); }",
                    "    } catch (eZ0) {}",
                    "    // F9 = emergency zoom-out: fire wheel-out events on the game canvas",
                    "    window.addEventListener('keydown', function (evK) {",
                    "      try {",
                    "        if (evK['key'] !== 'F9') return;",
                    "        var listZ = document.querySelectorAll('canvas');",
                    "        var cvZ = null, bestZ = 0;",
                    "        for (var zi = 0; zi < listZ.length; zi++) { var aZ = listZ[zi].width * listZ[zi].height; if (aZ > bestZ) { bestZ = aZ; cvZ = listZ[zi]; } }",
                    "        if (!cvZ) return;",
                    "        for (var zj = 0; zj < 24; zj++) {",
                    "          var evZ = document.createEvent('Event');",
                    "          evZ.initEvent('mousewheel', true, true);",
                    "          evZ['wheelDelta'] = 12000;",
                    "          evZ['detail'] = -100;",
                    "          cvZ.dispatchEvent(evZ);",
                    "        }",
                    "      } catch (eZ1) {}",
                    "    }, true);",
                    "  } catch (errZoom) {}",
                    "  try {",
                    "    // --- camera zoom lock ---",
                    "    // Locks the camera distance completely: the engine clamps zoom into a",
                    "    // very narrow range and a stuck low value puts the camera inside the",
                    "    // character (black screen), so zooming is now disabled at the source.",
                    "    // We wrap AMD 'define' to intercept the Renderer/Camera module and",
                    "    // freeze zoom/zoomFinal + neutralize setZoom. F10 toggles the lock in",
                    "    // case manual zooming is ever needed again.",
                    "    var zlCam = null, zlOrig = null, zlLocked = false, zlDist = 125;",
                    "    function zlApply(m) {",
                    "      if (!m || m['__zl']) return;",
                    "      zlOrig = { set: m['setZoom'], zoom: m['zoom'], zoomFinal: m['zoomFinal'] };",
                    "      zlDist = (typeof m['zoomFinal'] === 'number' && m['zoomFinal'] > 0) ? m['zoomFinal'] : 125;",
                    "      m['setZoom'] = function () {};",
                    "      Object.defineProperty(m, 'zoomFinal', { get: function () { return zlDist; }, set: function () {}, configurable: true });",
                    "      Object.defineProperty(m, 'zoom', { get: function () { return zlDist; }, set: function () {}, configurable: true });",
                    "      m['__zl'] = true; zlCam = m; zlLocked = true;",
                    "    }",
                    "    function zlUnlock() {",
                    "      if (!zlCam || !zlLocked) return;",
                    "      try {",
                    "        delete zlCam['zoomFinal']; delete zlCam['zoom'];",
                    "        zlCam['zoomFinal'] = zlOrig['zoomFinal']; zlCam['zoom'] = zlOrig['zoom'];",
                    "        zlCam['setZoom'] = zlOrig['set'];",
                    "        zlCam['__zl'] = false; zlLocked = false;",
                    "      } catch (eU) {}",
                    "    }",
                    "    var zlRealDefine = window['define'], zlWrap = null;",
                    "    function zlWrapDefine(d) {",
                    "      if (typeof d !== 'function' || d['__zl']) return d;",
                    "      var w = function (id, deps, factory) {",
                    "        if (id === 'Renderer/Camera' && typeof factory === 'function') {",
                    "          var of = factory;",
                    "          factory = function () { var m = of.apply(this, arguments); try { zlApply(m); } catch (eA) {} return m; };",
                    "        }",
                    "        return d.call(this, id, deps, factory);",
                    "      };",
                    "      w['__zl'] = true;",
                    "      for (var zk in d) { try { w[zk] = d[zk]; } catch (eB) {} }",
                    "      return w;",
                    "    }",
                    "    Object.defineProperty(window, 'define', {",
                    "      get: function () { return zlWrap || zlRealDefine; },",
                    "      set: function (v) { zlRealDefine = v; zlWrap = zlWrapDefine(v); },",
                    "      configurable: true",
                    "    });",
                    "    window.addEventListener('keydown', function (evL) {",
                    "      try {",
                    "        if (evL['key'] !== 'F10') return;",
                    "        if (zlLocked) zlUnlock(); else if (zlCam) zlApply(zlCam);",
                    "      } catch (eL) {}",
                    "    }, true);",
                    "  } catch (errZlock) {}",
                    "  try {",
                    "    // --- auto recover / reconnect ---",
                    "    // When the active socket really dies the engine shows a",
                    "    // 'Disconnected from Server.' box whose OK button runs",
                    "    // GameEngine.reload() (back to the login screen). We auto-click",
                    "    // it and then re-drive the flow: login form -> server list ->",
                    "    // character select. What was typed on the login form is kept in",
                    "    // page memory ONLY (never written to localStorage or disk) and",
                    "    // disappears when the game is closed.",
                    "    var zRec = { pending: 0, t: 0, user: '', pass: '' };",
                    "    setInterval(function () {",
                    "      try {",
                    "        var nowR = Date.now();",
                    "        var wl = document.querySelector('#WinLogin');",
                    "        var iu = wl ? wl.querySelector('input.user') : null;",
                    "        var ip = wl ? wl.querySelector('input.pass') : null;",
                    "        if (iu && ip && iu['value'] && ip['value']) { zRec['user'] = iu['value']; zRec['pass'] = ip['value']; }",
                    "        // stage 1: auto-click the disconnect box",
                    "        var oks = document.querySelectorAll('button.btn[data-background=\"btn_ok.bmp\"]');",
                    "        for (var ri = 0; ri < oks.length; ri++) {",
                    "          var box = oks[ri]['closest']('[data-background=\"win_msgbox.bmp\"]');",
                    "          if (!box) continue;",
                    "          var tx = box.querySelector('.text');",
                    "          if (!tx || (tx['textContent'] || '').indexOf('Disconnected from Server') < 0) continue;",
                    "          if (box['dataset']['zRec']) continue;",
                    "          box['dataset']['zRec'] = '1';",
                    "          oks[ri]['click']();",
                    "          zRec['pending'] = 2; zRec['t'] = nowR; zRec['tries'] = 0;",
                    "          return;",
                    "        }",
                    "        if (!zRec['pending']) return;",
                    "        if (nowR - zRec['t'] > 300000) { zRec['pending'] = 0; return; }",
                    "        // stage 2: fill + submit the login form (retry every 6s while kore recovers)",
                    "        if (zRec['pending'] === 2) {",
                    "          if (wl && iu && ip && !ip['value'] && iu['offsetParent'] !== null) {",
                    "            if (zRec['user'] && zRec['pass']) {",
                    "              if (nowR - zRec['t'] > 6000) {",
                    "                iu['value'] = zRec['user']; ip['value'] = zRec['pass'];",
                    "                zRec['tries'] = (zRec['tries'] || 0) + 1; zRec['t'] = nowR;",
                    "                setTimeout(function () { try { var c = document.querySelector('#WinLogin button.connect'); if (c) c['click'](); } catch (e2) {} }, 250);",
                    "                if (zRec['tries'] >= 5) zRec['pending'] = 0;",
                    "              }",
                    "            } else { zRec['pending'] = 0; }",
                    "          } else if (wl && ip && ip['value']) { zRec['pending'] = 3; zRec['t'] = nowR; }",
                    "          return;",
                    "        }",
                    "        // stage 3: enter the auto-selected server",
                    "        if (zRec['pending'] === 3) {",
                    "          var sl = document.querySelector('#serverlist');",
                    "          var it = sl ? sl.querySelector('.server-item') : null;",
                    "          if (it && sl['offsetParent'] !== null) {",
                    "            zRec['pending'] = 4; zRec['t'] = nowR;",
                    "            var de = document.createEvent('MouseEvent');",
                    "            de['initEvent']('dblclick', true, true);",
                    "            it['dispatchEvent'](de);",
                    "          } else if (nowR - zRec['t'] > 15000) {",
                    "            // no server list yet - the hop may have failed while kore",
                    "            // recovers; go back and retry the login submit",
                    "            if (wl && ip) { ip['value'] = ''; zRec['pending'] = 2; zRec['t'] = nowR - 6000; }",
                    "            else { zRec['pending'] = 0; }",
                    "          }",
                    "          return;",
                    "        }",
                    "        // stage 4: enter the character (visible ok button only)",
                    "        if (zRec['pending'] === 4) {",
                    "          var cs = document.querySelector('#charselect') || document.querySelector('#CharSelectV2');",
                    "          var okB = cs ? cs.querySelector('.ok') : null;",
                    "          if (okB && okB['offsetParent'] !== null) {",
                    "            zRec['pending'] = 0;",
                    "            okB['click']();",
                    "          }",
                    "          return;",
                    "        }",
                    "      } catch (eR) {}",
                    "    }, 600);",
                    "  } catch (errRec) {}",
                    "  try {",
                    "    // --- page heartbeat for the host watchdog ---",
                    "    // The exe reloads the page if this heartbeat stops for >25s",
                    "    // (page JS hang / renderer crash recovery).",
                    "    setInterval(function () {",
                    "      try {",
                    "        window['chrome'] && window['chrome']['webview'] && window['chrome']['webview']['postMessage']('zHB');",
                    "      } catch (eHB) {}",
                    "    }, 2000);",
                    "  } catch (errHB) {}",
                    "  try {",
                    "    var RealWS = window.WebSocket;",
                    "    var wsRe = /^wss:\\/\\/m\\.dustin-ro\\.com:8443(\\/.*)$/;",
                    "    // __roBotPort = this window's slot bridge port (6901+2N).",
                    "    // 0/absent = pass the real wss URL through (direct connect, no bot).",
                    "    window.__roBotPort = @@BOTPORT@@;",
                    "    // --- Suppress stale-socket popup ---",
                    "    // RoPlay shows 'Disconnected from Server.' whenever its ACTIVE socket",
                    "    // closes. During hops the game opens a new socket and the bridge (or the",
                    "    // client) closes the old one; if the old one is still 'current' at that",
                    "    // instant the popup fires even though the session continues. We track",
                    "    // every socket created by the page: if a NEWER socket exists and is",
                    "    // alive (CONNECTING/OPEN), a close of an older one is just a hop -> we",
                    "    // swallow its close handler so no popup appears. Real disconnects",
                    "    // (no newer live socket) still show the popup as normal.",
                    "    var wsList = [];",
                    "    function isStaleHop(ws) {",
                    "      for (var i = 0; i < wsList.length; i++) {",
                    "        var s = wsList[i];",
                    "        if (s !== ws && s._birth > ws._birth && (s.readyState === 0 || s.readyState === 1)) return true;",
                    "      }",
                    "      return false;",
                    "    }",
                    "    function guardCloseHandler(ws, fn) {",
                    "      return typeof fn === 'function' ? function (ev) {",
                    "        try { if (isStaleHop(ws)) return; } catch (eG) {}",
                    "        return fn.call(ws, ev);",
                    "      } : fn;",
                    "    }",
                    "    function RedirectWS(url, protocols) {",
                    "      try {",
                    "        var u = String(url || '');",
                    "        var m = wsRe.exec(u);",
                    "        if (m && window.__roBotPort) url = 'ws://127.0.0.1:' + window.__roBotPort + m[1];",
                    "      } catch (err2) {}",
                    "      var ws = protocols === undefined ? new RealWS(url) : new RealWS(url, protocols);",
                    "      try {",
                    "        ws._birth = (wsList.length ? wsList[wsList.length - 1]._birth + 1 : 1);",
                    "        wsList.push(ws);",
                    "        if (wsList.length > 12) wsList.splice(0, wsList.length - 12);",
                    "        var _onclose = null;",
                    "        Object.defineProperty(ws, 'onclose', {",
                    "          get: function () { return _onclose; },",
                    "          set: function (fn) { _onclose = guardCloseHandler(ws, fn); },",
                    "          configurable: true",
                    "        });",
                    "        var _aev = ws.addEventListener.bind(ws);",
                    "        ws.addEventListener = function (type, fn, opt) {",
                    "          if (type === 'close') return _aev(type, guardCloseHandler(ws, fn), opt);",
                    "          return _aev(type, fn, opt);",
                    "        };",
                    "      } catch (eGuard) {}",
                    "      return ws;",
                    "    }",
                    "    RedirectWS.prototype = RealWS.prototype;",
                    "    RedirectWS.CONNECTING = RealWS.CONNECTING;",
                    "    RedirectWS.OPEN = RealWS.OPEN;",
                    "    RedirectWS.CLOSING = RealWS.CLOSING;",
                    "    RedirectWS.CLOSED = RealWS.CLOSED;",
                    "    window.WebSocket = RedirectWS;",
                    "  } catch (errWS) {}",
                    "  // --- Thai text encoding: game data is CP874/TIS-620, engine defaults to euc-kr ---",
                    "  try {",
                    "    var encCfg = (window.ROConfig && typeof window.ROConfig === 'object') ? window.ROConfig : {};",
                    "    encCfg.textEncoding = 'cp874';",
                    "    Object.defineProperty(window, 'ROConfig', {",
                    "      get: function () { return encCfg; },",
                    "      set: function (v) {",
                    "        encCfg = (v && typeof v === 'object') ? v : encCfg;",
                    "        encCfg.textEncoding = 'cp874';",
                    "      },",
                    "      configurable: true",
                    "    });",
                    "  } catch (errEnc) {}",
                    "  // --- Bubble text diagnostics: ON only when flag enabled (avoids boot interference) ---",
                    "  if (window.__roCanvasDebug === undefined) { window.__roCanvasDebug = @@DBG@@; }",
                    "  if (window.__roCanvasDebug) {",
                    "  try {",
                    "    var origErr = console.error.bind(console);",
                    "    console.error = function () {",
                    "      try {",
                    "        var a = [];",
                    "        for (var ie = 0; ie < arguments.length; ie++) { a.push(String(arguments[ie])); }",
                    "        window.chrome && chrome.webview && chrome.webview.postMessage('[consoleError] ' + a.join(' ').substring(0, 500));",
                    "      } catch (eCE) {}",
                    "      return origErr.apply(null, arguments);",
                    "    };",
                    "    try {",
                    "      var _protoOps = ['fillRect', 'fill', 'stroke', 'drawImage', 'putImageData', 'strokeRect', 'fillText', 'strokeText'];",
                    "      for (var oi = 0; oi < _protoOps.length; oi++) {",
                    "        (function (opName) {",
                    "          var origOp = CanvasRenderingContext2D.prototype[opName];",
                    "          CanvasRenderingContext2D.prototype[opName] = function () {",
                    "            try {",
                    "              var cvp = this.canvas;",
                    "              if (cvp && cvp.width <= 60 && cvp.height <= 60) {",
                    "                var stp = (new Error().stack || '').replace(/[\\n]/g, ' << ').substring(0, 600);",
                    "                var sig = opName + '|' + stp.substring(0, 220);",
                    "                var nowT = Date.now();",
                    "                if (this.__lastOpSig !== sig || nowT - (this.__lastOpT || 0) > 10000) {",
                    "                  this.__lastOpSig = sig; this.__lastOpT = nowT;",
                    "                  var fs = String(this.fillStyle);",
                    "                  window.chrome && chrome.webview && chrome.webview.postMessage('[protoOp] op=' + opName + ' size=' + cvp.width + 'x' + cvp.height + ' fs=' + fs + ' patched=' + !!this.__bubblePatched + ' stack=' + stp);",
                    "                }",
                    "              }",
                    "            } catch (ePO) {}",
                    "            return origOp.apply(this, arguments);",
                    "          };",
                    "        })(_protoOps[oi]);",
                    "      }",
                    "    } catch (ePFR) {}",
                    "    setInterval(function () {",
                    "      try {",
                    "        var list = document.body ? document.body.querySelectorAll('canvas') : [];",
                    "        for (var k = 0; k < list.length; k++) {",
                    "          var cv = list[k];",
                    "          if (!cv.width || !cv.height || cv.width > 500 || cv.height > 500) { continue; }",
                    "          var st = cv.style || {};",
                    "          if (String(st.position || '').indexOf('absolute') < 0) { continue; }",
                    "          try {",
                    "            var c2 = cv.getContext('2d');",
                    "            if (!c2) { continue; }",
                    "            var img = c2.getImageData(0, 0, cv.width, cv.height).data;",
                    "            var op = 0, bk = 0, rs = 0, gs = 0, bs = 0;",
                    "            for (var p = 0; p < img.length; p += 4) {",
                    "              if (img[p + 3] > 8) {",
                    "                op++; rs += img[p]; gs += img[p + 1]; bs += img[p + 2];",
                    "                if (img[p] < 40 && img[p + 1] < 40 && img[p + 2] < 40 && img[p + 3] > 100) { bk++; }",
                    "              }",
                    "            }",
                    "            var now = Date.now();",
                    "            var key = cv.width + 'x' + cv.height + ':' + op + ':' + bk;",
                    "            if (cv.__lastSig === key && now - (cv.__lastT || 0) < 20000) { continue; }",
                    "            cv.__lastSig = key; cv.__lastT = now;",
                    "            var avg = op ? ('rgb(' + Math.round(rs / op) + ',' + Math.round(gs / op) + ',' + Math.round(bs / op) + ')') : 'none';",
                    "            window.chrome && chrome.webview && chrome.webview.postMessage('[overlayScan] size=' + cv.width + 'x' + cv.height + ' top=' + st.top + ' left=' + st.left + ' z=' + st.zIndex + ' patched=' + !!(c2 && c2.__bubblePatched) + ' opaque=' + op + ' blackpx=' + bk + ' avg=' + avg);",
                    "          } catch (eC) {}",
                    "        }",
                    "      } catch (eS) {}",
                    "    }, 1500);",
                    "    var origCreate = document.createElement.bind(document);",
                    "    document.createElement = function (tag) {",
                    "      var el = origCreate.apply(document, arguments);",
                    "      try {",
                    "        if (String(tag).toLowerCase() === 'canvas') {",
                    "          var origCtx = el.getContext.bind(el);",
                    "          el.getContext = function (type) {",
                    "            var ctx = origCtx.apply(el, arguments);",
                    "            try {",
                    "              if (ctx && !ctx.__bubblePatched) {",
                    "                ctx.__bubblePatched = true;",
                    "                var boundFill = ctx.fillText.bind(ctx);",
                    "                ctx.fillText = function (text) {",
                    "                  try {",
                    "                    var s = String(text);",
                    "                    if (s && /[^\\x00-\\x20\\x7F]/.test(s)) {",
                    "                      var f = this.font || '';",
                    "                      var fInfo = f;",
                    "                      if (f && /arial/i.test(f) && /[\\u0E00-\\u0E7F]/.test(s)) {",
                    "                        fInfo = '\"Leelawadee UI\", Tahoma, Arial';",
                    "                        this.font = f.replace(/arial/i, fInfo);",
                    "                      }",
                    "                      console.log('[bubbleText] font=' + f + ' | ' + s);",
                    "                      try { window.chrome && chrome.webview && chrome.webview.postMessage('[bubbleText] font=' + f + ' code=' + s.charCodeAt(0) + ' | ' + s); } catch (ePM) {}",
                    "                    } else if (!/[\\x21-\\x7E\\u0E00-\\uE7FF\\uFFFD]/.test(s)) {",
                    "                      try {",
                    "                        var codes = [];",
                    "                        for (var ci = 0; ci < Math.min(s.length, 12); ci++) { codes.push(s.charCodeAt(ci)); }",
                    "                        window.chrome && chrome.webview && chrome.webview.postMessage('[bubbleInvisible] font=' + (this.font || '') + ' len=' + s.length + ' codes=' + codes.join(','));",
                    "                        var cvI = this.canvas;",
                    "                        if (cvI && cvI.width <= 40 && cvI.height <= 40 && !cvI.__clearPending) {",
                    "                          cvI.__clearPending = true;",
                    "                          requestAnimationFrame(function () {",
                    "                            try {",
                    "                              cvI.__clearPending = false;",
                    "                              cvI.getContext('2d').clearRect(0, 0, cvI.width, cvI.height);",
                    "                            } catch (eCC) {}",
                    "                          });",
                    "                        }",
                    "                      } catch (eCI) {}",
                    "                    } else if (s === '') {",
                    "                      try {",
                    "                        var cvE = this.canvas;",
                    "                        if (cvE && !cvE.__scanPending) {",
                    "                          cvE.__scanPending = true;",
                    "                          requestAnimationFrame(function () {",
                    "                            try {",
                    "                              cvE.__scanPending = false;",
                    "                              var c2 = cvE.getContext('2d');",
                    "                              var img = c2.getImageData(0, 0, cvE.width, cvE.height).data;",
                    "                              var op = 0, rs = 0, gs = 0, bs = 0, minx = 1e9, miny = 1e9, maxx = -1, maxy = -1;",
                    "                              for (var p = 0; p < img.length; p += 4) {",
                    "                                if (img[p + 3] > 8) {",
                    "                                  op++; rs += img[p]; gs += img[p + 1]; bs += img[p + 2];",
                    "                                  var px = (p / 4) % cvE.width, py = Math.floor(p / 4 / cvE.width);",
                    "                                  if (px < minx) minx = px; if (px > maxx) maxx = px; if (py < miny) miny = py; if (py > maxy) maxy = py;",
                    "                                }",
                    "                              }",
                    "                              var avg = op ? ('rgb(' + Math.round(rs / op) + ',' + Math.round(gs / op) + ',' + Math.round(bs / op) + ')') : 'none';",
                    "                              window.chrome && chrome.webview && chrome.webview.postMessage('[plateScan] size=' + cvE.width + 'x' + cvE.height + ' opaque=' + op + ' bbox=' + minx + ',' + miny + '-' + maxx + ',' + maxy + ' avg=' + avg);",
                    "                            } catch (eSC) {}",
                    "                          });",
                    "                        }",
                    "                      } catch (eQ) {}",
                    "                    }",
                    "                  } catch (eFT) {}",
                    "                  return boundFill.apply(null, arguments);",
                    "                };",
                    "                var boundFillRect = ctx.fillRect.bind(ctx);",
                    "                ctx.fillRect = function (x, y, w2, h2) {",
                    "                  try {",
                    "                    if (String(this.fillStyle) === 'rgba(0,0,0,0.4)') {",
                    "                      var st = (new Error().stack || '').replace(/[\\n]/g, ' << ').substring(0, 700);",
                    "                      try { window.chrome && chrome.webview && chrome.webview.postMessage('[dialogCapsule] canvas=' + this.canvas.width + 'x' + this.canvas.height + ' stack=' + st); } catch (eP3) {}",
                    "                    }",
                    "                  } catch (eFR) {}",
                    "                  return boundFillRect.apply(null, arguments);",
                    "                };",
                    "              }",
                    "            } catch (eCt) {}",
                    "            return ctx;",
                    "          };",
                    "        }",
                    "      } catch (eC) {}",
                    "      return el;",
                    "    };",
                    "  } catch (errC) {}",
                    "  }",
                    "})();"
                });
                standaloneShim = standaloneShim.Replace(
                    "@@DBG@@",
                    System.IO.File.Exists(System.IO.Path.Combine(BaseDir, ".canvas_debug.txt")) ? "true" : "false");
                // tell the shim which slot's bridge this window talks to
                standaloneShim = standaloneShim.Replace(
                    "@@BOTPORT@@",
                    "window.__roBotPort = " + (6901 + 2 * botSlot) + ";");
                var shimTask = webView.CoreWebView2
                    .AddScriptToExecuteOnDocumentCreatedAsync(standaloneShim);
                webView.CoreWebView2.WebMessageReceived += (s2, e2) =>
                {
                    try
                    {
                        var msg = e2.TryGetWebMessageAsString();
                        if (!string.IsNullOrEmpty(msg) && msg.StartsWith("[", StringComparison.Ordinal))
                        {
                            System.IO.File.AppendAllText(
                                System.IO.Path.Combine(BaseDir, "dustin_webmsg.log"),
                                DateTime.Now.ToString("HH:mm:ss.fff") + " " + msg + "\r\n",
                                new System.Text.UTF8Encoding(false));
                        }
                    }
                    catch (Exception exIgnored) { }
                };

                webView.CoreWebView2.Navigate("https://m.dustin-ro.com/");
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.ToString(), "Config failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        };

        Application.Run(form);
    }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr FindWindow(string cls, string title);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr h, int cmd);

        // ---- kill-on-close job object ----
        // The whole bot stack (KoreSettings -> perl) is assigned to a Windows
        // job. When THIS process dies - normal close, crash, Task Manager kill -
        // the OS terminates the job members. Unlike the WM_CLOSE handshake this
        // cannot be skipped by a busy/hung UI thread, so no stack (and no game
        // session) can outlive its window.
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetInformationJobObject(IntPtr hJob, int infoClass, IntPtr lpInfo, int cbInfoLength);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [StructLayout(LayoutKind.Sequential)]
        struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public IntPtr MinimumWorkingSetSize;
            public IntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public IntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct JOBOBJECT_IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public JOBOBJECT_IO_COUNTERS IoInfo;
            public IntPtr ProcessMemoryLimit;
            public IntPtr JobMemoryLimit;
            public IntPtr PeakProcessMemoryUsed;
            public IntPtr PeakJobMemoryUsed;
        }

        const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;
        const int JobObjectExtendedLimitInformation = 9;
        static IntPtr jobHandle = IntPtr.Zero;

        static void EnsureKillOnCloseJob()
        {
            if (jobHandle != IntPtr.Zero) return;
            try
            {
                jobHandle = CreateJobObject(IntPtr.Zero, null);
                if (jobHandle == IntPtr.Zero) return;
                var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
                int len = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
                IntPtr buf = Marshal.AllocHGlobal(len);
                try
                {
                    Marshal.StructureToPtr(info, buf, false);
                    SetInformationJobObject(jobHandle, JobObjectExtendedLimitInformation, buf, len);
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            catch { jobHandle = IntPtr.Zero; }
        }

        // --- One-click launcher helpers (portable: everything resolved relative to this exe) ---
        static readonly string BaseDir = System.IO.Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location);
        static readonly string SettingsExe = System.IO.Path.Combine(BaseDir, "KoreSettings.exe");

        static bool PortAliveNow(int port)
        {
            try
            {
                var c = new System.Net.Sockets.TcpClient();
                var r = c.BeginConnect("127.0.0.1", port, null, null);
                bool ok = r.AsyncWaitHandle.WaitOne(400, false);
                bool conn = ok && c.Connected;
                try { c.Close(); } catch { }
                return conn;
            }
            catch { return false; }
        }

        static void LaunchThenGame()
        {
            // KoreSettings owns the whole bot stack in-process now
            // (DustinBridge.dll + OpenKore perl). Each slot launches its own
            // KoreSettings with --slot N (a duplicate just exits via its
            // per-slot mutex). The game only makes sure it is running, then
            // waits for ITS slot's relay ports before loading the game page.
            try
            {
                EnsureKillOnCloseJob();
                // --parent lets KoreSettings notice our death even if the job
                // object is unavailable (older Windows / job nesting limits).
                var child = System.Diagnostics.Process.Start(
                    SettingsExe,
                    "--slot " + botSlot + " --parent " + System.Diagnostics.Process.GetCurrentProcess().Id);
                if (child != null && jobHandle != IntPtr.Zero)
                {
                    try { AssignProcessToJobObject(jobHandle, child.Handle); } catch { }
                }
            }
            catch (Exception ex) { MessageBox.Show(ex.ToString(), "Cannot start KoreSettings"); }

            // wait up to 60s for this slot's bridge (6901+2N) + kore proxy (7001+2N)
            int gamePort = 6901 + 2 * botSlot, proxyPort = 7001 + 2 * botSlot;
            for (int i = 0; i < 120 && (!PortAliveNow(gamePort) || !PortAliveNow(proxyPort)); i++)
                System.Threading.Thread.Sleep(500);
            if (!PortAliveNow(gamePort) || !PortAliveNow(proxyPort))
            {
                MessageBox.Show("สแตกบอทยังไม่พร้อม (สะพาน " + gamePort + " / Kore " + proxyPort + ")\n" +
                    "เปิดหน้าต่าง DustinKore Control แล้วกด 'เริ่ม Kore' หากยังไม่ขึ้น",
                    "รอสแตกนาน", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
