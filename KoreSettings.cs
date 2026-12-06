// DustinKoreSettings - two-tab UI for the Dustin RO OpenKore bot:
//   Tab 1 "ตั้งค่า"  : attackAuto switch, useSelf_item auto-pot block, mon_control table
//   Tab 2 "คอนโซล"   : live bot console (logs/console_live.txt via ConsoleBridge plugin),
//                      command input (control/_console_in.txt), HP/SP/exp status,
//                      nearby-monster list.
// Changes are picked up by the AutoReloadControl plugin automatically.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace DustinKoreSettings
{
    public class MainForm : Form
    {
        static readonly string BaseDir = Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location);
        // Multi-window slots: slot 0 keeps the original paths/ports; slot N>0
        // gets its own control_N / logs_N / ports so each window has an
        // independent bot. Properties (not readonly fields) because Slot is
        // parsed in Main() after the type initializer runs.
        static int Slot = 0;
        // PID of the DustinWeb window that launched us (0 = started by hand).
        // If that process dies we close ourselves, because a settings window
        // that outlives its game window keeps the account logged in and makes
        // the next launch fail with "already logged in".
        static int ParentPid = 0;
        static int GameWsPort { get { return 6901 + 2 * Slot; } }
        static int KoreUpPort { get { return 6902 + 2 * Slot; } }
        static int KoreProxyPort { get { return 7001 + 2 * Slot; } }
        static string ControlDir { get { return Path.Combine(BaseDir, "OpenKore", Slot == 0 ? "control" : "control_" + Slot); } }
        static string ConfigFile { get { return Path.Combine(ControlDir, "config.txt"); } }
        static string MonControlFile { get { return Path.Combine(ControlDir, "mon_control.txt"); } }
        static readonly string OpenKoreDir = Path.Combine(BaseDir, "OpenKore");
        static readonly string PerlExe = Path.Combine(BaseDir, "Perl32", "perl", "bin", "perl.exe");
        static string LogsDir { get { return Path.Combine(BaseDir, "OpenKore", Slot == 0 ? "logs" : "logs_" + Slot); } }
        static string ConsoleInFile { get { return Path.Combine(ControlDir, "_console_in.txt"); } }
        const string BlockBegin = "##### DustinKoreSettings BEGIN";
        const string BlockEnd = "##### DustinKoreSettings END";
        const string SkillBegin = "##### DustinKoreSettings SKILL BEGIN";
        const string SkillEnd = "##### DustinKoreSettings SKILL END";
        const string HealerBegin = "##### DustinKoreSettings HEALER BEGIN";
        const string HealerEnd = "##### DustinKoreSettings HEALER END";
        const string AtkBegin = "##### DustinKoreSettings ATK BEGIN";
        const string AtkEnd = "##### DustinKoreSettings ATK END";

        // ---- tab 1 controls ----
        ComboBox cmbAttackAuto;
        CheckBox chkPot;
        DataGridView gridPot;
        DataGridView grid;
        TextBox txtNewMon;
        ComboBox cmbWhat;
        Button btnAdd;
        Label lblStatus;
        TextBox txtSearch;
        ListBox lstSearch;
        List<string> allMonsters = new List<string>();
        List<string> monstersInMap = new List<string>(); // filtered by selected farm map
        // farm map (lockMap) Tab 1 controls
        ComboBox cmbMap;
        CheckBox chkMapFilter;
        CheckBox chkLockOnly;
        Label lblMapInfo;
        Dictionary<string, List<string>> spawnByMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        // auto skill (useSelf_skill) controls
        CheckBox chkSkill;
        DataGridView gridSk;
        List<string> skillNames = new List<string>();
        // attackSkill controls (mage/archer attack spells cast ON MONSTERS)
        CheckBox chkAtk;
        DataGridView gridAtk;
        // sitAuto controls
        NumericUpDown numSitHpLower, numSitHpUpper, numSitSpLower;
        CheckBox chkSitIdle;
        // healer/party tab controls (follow + partySkill Heal, no attack)
        CheckBox chkHealer;
        TextBox txtHealerTarget;
        NumericUpDown numFollowDist, numHealHp, numHealLvl, numHealSp;
        CheckBox chkBuffBless, chkBuffAgi;
        // config profile switcher (whole config.txt + mon_control.txt sets)
        ComboBox cmbProfile;
        // pause/resume bot (hand control to the player)
        Button btnPause;
        bool botPaused;

        // ---- tab 2/3/4 console controls ----
        RichTextBox rtLog;
        TextBox txtCmd;
        ListBox lstNear;
        Label lblHp, lblSp, lblExp, lblMap, lblCore;
        Button btnStartKore;
        RichTextBox rtPkt;
        RichTextBox rtBridge;
        Label lblBridge;
        Button btnRestartBridge;

        // ---- console tail state ----
        System.Windows.Forms.Timer timer;
        Dictionary<string, long> readOffsets = new Dictionary<string, long>();
        readonly Encoding LogEnc = Encoding.UTF8;
        System.Text.RegularExpressions.Regex rxAnsi = new System.Text.RegularExpressions.Regex("\x1b\\[[0-9;]*[A-Za-z]");
        System.Text.RegularExpressions.Regex rxHpSp = new System.Text.RegularExpressions.Regex(@"\[\s*(\d+)/(\d+)\]");
        System.Text.RegularExpressions.Regex rxMon = new System.Text.RegularExpressions.Regex(@"\[dist=([0-9.]+)\]\s*Monster\s+(.+?)\s*\(\d+\)");
        System.Text.RegularExpressions.Regex rxCoord = new System.Text.RegularExpressions.Regex(@"Your Coordinates:\s*([^\r\n]*)");
        System.Text.RegularExpressions.Regex rxExp = new System.Text.RegularExpressions.Regex(@"You have gained\s+\d+/\d+\s+\(([\d.]+)%/([\d.]+)%\) Exp");
        Dictionary<string, Tuple<double, DateTime>> nearMon = new Dictionary<string, Tuple<double, DateTime>>(StringComparer.OrdinalIgnoreCase);
        double expAcc = 0;

        // keep displayName <-> mon_control action value in ONE place so every
        // writer/reader uses the exact same combo display strings
        static readonly string[] ActText = { "ตีตามปกติ (1)", "ไม่ตี จนกว่ามันโจมตี (0)", "ไม่สนใจเลย (-1)" };

        public MainForm()
        {
            Text = Slot == 0 ? "DustinKore Control" : "DustinKore Control (ช่อง " + Slot + ")";
            Width = 1020;
            Height = 700;
            MinimumSize = new Size(860, 520);
            Font = new Font("Segoe UI", 9.5f);
            StartPosition = FormStartPosition.CenterScreen;

            var tabs = new TabControl { Dock = DockStyle.Fill };
            var tabSet = new TabPage("ตั้งค่า");
            var tabCon = new TabPage("คอนโซลบอท");
            var tabPkt = new TabPage("Packet Dump");
            var tabBr = new TabPage("สะพาน Bridge");
            tabSet.AutoScroll = true;
            tabs.TabPages.Add(tabSet);
            tabs.TabPages.Add(tabCon);
            tabs.TabPages.Add(tabPkt);
            tabs.TabPages.Add(tabBr);
            Controls.Add(tabs);

            BuildSettingsTab(tabSet);
            BuildConsoleTab(tabCon);
            BuildPacketTab(tabPkt);
            BuildBridgeTab(tabBr);

            Load -= null;
            Load += (s, e) =>
            {
                CleanupOrphans();        // never reuse a dead-session kore ("โปรดรอ" freeze)
                EnsureKoreRunning(true); // auto-start kore (headless) if nothing on :7001
                AutoStartTail();
                WatchParent();
            };
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Order is critical. Stop the relay FIRST so it can send a WS close
            // frame upstream and drop the kore lane while this process is still
            // alive; only then kill kore. The old order (perl first) left the
            // login-server session registered, so the next window was answered
            // with "already logged in" / "โปรดรอ".
            try { DustinBridgeCore.Stop(); } catch { }
            try { System.Threading.Thread.Sleep(150); } catch { }   // let the close frame flush
            try
            {
                if (koreProc != null && !koreProc.HasExited) koreProc.Kill();
            }
            catch { }
            try { CleanupOrphans(1500); } catch { }
            // If this Control window is closed first, the game window of the
            // same slot cannot work anymore (its bridge lane is gone) - close
            // it gracefully too. No waiting: it handles its own shutdown
            // (and closing this UI again here is harmless, we are exiting).
            try
            {
                string want = Slot == 0 ? "Dustin-RO Web" : "Dustin-RO Web #" + (Slot + 1);
                foreach (var p in System.Diagnostics.Process.GetProcessesByName("DustinWeb"))
                {
                    string t = "";
                    try { t = p.MainWindowTitle ?? ""; } catch { }
                    if (t == want) { try { p.CloseMainWindow(); } catch { } }
                }
            }
            catch { }
            base.OnFormClosing(e);
        }

        void SpawnBridge()
        {
            // bridge runs INSIDE this process now (DustinBridge.dll) - no
            // separate exe, no supervisor respawn race, no zombie processes.
            // Each slot starts its own relay on its own ports.
            try { DustinBridgeCore.Start(Slot); }
            catch { }
        }

        // Kill leftover processes from a previous session. Two kore processes
        // sharing one account make the server instantly close the login
        // socket, which is exactly the "โปรดรอ" freeze after login.
        // Scoped to this bundle (matched by PerlExe path) so a dev copy in
        // another folder is never touched.
        void CleanupOrphans() { CleanupOrphans(4500); }

        void CleanupOrphans(int portWaitMs)
        {
            try
            {
                foreach (var p in System.Diagnostics.Process.GetProcessesByName("DustinBridge"))
                {
                    try { p.Kill(); } catch { }
                }
            }
            catch { }
            try
            {
                // Kill only THIS slot's leftover kore: slot 0 = perl without any
                // --control arg (old-style), slot N = perl with --control=control_N.
                // Other slots' kores belong to other windows - never touch them.
                string wantControl = "--control=control_" + Slot;
                foreach (var mo in new System.Management.ManagementObjectSearcher(
                    "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name='perl.exe'").Get())
                {
                    string cl = Convert.ToString(mo["CommandLine"]);
                    if (cl == null || cl.Length == 0) continue;
                    if (cl.IndexOf(PerlExe, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (cl.IndexOf("openkore.pl", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    bool hasControl = cl.IndexOf("--control", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (Slot == 0) { if (hasControl) continue; }
                    else if (cl.IndexOf(wantControl, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    try
                    {
                        System.Diagnostics.Process.GetProcessById(Convert.ToInt32(mo["ProcessId"])).Kill();
                    }
                    catch { }
                }
            }
            catch { }
            for (int ms = 0; ms < portWaitMs && PortAlive(KoreProxyPort); ms += 150) System.Threading.Thread.Sleep(150);
            for (int ms = 0; ms < portWaitMs && PortAlive(GameWsPort); ms += 150) System.Threading.Thread.Sleep(150);
        }

        // ================= TAB 1 =================
        void BuildSettingsTab(TabPage tp)
        {
            var y = 12;
            // ---- LEFT column (width 525): attack / potions / monsters ----
            var gb1 = new GroupBox { Text = "การโจมตี", Left = 10, Top = y, Width = 525, Height = 70 };
            gb1.Controls.Add(new Label { Text = "รูปแบบ:", Left = 12, Top = 28, AutoSize = true });
            cmbAttackAuto = new ComboBox { Left = 75, Top = 24, Width = 300, DropDownStyle = ComboBoxStyle.DropDownList };
            cmbAttackAuto.Items.AddRange(new object[]
            {
                "2 = ตีรุนแรง (ค่าเริ่มต้น kore)",
                "1 = ตีปกติ",
                "0 = ไม่ตีเอง (ให้เราควบคุมเกมเอง)"
            });
            gb1.Controls.Add(cmbAttackAuto);
            // pause/resume: `ai off` freezes ALL bot activity so the player
            // has full manual control (sell at NPC, walk around, loot...);
            // `ai auto` hands control back to the bot. Runtime only - it is
            // not written to config.txt, so a fresh kore starts unpaused.
            btnPause = new Button { Left = 388, Top = 17, Width = 124, Height = 27, Text = "พักบอท (ให้เราเล่นเอง)" };
            btnPause.Click += (s, e) =>
            {
                try
                {
                    if (!botPaused)
                    {
                        SendCommand("ai off");
                        botPaused = true;
                        btnPause.Text = "ให้บอททำงานต่อ";
                        btnPause.BackColor = Color.FromArgb(255, 255, 190);
                        lblStatus.Text = "พักบอทแล้ว - คุณควบคุมตัวละครเองได้ ✅";
                    }
                    else
                    {
                        SendCommand("ai clear");
                        SendCommand("ai auto");
                        botPaused = false;
                        btnPause.Text = "พักบอท (ให้เราเล่นเอง)";
                        btnPause.UseVisualStyleBackColor = true;
                        lblStatus.Text = "บอทกลับมาทำงานแล้ว ✅";
                    }
                }
                catch (Exception ex) { lblStatus.Text = "สั่งไม่ผ่าน: " + ex.Message; }
            };
            gb1.Controls.Add(btnPause);
            tp.Controls.Add(gb1);

            // profile switcher directly under the attack group (used often)
            BuildProfileGroup(tp, 90);
            y += 156;
            var gb2 = new GroupBox { Text = "ใช้ยาอัตโนมัติ (useSelf_item) - เพิ่มได้หลายชิ้น", Left = 10, Top = y, Width = 525, Height = 128 };
            chkPot = new CheckBox { Text = "เปิดใช้งาน", Left = 12, Top = 20, AutoSize = true };
            gb2.Controls.Add(chkPot);
            gridPot = new DataGridView
            {
                Left = 12, Top = 42, Width = 356, Height = 78,
                AutoGenerateColumns = false, AllowUserToAddRows = false, RowHeadersVisible = false
            };
            gridPot.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "ชื่อยา", Name = "item", Width = 190 });
            gridPot.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "HP ต่ำกว่า %", Name = "hp", Width = 80 });
            gridPot.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "SP ต่ำกว่า %", Name = "sp", Width = 80 });
            gridPot.DataError += (s, e2) => { };
            gb2.Controls.Add(gridPot);
            var btnPotAdd = new Button { Text = "เพิ่ม", Left = 378, Top = 55, Width = 120, Height = 28 };
            btnPotAdd.Click += (s, e) => gridPot.Rows.Add("Novice Potion", "60", "0");
            gb2.Controls.Add(btnPotAdd);
            var btnPotDel = new Button { Text = "ลบที่เลือก", Left = 378, Top = 88, Width = 120, Height = 28 };
            btnPotDel.Click += (s, e) =>
            {
                if (gridPot.CurrentRow != null) gridPot.Rows.Remove(gridPot.CurrentRow);
            };
            gb2.Controls.Add(btnPotDel);
            tp.Controls.Add(gb2);

            y += 136;
            var gb3 = new GroupBox { Text = "มอนที่จะไม่โจมตี (mon_control)", Left = 10, Top = y, Width = 525, Height = 250 };
            grid = new DataGridView
            {
                Left = 12, Top = 22, Width = 372, Height = 210,
                AutoGenerateColumns = false, AllowUserToAddRows = false, RowHeadersVisible = false
            };
            var colName = new DataGridViewTextBoxColumn { HeaderText = "ชื่อมอนสเตอร์", Name = "mon", Width = 230 };
            var colAct = new DataGridViewComboBoxColumn
            {
                HeaderText = "การกระทำ", Name = "act", Width = 130,
                Items = { ActText[0], ActText[1], ActText[2] }
            };
            grid.Columns.Add(colName);
            grid.Columns.Add(colAct);
            grid.DataError += (s, e2) => { }; // swallow combo paint glitches
            gb3.Controls.Add(grid);

            var lblAdd = new Label { Text = "เพิ่ม:", Left = 395, Top = 25, AutoSize = true };
            gb3.Controls.Add(lblAdd);
            txtNewMon = new TextBox { Left = 395, Top = 48, Width = 118 };
            gb3.Controls.Add(txtNewMon);
            cmbWhat = new ComboBox { Left = 395, Top = 75, Width = 118, DropDownStyle = ComboBoxStyle.DropDownList };
            cmbWhat.Items.AddRange(new object[] { ActText[0], ActText[1], ActText[2] });
            cmbWhat.SelectedIndex = 1;
            gb3.Controls.Add(cmbWhat);
            btnAdd = new Button { Text = "เพิ่มเข้าลิสต์", Left = 395, Top = 105, Width = 118, Height = 28 };
            btnAdd.Click += (s, e) =>
            {
                var name = txtNewMon.Text.Trim();
                if (name.Length == 0) return;
                grid.Rows.Add(name, cmbWhat.Text);
                txtNewMon.Clear();
            };
            gb3.Controls.Add(btnAdd);

            var lblSearch = new Label { Text = "ค้นหามอน:", Left = 395, Top = 140, AutoSize = true };
            gb3.Controls.Add(lblSearch);
            txtSearch = new TextBox { Left = 395, Top = 160, Width = 118 };
            gb3.Controls.Add(txtSearch);
            lstSearch = new ListBox { Left = 395, Top = 184, Width = 118, Height = 48 };
            lstSearch.DoubleClick += (s, e) =>
            {
                if (lstSearch.SelectedItem != null)
                    grid.Rows.Add(lstSearch.SelectedItem.ToString(), cmbWhat.Text);
            };
            gb3.Controls.Add(lstSearch);
            txtSearch.TextChanged += (s, e) =>
            {
                lstSearch.Items.Clear();
                var q = txtSearch.Text.Trim();
                if (q.Length < 1) return;
                var source = (chkMapFilter.Checked && cmbMap.Text.Trim().Length > 0 && monstersInMap.Count > 0)
                    ? monstersInMap : allMonsters;
                var matches = source
                    .Where(m2 => m2.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                    .Take(60);
                foreach (var m2 in matches) lstSearch.Items.Add(m2);
            };
            tp.Controls.Add(gb3);

            // left column bottom: sitAuto group + save row (explicit Tops, keep y untouched for right column)
            BuildSitGroup(tp, 552);
            AddSaveRow(tp, 652);

            // ---- RIGHT column (x=549): farm map / skills / attack skills / save row ----
            BuildFarmMapGroup(tp, 12);
            BuildSkillGroup(tp, 136);
            BuildAttackGroup(tp, 272);
            AddSaveRow(tp, 408, RX);
            BuildHealerGroup(tp, 448);

            // load existing values only AFTER every control exists
            LoadSettings();
            LoadMonsters();
            LoadMapSpawns();
            LoadSkillNames();
        }

        // ---- healer/party group (settings tab, right column): follow the
        // leader, heal party members, never attack ----
        void BuildHealerGroup(TabPage tp, int y)
        {
            var gbF = new GroupBox { Text = "ฮีลปาร์ตี้ (เดินตามตัวหลัก + ฮีลเฉพาะคนในปาร์ตี้ ไม่ตีมอน)", Left = RX, Top = y, Width = 440, Height = 224 };
            chkHealer = new CheckBox { Text = "เปิดโหมดฮีลเลอร์", Left = 12, Top = 20, AutoSize = true };
            gbF.Controls.Add(chkHealer);

            gbF.Controls.Add(new Label { Text = "ชื่อตัวหลักที่ตาม:", Left = 12, Top = 52, AutoSize = true });
            txtHealerTarget = new TextBox { Left = 145, Top = 48, Width = 250 };
            gbF.Controls.Add(txtHealerTarget);

            gbF.Controls.Add(new Label { Text = "ระยะเดินตาม (เม็ด):", Left = 12, Top = 84, AutoSize = true });
            numFollowDist = new NumericUpDown { Left = 145, Top = 80, Width = 56, Minimum = 1, Maximum = 10, Value = 3 };
            gbF.Controls.Add(numFollowDist);

            gbF.Controls.Add(new Label { Text = "ฮีลเพื่อนเมื่อ HP < (%):", Left = 12, Top = 116, AutoSize = true });
            numHealHp = new NumericUpDown { Left = 155, Top = 112, Width = 52, Minimum = 10, Maximum = 99, Value = 80 };
            gbF.Controls.Add(numHealHp);

            gbF.Controls.Add(new Label { Text = "ระดับ Heal:", Left = 230, Top = 116, AutoSize = true });
            numHealLvl = new NumericUpDown { Left = 318, Top = 112, Width = 52, Minimum = 1, Maximum = 10, Value = 10 };
            gbF.Controls.Add(numHealLvl);

            gbF.Controls.Add(new Label { Text = "ใช้เมื่อ SP > (%):", Left = 12, Top = 148, AutoSize = true });
            numHealSp = new NumericUpDown { Left = 145, Top = 144, Width = 56, Minimum = 0, Maximum = 99, Value = 15 };
            gbF.Controls.Add(numHealSp);

            // party buffs: cast on party members whenever the status is missing
            gbF.Controls.Add(new Label { Text = "สกิลเสริมเพื่อน:", Left = 12, Top = 178, AutoSize = true });
            chkBuffBless = new CheckBox { Text = "Blessing", Left = 130, Top = 174, AutoSize = true, Checked = true };
            gbF.Controls.Add(chkBuffBless);
            chkBuffAgi = new CheckBox { Text = "Agi Up", Left = 220, Top = 174, AutoSize = true, Checked = true };
            gbF.Controls.Add(chkBuffAgi);

            gbF.Controls.Add(new Label
            {
                Text = "ต้องเข้าปาร์ตี้เดียวกับตัวหลักในเกมก่อน (บันทึกด้วยปุ่ม บันทึก ด้านบน)",
                Left = 12, Top = 198, AutoSize = true,
                ForeColor = Color.FromArgb(90, 90, 90)
            });
            tp.Controls.Add(gbF);

            // restore saved values
            LoadHealerValues();
        }

        // re-read the healer controls from the HEALER region of config.txt
        // (called at build time and again after applying a profile)
        void LoadHealerValues()
        {
            var cfg = ReadText(ConfigFile);
            int h1 = cfg.IndexOf(HealerBegin, StringComparison.Ordinal);
            if (h1 >= 0)
            {
                var hseg = cfg.Substring(h1);
                int h2 = hseg.IndexOf(HealerEnd, StringComparison.Ordinal);
                if (h2 > 0) hseg = hseg.Substring(0, h2);
                chkHealer.Checked = System.Text.RegularExpressions.Regex.IsMatch(hseg, @"(?m)^follow\s+1\r?$");
                var mt = System.Text.RegularExpressions.Regex.Match(hseg, @"(?m)^followTarget\s+([^\r\n]*)");
                txtHealerTarget.Text = mt.Success ? mt.Groups[1].Value.Trim() : "";
                var md = System.Text.RegularExpressions.Regex.Match(hseg, @"(?m)^followDistance\s+(\d+)");
                if (md.Success) numFollowDist.Value = ParseClamp(md.Groups[1].Value, numFollowDist);
                var mh2 = System.Text.RegularExpressions.Regex.Match(hseg, @"(?m)^target_hp < (\d+)%");
                if (mh2.Success) numHealHp.Value = ParseClamp(mh2.Groups[1].Value, numHealHp);
                var ml = System.Text.RegularExpressions.Regex.Match(hseg, @"(?m)^\tlvl\s+(\d+)");
                if (ml.Success) numHealLvl.Value = ParseClamp(ml.Groups[1].Value, numHealLvl);
                var msp = System.Text.RegularExpressions.Regex.Match(hseg, @"(?m)^sp > (\d+)%");
                if (msp.Success) numHealSp.Value = ParseClamp(msp.Groups[1].Value, numHealSp);
                // buffs default ON (fresh UI); disabled only if that partySkill
                // exists with "disabled 1" in the saved region. Blocks are
                // written with handles (AL_BLESSING/AL_INCAGI), but accept the
                // old display-name form too.
                var mB = System.Text.RegularExpressions.Regex.Match(hseg, @"partySkill (?:AL_BLESSING|Blessing)\s*\{[^}]*disabled\s+(\d)");
                if (mB.Success) chkBuffBless.Checked = mB.Groups[1].Value != "1";
                var mA = System.Text.RegularExpressions.Regex.Match(hseg, @"partySkill (?:AL_INCAGI|Increase AGI)\s*\{[^}]*disabled\s+(\d)");
                if (mA.Success) chkBuffAgi.Checked = mA.Groups[1].Value != "1";
            }
        }

        // ---- sitAuto group: when to sit and rest - left column, under mon_control ----
        void BuildSitGroup(TabPage tp, int y)
        {
            var gbSit = new GroupBox { Text = "นั่งพัก (sitAuto) - HP/SP ต่ำกว่ากี่ % ให้นั่งฟื้น", Left = 10, Top = y, Width = 525, Height = 92 };
            var lbl1 = new Label { Text = "HP นั่งเมื่อต่ำกว่า", Left = 12, Top = 27, AutoSize = true };
            gbSit.Controls.Add(lbl1);
            numSitHpLower = new NumericUpDown { Left = 128, Top = 23, Width = 52, Minimum = 0, Maximum = 100, Value = 40 };
            gbSit.Controls.Add(numSitHpLower);
            var lbl2 = new Label { Text = "ลุกเมื่อ HP ถึง", Left = 196, Top = 27, AutoSize = true };
            gbSit.Controls.Add(lbl2);
            numSitHpUpper = new NumericUpDown { Left = 288, Top = 23, Width = 52, Minimum = 0, Maximum = 100, Value = 100 };
            gbSit.Controls.Add(numSitHpUpper);

            var lbl3 = new Label { Text = "SP นั่งเมื่อต่ำกว่า", Left = 12, Top = 59, AutoSize = true };
            gbSit.Controls.Add(lbl3);
            numSitSpLower = new NumericUpDown { Left = 128, Top = 55, Width = 52, Minimum = 0, Maximum = 100, Value = 0 };
            gbSit.Controls.Add(numSitSpLower);
            chkSitIdle = new CheckBox { Text = "นั่งพักเมื่อไม่มีอะไรทำ (idle) - 0 = ปิด", Left = 196, Top = 55, AutoSize = true, Checked = true };
            gbSit.Controls.Add(chkSitIdle);
            tp.Controls.Add(gbSit);
        }

        // ---- config profiles: a profile is a named snapshot of the slot's
        // whole config.txt + mon_control.txt, stored in control_N\profiles\<name>\.
        // Applying one overwrites the live files; kore's AutoReloadControl
        // picks the change up by itself (~2 s), same as the save button. ----
        string ProfilesDir { get { return Path.Combine(ControlDir, "profiles"); } }

        void BuildProfileGroup(TabPage tp, int y)
        {
            var gbP = new GroupBox { Text = "โปรไฟล์ config (สลับชุดตั้งค่าทั้งหมด: config + mon_control)", Left = 10, Top = y, Width = 525, Height = 60 };
            gbP.Controls.Add(new Label { Text = "โปรไฟล์:", Left = 12, Top = 24, AutoSize = true });
            cmbProfile = new ComboBox { Left = 70, Top = 20, Width = 190, DropDownStyle = ComboBoxStyle.DropDownList };
            gbP.Controls.Add(cmbProfile);
            var btnProfUse = new Button { Text = "ใช้โปรไฟล์", Left = 248, Top = 17, Width = 78, Height = 27 };
            btnProfUse.Click += (s, e) => ApplyProfile();
            gbP.Controls.Add(btnProfUse);
            var btnProfSave = new Button { Text = "บันทึก", Left = 332, Top = 17, Width = 62, Height = 27 };
            btnProfSave.Click += (s, e) => SaveProfile();
            gbP.Controls.Add(btnProfSave);
            var btnProfNew = new Button { Text = "สร้างใหม่", Left = 400, Top = 17, Width = 72, Height = 27 };
            btnProfNew.Click += (s, e) => CreateProfile();
            gbP.Controls.Add(btnProfNew);
            var btnProfDel = new Button { Text = "ลบ", Left = 476, Top = 17, Width = 40, Height = 27 };
            btnProfDel.Click += (s, e) => DeleteProfile();
            gbP.Controls.Add(btnProfDel);
            tp.Controls.Add(gbP);
            RefreshProfiles();
        }

        void RefreshProfiles()
        {
            if (cmbProfile == null) return;
            var keep = cmbProfile.SelectedItem as string;
            cmbProfile.Items.Clear();
            try
            {
                if (Directory.Exists(ProfilesDir))
                    foreach (var d in Directory.GetDirectories(ProfilesDir))
                        cmbProfile.Items.Add(Path.GetFileName(d));
            }
            catch { }
            if (cmbProfile.Items.Count == 0)
                cmbProfile.Items.Add("(ยังไม่มีโปรไฟล์ - กด บันทึก... เพื่อเก็บชุดปัจจุบัน)");
            var idx = keep != null ? cmbProfile.Items.IndexOf(keep) : -1;
            cmbProfile.SelectedIndex = idx >= 0 ? idx : 0;
        }

        // strip filesystem-hostile characters and cap the length
        string SafeName(string n)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var ch in (n ?? "").Trim())
            {
                if (ch == '"' || ch == '<' || ch == '>' || ch == '|' || ch == ':' ||
                    ch == '*' || ch == '?' || ch == '\\' || ch == '/' || ch == '.') continue;
                sb.Append(ch);
            }
            var r = sb.ToString().Trim();
            return r.Length == 0 ? null : r.Substring(0, Math.Min(r.Length, 60));
        }

        string AskName(string title)
        {
            var f = new Form
            {
                Width = 400, Height = 160, Text = title,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false
            };
            f.Font = Font;
            var tb = new TextBox { Left = 20, Top = 25, Width = 340 };
            f.Controls.Add(tb);
            var ok = new Button { Text = "ตกลง", Left = 170, Top = 68, Width = 85, Height = 28, DialogResult = DialogResult.OK };
            f.Controls.Add(ok);
            var cancel = new Button { Text = "ยกเลิก", Left = 262, Top = 68, Width = 98, Height = 28, DialogResult = DialogResult.Cancel };
            f.Controls.Add(cancel);
            f.AcceptButton = ok;
            f.CancelButton = cancel;
            return f.ShowDialog(this) == DialogResult.OK ? tb.Text : null;
        }

        // overwrite the profile currently selected in the dropdown (one click,
        // like saving a document); falls back to creating one if nothing selected
        void SaveProfile()
        {
            var selected = cmbProfile.SelectedItem as string;
            if (selected == null || selected.StartsWith("(ยังไม่มี")) { CreateProfile(); return; }
            // flush the current UI into config.txt + mon_control.txt FIRST so
            // the profile captures what the user sees, not stale disk values
            OnSave(null, null);
            WriteProfile(SafeName(selected), Path.Combine(ProfilesDir, selected));
        }

        // new profile: flush UI to files, ask for a name, confirm overwrite
        void CreateProfile()
        {
            OnSave(null, null);
            var name = SafeName(AskName("ตั้งชื่อโปรไฟล์ใหม่ (เช่น ฟาร์ม Picky)"));
            if (name == null) return;
            var dir = Path.Combine(ProfilesDir, name);
            if (Directory.Exists(dir) &&
                MessageBox.Show("โปรไฟล์ \"" + name + "\" มีอยู่แล้ว - เขียนทับเดิม?",
                    "ยืนยัน", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            WriteProfile(name, dir);
        }

        void WriteProfile(string name, string dir)
        {
            if (name == null) return;
            try
            {
                // the caller already flushed the UI via OnSave, so the files
                // on disk match what the user sees right now
                Directory.CreateDirectory(dir);
                if (File.Exists(ConfigFile)) File.Copy(ConfigFile, Path.Combine(dir, "config.txt"), true);
                if (File.Exists(MonControlFile)) File.Copy(MonControlFile, Path.Combine(dir, "mon_control.txt"), true);
                lblStatus.Text = "บันทึกโปรไฟล์ \"" + name + "\" แล้ว ✅";
            }
            catch (Exception ex) { lblStatus.Text = "บันทึกโปรไฟล์ไม่ผ่าน: " + ex.Message; }
            RefreshProfiles();
            if (cmbProfile.Items.Contains(name)) cmbProfile.SelectedItem = name;
        }

        void ApplyProfile()
        {
            var name = cmbProfile.SelectedItem as string;
            if (string.IsNullOrEmpty(name) || name.StartsWith("(ยังไม่มี")) return;
            var dir = Path.Combine(ProfilesDir, name);
            var pc = Path.Combine(dir, "config.txt");
            var pm = Path.Combine(dir, "mon_control.txt");
            if (!File.Exists(pc) && !File.Exists(pm)) { lblStatus.Text = "โปรไฟล์นี้ว่างเปล่า"; return; }
            if (MessageBox.Show("สลับไปโปรไฟล์ \"" + name + "\"?\n(เขียนทับ config + mon_control ปัจจุบัน แล้ว kore โหลดใหม่เอง ~2 วิ)",
                "ยืนยัน", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try
            {
                if (File.Exists(pc)) File.Copy(pc, ConfigFile, true);
                if (File.Exists(pm)) File.Copy(pm, MonControlFile, true);
                // re-read every control/grid from the new files (LoadSettings
                // appends rows, so grids must be cleared first)
                gridPot.Rows.Clear();
                gridSk.Rows.Clear();
                gridAtk.Rows.Clear();
                grid.Rows.Clear();
                LoadSettings();
                LoadHealerValues();
                try
                {
                    File.WriteAllText(Path.Combine(ControlDir, ".autoreload_signal"),
                        DateTime.Now.Ticks.ToString(), new UTF8Encoding(false));
                    SendCommand("reload config");
                }
                catch { }
                lblStatus.Text = "ใช้โปรไฟล์ \"" + name + "\" แล้ว ✅";
            }
            catch (Exception ex) { lblStatus.Text = "สลับโปรไฟล์ไม่ผ่าน: " + ex.Message; }
        }

        void DeleteProfile()
        {
            var name = cmbProfile.SelectedItem as string;
            if (string.IsNullOrEmpty(name) || name.StartsWith("(ยังไม่มี")) return;
            if (MessageBox.Show("ลบโปรไฟล์ \"" + name + "\" ถาวร?", "ยืนยัน",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try
            {
                Directory.Delete(Path.Combine(ProfilesDir, name), true);
                lblStatus.Text = "ลบโปรไฟล์ \"" + name + "\" แล้ว";
            }
            catch (Exception ex) { lblStatus.Text = "ลบไม่ผ่าน: " + ex.Message; }
            RefreshProfiles();
        }

        // ---- auto skill (useSelf_skill) grid, same pattern as useSelf_item - right column ----
        void BuildSkillGroup(TabPage tp, int y)
        {
            var gb5 = new GroupBox { Text = "สกิลอัตโนมัติ (useSelf_skill) - เพิ่มได้หลายสกิล", Left = RX, Top = y, Width = 440, Height = 128 };
            chkSkill = new CheckBox { Text = "เปิดใช้งาน", Left = 12, Top = 20, AutoSize = true };
            gb5.Controls.Add(chkSkill);
            gridSk = new DataGridView
            {
                Left = 12, Top = 42, Width = 280, Height = 78,
                AutoGenerateColumns = false, AllowUserToAddRows = false, RowHeadersVisible = false
            };
            gridSk.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "ชื่อสกิล", Name = "skill", Width = 130 });
            gridSk.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "HP ต่ำกว่า %", Name = "hp", Width = 72 });
            gridSk.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "SP มากกว่า %", Name = "sp", Width = 72 });
            gridSk.DataError += (s, e2) => { };
            // autocomplete skill names while editing (like the old dropdown)
            var acList = new AutoCompleteStringCollection();
            gb5.Controls.Add(gridSk);
            var btnSkAdd = new Button { Text = "เพิ่ม", Left = 300, Top = 55, Width = 116, Height = 28 };
            btnSkAdd.Click += (s, e) => gridSk.Rows.Add("First Aid", "70", "10");
            gb5.Controls.Add(btnSkAdd);
            var btnSkDel = new Button { Text = "ลบที่เลือก", Left = 300, Top = 88, Width = 116, Height = 28 };
            btnSkDel.Click += (s, e) =>
            {
                if (gridSk.CurrentRow != null) gridSk.Rows.Remove(gridSk.CurrentRow);
            };
            gb5.Controls.Add(btnSkDel);
            gridSk.EditingControlShowing += (s, e3) =>
            {
                if (gridSk.CurrentCell != null && gridSk.CurrentCell.ColumnIndex == 0)
                {
                    var tb = e3.Control as TextBox;
                    if (tb != null)
                    {
                        acList.Clear();
                        foreach (var sk in skillNames) acList.Add(sk);
                        tb.AutoCompleteCustomSource = acList;
                        tb.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
                        tb.AutoCompleteSource = AutoCompleteSource.CustomSource;
                    }
                }
            };
            tp.Controls.Add(gb5);
        }

        // ---- attack skills (attackSkill) grid: spells cast ON MONSTERS (mage/archer) ----
        void BuildAttackGroup(TabPage tp, int y)
        {
            var gbA = new GroupBox { Text = "สกิลโจมตีมอน (attackSkill) - นักเวท/นักธนู ร่ายใส่มอนอัตโนมัติ", Left = RX, Top = y, Width = 440, Height = 128 };
            chkAtk = new CheckBox { Text = "เปิดใช้งาน", Left = 12, Top = 20, AutoSize = true, Checked = true };
            gbA.Controls.Add(chkAtk);
            gridAtk = new DataGridView
            {
                Left = 12, Top = 42, Width = 300, Height = 78,
                AutoGenerateColumns = false, AllowUserToAddRows = false, RowHeadersVisible = false
            };
            gridAtk.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "ชื่อสกิล", Name = "askill", Width = 118 });
            gridAtk.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Lv", Name = "alvl", Width = 40 });
            gridAtk.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "SP > %", Name = "asp", Width = 62 });
            gridAtk.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "ระยะเม็ด", Name = "adist", Width = 66 });
            gridAtk.DataError += (s, e2) => { };
            gbA.Controls.Add(gridAtk);
            var acListA = new AutoCompleteStringCollection();
            var btnAtkAdd = new Button { Text = "เพิ่ม", Left = 320, Top = 55, Width = 96, Height = 28 };
            btnAtkAdd.Click += (s, e) => gridAtk.Rows.Add("Cold Bolt", "5", "10", "9");
            gbA.Controls.Add(btnAtkAdd);
            var btnAtkDel = new Button { Text = "ลบที่เลือก", Left = 320, Top = 88, Width = 96, Height = 28 };
            btnAtkDel.Click += (s, e) =>
            {
                if (gridAtk.CurrentRow != null) gridAtk.Rows.Remove(gridAtk.CurrentRow);
            };
            gbA.Controls.Add(btnAtkDel);
            gridAtk.EditingControlShowing += (s, e3) =>
            {
                if (gridAtk.CurrentCell != null && gridAtk.CurrentCell.ColumnIndex == 0)
                {
                    var tb = e3.Control as TextBox;
                    if (tb != null)
                    {
                        acListA.Clear();
                        foreach (var sk in skillNames) acListA.Add(sk);
                        tb.AutoCompleteCustomSource = acListA;
                        tb.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
                        tb.AutoCompleteSource = AutoCompleteSource.CustomSource;
                    }
                }
            };
            tp.Controls.Add(gbA);
        }

        // ---- farm map selector (lockMap) - right column ----
        const int RX = 549; // right column x
        void BuildFarmMapGroup(TabPage tp, int y)
        {
            var gb4 = new GroupBox { Text = "โซนฟาร์ม / แมพ (lockMap) - เลือกแมพแล้วค้นหามอนเฉพาะแมพนี้", Left = RX, Top = y, Width = 440, Height = 100 };
            gb4.Controls.Add(new Label { Text = "แมพ:", Left = 12, Top = 28, AutoSize = true });
            cmbMap = new ComboBox
            {
                Left = 55, Top = 24, Width = 200,
                DropDownStyle = ComboBoxStyle.DropDown,
                AutoCompleteMode = AutoCompleteMode.SuggestAppend,
                AutoCompleteSource = AutoCompleteSource.ListItems
            };
            cmbMap.SelectedIndexChanged += (s, e) => UpdateMapFilter();
            cmbMap.TextChanged += (s, e) => UpdateMapFilter();
            gb4.Controls.Add(cmbMap);
            chkMapFilter = new CheckBox { Text = "ค้นหามอนเฉพาะแมพนี้", Left = 265, Top = 27, AutoSize = true, Checked = true };
            gb4.Controls.Add(chkMapFilter);
            chkMapFilter.CheckedChanged += (s, e) => UpdateMapFilter();

            chkLockOnly = new CheckBox { Text = "บังคับเดินคืนเข้าแมพนี้เสมอ (route_randomWalk_inLockOnly 1)", Left = 12, Top = 55, AutoSize = true, Checked = true };
            gb4.Controls.Add(chkLockOnly);

            lblMapInfo = new Label { Left = 55, Top = 78, AutoSize = true, ForeColor = Color.FromArgb(40, 100, 40) };
            gb4.Controls.Add(lblMapInfo);
            tp.Controls.Add(gb4);
        }

        void RefreshMapItems()
        {
            var keep = cmbMap.Text;
            cmbMap.Items.Clear();
            foreach (var map in spawnByMap.Keys.OrderBy(k => k)) cmbMap.Items.Add(map);
            cmbMap.Text = keep;
        }

        void UpdateMapFilter()
        {
            monstersInMap.Clear();
            var map = cmbMap.Text.Trim();
            lstSearch.Items.Clear();
            List<string> lst = null;
            if (map.Length > 0 && spawnByMap.TryGetValue(map, out lst))
            {
                monstersInMap.AddRange(lst.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n));
                lblMapInfo.Text = "แมพนี้มีมอน/พืช/เห็ด " + monstersInMap.Count + " ชนิด";
                foreach (var mm in monstersInMap.Take(60)) lstSearch.Items.Add(mm); // show instantly
            }
            else
            {
                lblMapInfo.Text = (map.Length > 0 ? "ไม่พบแมพนี้ในข้อมูล spawn" : "(ยังไม่เลือกแมพ = เดินอิสระทั้งเซิฟ)");
            }
        }

        void AddSaveRow(TabPage tp, int y, int x = 10)
        {
            var right = x > 10;
            var btnSave = new Button { Text = "บันทึก (Kore โหลดใหม่เอง ~2 วิ)", Left = x, Top = y, Width = right ? 205 : 330, Height = 34 };
            btnSave.Click += OnSave;
            tp.Controls.Add(btnSave);
            var btnReload = new Button { Text = "บันทึก + Reload ทันที", Left = x + (right ? 212 : 337), Top = y, Width = right ? 216 : 190, Height = 34, BackColor = Color.FromArgb(210, 255, 210) };
            btnReload.Click += (s, e) =>
            {
                OnSave(s, e);
                try
                {
                    File.WriteAllText(Path.Combine(ControlDir, ".autoreload_signal"),
                        DateTime.Now.Ticks.ToString(), new UTF8Encoding(false));
                    SendCommand("reload config");   // instant, also visible in tab 2
                    lblStatus.Text = "ส่งคำสั่ง reload แล้ว ✅";
                }
                catch (Exception ex2) { lblStatus.Text = "reload ไม่ผ่าน: " + ex2.Message; }
            };
            tp.Controls.Add(btnReload);
            lblStatus = new Label { Left = x, Top = y + 40, Width = right ? 428 : 520 };
            tp.Controls.Add(lblStatus);
        }

        void LoadSkillNames()
        {
            foreach (var cand in new[]
            {
                Path.Combine(BaseDir, "OpenKore", "tables", "dustin", "skillnametable.txt"),
                Path.Combine(BaseDir, "OpenKore", "tables", "idRO", "skillnametable.txt"),
                Path.Combine(BaseDir, "OpenKore", "tables", "bRO", "skillnametable.txt"),
                Path.Combine(BaseDir, "OpenKore", "tables", "aRO", "skillnametable.txt")
            })
            {
                if (!File.Exists(cand)) continue;
                foreach (var line in File.ReadAllLines(cand, Encoding.UTF8))
                {
                    var l = line.Trim();
                    // format: NV_FIRSTAID#First Aid#
                    var m = System.Text.RegularExpressions.Regex.Match(l, @"^\S+#([^#]+)#");
                    if (!m.Success) continue;
                    var nm = m.Groups[1].Value.Trim();
                    if (nm.Length > 1 && !skillNames.Contains(nm)) skillNames.Add(nm);
                }
                if (skillNames.Count > 100) break;
            }
            skillNames.Sort(StringComparer.OrdinalIgnoreCase);
        }

        void LoadMapSpawns()
        {
            var f = Path.Combine(BaseDir, "OpenKore", "tables", "dustin", "map_spawns.txt");
            if (!File.Exists(f)) return;
            foreach (var line in File.ReadAllLines(f, Encoding.UTF8))
            {
                var l = line.Trim();
                if (l.Length == 0 || l.StartsWith("#") || !l.Contains('\t')) continue;
                var p = l.Split('\t');
                if (p.Length < 4 || p[1].Trim().Length == 0) continue;
                var map = p[0].Trim();
                var mon = p[1].Trim();
                List<string> lst;
                if (!spawnByMap.TryGetValue(map, out lst)) { lst = new List<string>(); spawnByMap[map] = lst; }
                if (!lst.Contains(mon)) lst.Add(mon);
            }
            RefreshMapItems();
            if (!string.IsNullOrEmpty(cmbMap.Text)) UpdateMapFilter();
        }

        // ================= TAB 2 =================
        void BuildConsoleTab(TabPage tp)
        {
            // status strip
            var strip = new Panel { Left = 8, Top = 6, Width = 980, Height = 26 };
            lblHp = new Label { Left = 2, Top = 3, Width = 110, BackColor = Color.FromArgb(255, 90, 90), ForeColor = Color.White, Text = "HP --", TextAlign = ContentAlignment.MiddleCenter };
            lblSp = new Label { Left = 116, Top = 3, Width = 110, BackColor = Color.FromArgb(90, 150, 255), ForeColor = Color.White, Text = "SP --", TextAlign = ContentAlignment.MiddleCenter };
            lblExp = new Label { Left = 230, Top = 3, Width = 170, BackColor = Color.FromArgb(255, 210, 60), Text = "Exp สะสมรอบนี้: --", TextAlign = ContentAlignment.MiddleCenter };
            lblMap = new Label { Left = 404, Top = 3, Width = 240, BackColor = Color.FromArgb(220, 220, 220), Text = "พิกัด: --", TextAlign = ContentAlignment.MiddleCenter };
            lblCore = new Label { Left = 648, Top = 3, Width = 210, BackColor = Color.FromArgb(200, 255, 200), Text = "Kore: --", TextAlign = ContentAlignment.MiddleCenter };
            strip.Controls.AddRange(new Control[] { lblHp, lblSp, lblExp, lblMap, lblCore });
            tp.Controls.Add(strip);

            btnStartKore = new Button
            {
                Text = "เริ่ม Kore", Left = 862, Top = 30, Width = 126, Height = 30,
                BackColor = Color.FromArgb(210, 255, 210)
            };
            btnStartKore.Click += (s, e) => EnsureKoreRunning(false);
            tp.Controls.Add(btnStartKore);

            lstNear = new ListBox
            {
                Left = 862, Top = 64, Width = 126, Height = 480,
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Right
            };
            tp.Controls.Add(lstNear);
            tp.Controls.Add(new Label { Text = "มอนใกล้ตัว:", Left = 862, Top = 44, AutoSize = true });

            rtLog = new RichTextBox
            {
                Left = 8, Top = 40, Width = 848, Height = 480,
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                ReadOnly = true, BackColor = Color.Black, ForeColor = Color.White,
                Font = new Font("Consolas", 9f), HideSelection = false, DetectUrls = false,
                WordWrap = true
            };
            tp.Controls.Add(rtLog);

            txtCmd = new TextBox
            {
                Left = 8, Top = 528, Width = 780,
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
            };
            txtCmd.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    SendCommand(txtCmd.Text);
                    txtCmd.Clear();
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
            };
            tp.Controls.Add(txtCmd);
            var btnSend = new Button
            {
                Text = "ส่งคำสั่ง", Left = 794, Top = 528, Width = 62,
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right
            };
            btnSend.Click += (s, e) => { SendCommand(txtCmd.Text); txtCmd.Clear(); };
            tp.Controls.Add(btnSend);
        }

        // ================= TAB 4 (Bridge) =================
        static string BridgeLogFile { get { return Path.Combine(BaseDir, Slot == 0 ? "bridge.log" : "bridge" + Slot + ".log"); } }

        void BuildBridgeTab(TabPage tp)
        {
            var strip = new Panel { Left = 8, Top = 6, Width = 980, Height = 30 };
            lblBridge = new Label
            {
                Left = 2, Top = 4, Width = 220, BackColor = Color.FromArgb(60, 190, 60),
                ForeColor = Color.Black, Text = "สะพาน: --", TextAlign = ContentAlignment.MiddleCenter
            };
            strip.Controls.Add(lblBridge);
            var lblB1 = new Label { Left = 230, Top = 8, AutoSize = true, Text = "ไฟล์ log: " + Path.GetFileName(BridgeLogFile) + "  (->G เกม→บอท, ->K บอท→เซิฟ, <-K เซิฟ→บอท)" };
            strip.Controls.Add(lblB1);
            tp.Controls.Add(strip);

            btnRestartBridge = new Button
            {
                Text = "รีเริ่มสะพาน", Left = 872, Top = 40, Width = 116, Height = 30,
                BackColor = Color.FromArgb(210, 255, 210)
            };
            btnRestartBridge.Click += (s, e) =>
            {
                try { DustinBridgeCore.Stop(); } catch { }
                System.Threading.Thread.Sleep(500);
                SpawnBridge();
                UpdateBridgeLabel();
            };
            tp.Controls.Add(btnRestartBridge);

            rtBridge = new RichTextBox
            {
                Left = 8, Top = 40, Width = 850, Height = 520,
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                ReadOnly = true, BackColor = Color.Black, ForeColor = Color.FromArgb(120, 255, 120),
                Font = new Font("Consolas", 9f), HideSelection = false, DetectUrls = false
            };
            tp.Controls.Add(rtBridge);

            UpdateBridgeLabel();
        }

        void UpdateBridgeLabel()
        {
            if (DustinBridgeCore.IsRunning)
            {
                lblBridge.Text = "สะพาน: รันอยู่ ✅ (ในตัว UI นี้)";
                lblBridge.BackColor = Color.FromArgb(60, 190, 60);
                lblBridge.ForeColor = Color.Black;
            }
            else
            {
                lblBridge.Text = "สะพาน: หยุด ❌ (จะเปิดกลับให้อัตโนมัติ)";
                lblBridge.BackColor = Color.FromArgb(255, 90, 90);
                lblBridge.ForeColor = Color.White;
            }
        }

        void TailBridge()
        {
            try
            {
                if (!File.Exists(BridgeLogFile)) return;
                using (var fs = new FileStream(BridgeLogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long off;
                    if (!readOffsets.TryGetValue(BridgeLogFile, out off)) off = Math.Max(0, fs.Length - 3000);
                    if (fs.Length < off) off = 0;
                    if (fs.Length <= off) return;
                    fs.Seek(off, SeekOrigin.Begin);
                    var buf = new byte[fs.Length - off];
                    fs.Read(buf, 0, buf.Length);
                    readOffsets[BridgeLogFile] = off + buf.Length;
                    foreach (var line in Encoding.UTF8.GetString(buf).Split('\n'))
                    {
                        var l = line.TrimEnd('\r');
                        if (l.Trim().Length == 0) continue;
                        ColBrt(l);
                    }
                }
            }
            catch { }
        }

        void ColBrt(string line)
        {
            Color c = Color.FromArgb(150, 255, 150);
            if (line.Contains("closed") || line.Contains("drop") || line.Contains("refused")) c = Color.FromArgb(255, 120, 120);
            else if (line.Contains("hop") || line.Contains("bridging") || line.Contains("Session") || line.Contains("Role A") || line.Contains("Role B")) c = Color.White;
            else if (line.Contains("->K")) c = Color.FromArgb(120, 220, 255);
            else if (line.Contains("<-K")) c = Color.FromArgb(150, 255, 150);
            else if (line.Contains("->G")) c = Color.FromArgb(255, 200, 120);
            rtBridge.SelectionStart = rtBridge.TextLength;
            rtBridge.SelectionLength = 0;
            rtBridge.SelectionColor = c;
            rtBridge.AppendText(line + "\n");
            if (rtBridge.TextLength > 500000) rtBridge.Clear();
        }

        void BuildPacketTab(TabPage tp)
        {
            rtPkt = new RichTextBox
            {
                Left = 8, Top = 8, Width = 980, Height = 520,
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                ReadOnly = true, BackColor = Color.Black, ForeColor = Color.FromArgb(120, 255, 120),
                Font = new Font("Consolas", 9f), HideSelection = false, DetectUrls = false
            };
            tp.Controls.Add(rtPkt);
        }

        static readonly System.Text.RegularExpressions.Regex rxHexRow =
            new System.Text.RegularExpressions.Regex(@"^\s*\d+>\s*[0-9A-Fa-f]{2}");

        void ColPkt(string line)
        {
            rtPkt.SelectionStart = rtPkt.TextLength;
            rtPkt.SelectionLength = 0;
            rtPkt.SelectionColor = Color.FromArgb(150, 255, 150);
            rtPkt.AppendText(line + "\n");
            if (rtPkt.TextLength > 500000) rtPkt.Clear();
        }

        // ---- kore process management ----
        System.Diagnostics.Process koreProc; // handle of the perl we spawned - killed on close
        DateTime lastHeal = DateTime.MinValue;
        static bool PortAlive(int port)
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

        // True when a perl.exe belonging to THIS slot's kore is already running
        // (used as a double-spawn guard: kore opens its listener only after it
        // finishes loading, so a port probe alone can miss a starting kore).
        bool SlotHasKore()
        {
            try
            {
                foreach (var mo in new System.Management.ManagementObjectSearcher(
                    "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name='perl.exe'").Get())
                {
                    string cl = Convert.ToString(mo["CommandLine"]);
                    if (cl == null || cl.IndexOf("openkore.pl", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (cl.IndexOf(PerlExe, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (Slot == 0) { if (cl.IndexOf("--control", StringComparison.OrdinalIgnoreCase) < 0) return true; }
                    else if (cl.IndexOf("--control=control_" + Slot, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                }
            }
            catch { }
            return false;
        }

        void EnsureKoreRunning(bool silent)
        {
            if (PortAlive(KoreProxyPort))
            {
                lblCore.Text = "Kore: รันอยู่แล้ว ✅";
                btnStartKore.Enabled = false;
                return;
            }
            try
            {
                // double-spawn guard: if this slot's perl is still loading (its
                // listener isn't up yet), don't spawn a second kore on the same
                // account - two kores make the server close the login instantly.
                if (SlotHasKore())
                {
                    if (!silent) lblCore.Text = "Kore: กำลังโหลดอยู่ (มี perl ของช่องนี้แล้ว)";
                    for (int i = 0; i < 30 && !PortAlive(KoreProxyPort); i++) System.Threading.Thread.Sleep(500);
                    if (PortAlive(KoreProxyPort))
                    {
                        lblCore.Text = "Kore: รันอยู่ ✅ (เริ่มก่อนหน้า)";
                        btnStartKore.Enabled = false;
                    }
                    else
                    {
                        lblCore.Text = "Kore: เริ่มไม่สำเร็จ ❌";
                        btnStartKore.Enabled = true;
                    }
                    return;
                }
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = PerlExe,
                    // slot N>0 runs its own control/logs folders (copied from the
                    // slot-0 ones at startup, then patched: ports + master entry)
                    Arguments = Slot == 0
                        ? "openkore.pl"
                        : "openkore.pl --control=control_" + Slot + " --logs=logs_" + Slot,
                    WorkingDirectory = OpenKoreDir,
                    UseShellExecute = false,
                    CreateNoWindow = true   // invisible console - kore works fully; UI shows its log
                };
                koreProc = System.Diagnostics.Process.Start(psi);
                if (!silent) lblCore.Text = "Kore: กำลังเริ่ม...";
                for (int i = 0; i < 30 && !PortAlive(KoreProxyPort); i++) System.Threading.Thread.Sleep(500);
                if (PortAlive(KoreProxyPort))
                {
                    lblCore.Text = "Kore: รันอยู่ ✅ (เริ่มโดย UI)";
                    btnStartKore.Enabled = false;
                }
                else
                {
                    lblCore.Text = "Kore: เริ่มไม่สำเร็จ ❌";
                    btnStartKore.Enabled = true;
                }
            }
            catch (Exception ex)
            {
                lblCore.Text = "Kore: เริ่มไม่สำเร็จ ❌";
                btnStartKore.Enabled = true;
                if (!silent) MessageBox.Show(ex.ToString(), "Cannot start OpenKore");
            }
        }

        // ---- parent watchdog ----
        // Second line of defence behind the job object in DustinWeb: if the
        // parent dies in a way that does not take us with it (killed, crashed,
        // debugger detach), shut the stack down gracefully instead of leaving
        // kore + an open game session behind.
        void WatchParent()
        {
            if (ParentPid <= 0) return;
            try
            {
                var parent = System.Diagnostics.Process.GetProcessById(ParentPid);
                var t = new System.Threading.Thread(delegate ()
                {
                    try { parent.WaitForExit(); } catch { }
                    try { BeginInvoke((MethodInvoker)delegate { Close(); }); } catch { }
                });
                t.IsBackground = true;
                t.Name = "DustinParentWatch";
                t.Start();
            }
            catch { }
        }

        // ---- stale-kore watchdog ----
        // After the game disconnects, kore can stay in its "in-game with a
        // dead client" state and ignore the next login hop (the game then
        // hangs after user/password until the bridge is restarted). Watch
        // bridge.log: if the last significant event is a game close / a
        // failed kore hop and NO new hop followed for 45s while the game is
        // running, restart kore + bridge automatically (what used to be
        // done by hand).
        void WatchStaleKore()
        {
            try
            {
                if ((DateTime.Now - lastHeal).TotalMinutes < 3) return;
                if (System.Diagnostics.Process.GetProcessesByName("DustinWeb").Length == 0) return;
                var logf = BridgeLogFile;
                if (!File.Exists(logf)) return;
                string lastMarker = null;
                DateTime markerTime = DateTime.MinValue;
                using (var fs = new FileStream(logf, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long start = Math.Max(0, fs.Length - 8192);
                    fs.Seek(start, SeekOrigin.Begin);
                    var buf = new byte[fs.Length - start];
                    fs.Read(buf, 0, buf.Length);
                    foreach (var raw in Encoding.UTF8.GetString(buf).Split('\r', '\n'))
                    {
                        if (raw.Length < 15) continue;
                        string kind = null;
                        if (raw.IndexOf("cannot reach OpenKore proxy", StringComparison.Ordinal) >= 0) kind = "cannot";
                        else if (raw.IndexOf("game sent close", StringComparison.Ordinal) >= 0) kind = "close";
                        else if (raw.IndexOf("RoleA: closed", StringComparison.Ordinal) >= 0) kind = "close";
                        else if (raw.IndexOf("RoleA: kore closed the lane", StringComparison.Ordinal) >= 0) kind = "close";
                        if (kind != null)
                        {
                            DateTime t;
                            if (DateTime.TryParseExact(raw.Substring(1, 12), "HH:mm:ss.fff",
                                System.Globalization.CultureInfo.InvariantCulture,
                                System.Globalization.DateTimeStyles.None, out t))
                            {
                                markerTime = DateTime.Today.Add(t.TimeOfDay);
                                if (markerTime > DateTime.Now) markerTime = markerTime.AddDays(-1);
                                lastMarker = kind;
                            }
                        }
                        if (raw.IndexOf("game hop", StringComparison.Ordinal) >= 0) lastMarker = null;
                        if (raw.IndexOf("bridging game WS", StringComparison.Ordinal) >= 0) lastMarker = null;
                        if (raw.IndexOf("bridge stopping", StringComparison.Ordinal) >= 0) lastMarker = null;
                        if (raw.IndexOf("bridge started", StringComparison.Ordinal) >= 0) lastMarker = null;
                    }
                }
                if (lastMarker == null) return;
                if ((DateTime.Now - markerTime).TotalSeconds < 45) return;
                lastHeal = DateTime.Now;
                BeginInvoke((MethodInvoker)delegate
                {
                    lblCore.Text = "Kore ค้างหลังเกมหลุด → ฟื้นตัวอัตโนมัติ...";
                    lblStatus.Text = "ฟื้นตัวบอทอัตโนมัติ (kore ค้าง)";
                });
                System.Threading.ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        CleanupOrphans();
                        try { DustinBridgeCore.Stop(); } catch { }
                        System.Threading.Thread.Sleep(400);
                        SpawnBridge();
                        EnsureKoreRunning(true);
                        File.AppendAllText(ConsoleInFile, "reload config\n", new UTF8Encoding(false));
                        BeginInvoke((MethodInvoker)delegate
                        {
                            lblCore.Text = "Kore: ฟื้นตัวเรียบร้อย ✅ (เกมจะเข้าใหม่เอง)";
                            lblStatus.Text = "ฟื้นตัวเรียบร้อย ✅";
                        });
                    }
                    catch { }
                });
            }
            catch { }
        }

        void SendCommand(string line)
        {            try
            {
                line = line.Trim();
                if (line.Length == 0) return;
                File.AppendAllText(ConsoleInFile, line + "\n", new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.ToString(), "Send failed");
            }
        }

        // ---- console tail + parsers ----
        void AutoStartTail()
        {
            timer = new System.Windows.Forms.Timer { Interval = 250 };
            int slow = 0;
            timer.Tick += (s, e) =>
            {
                TailConsole();
                if (++slow >= 8) // ~2s: keep the bridge alive (hidden when respawned)
                {
                    slow = 0;
                    try
                    {
                        if (!DustinBridgeCore.IsRunning)
                            SpawnBridge();
                        UpdateBridgeLabel();
                        TailBridge();
                        WatchStaleKore();
                        // clear a stale "เริ่มไม่สำเร็จ" label once kore's port
                        // is actually up (kore may load slower than the 15s
                        // the start-wait loop allows)
                        if (PortAlive(KoreProxyPort) && btnStartKore.Enabled)
                        {
                            btnStartKore.Enabled = false;
                            lblCore.Text = "Kore: รันอยู่ ✅";
                        }
                    }
                    catch { }
                }
            };
            timer.Start();
            TailConsole();
            TailBridge();
        }

        void TailConsole()
        {
            try
            {
                if (!Directory.Exists(LogsDir)) return;
                // "console*.txt" covers both plain console.txt (used before the
                // account name is attached) and console_<user>_<char>.txt
                foreach (var f in new DirectoryInfo(LogsDir).GetFiles("console*.txt"))
                {
                    using (var fs = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        long off;
                        if (!readOffsets.TryGetValue(f.FullName, out off)) off = Math.Max(0, fs.Length - 2000); // recent history on first sight
                        if (fs.Length < off) off = 0;
                        if (fs.Length <= off) continue;
                        fs.Seek(off, SeekOrigin.Begin);
                        var buf = new byte[fs.Length - off];
                        fs.Read(buf, 0, buf.Length);
                        readOffsets[f.FullName] = off + buf.Length;
                        AppendColored(LogEnc.GetString(buf));
                    }
                }
            }
            catch { }
        }

        void AppendColored(string chunk)
        {
            // may contain multiple lines; split but keep final partial line buffered in rtLog
            foreach (var raw in chunk.Split('\n'))
            {
                var line = rxAnsi.Replace(raw.TrimEnd('\r'), "");
                if (line.Trim().Length == 0) { rtLog.AppendText(""); continue; }

                PickStatus(line);

                // packet-level noise goes to the Packet Dump tab, main log stays clean
                if (line.Contains("Received unknown switch") || rxHexRow.IsMatch(line) || line.StartsWith("====") || line.StartsWith("----"))
                {
                    ColPkt(line);
                    continue;
                }

                if (line.Contains("[AutoReloadControl]") || line.Contains("[ConsoleBridge]"))
                    ColAt(rtLog, "✔ " + line + "\n", Color.FromArgb(120, 255, 120));
                else if (line.Contains(" attacked ") || line.Contains("attack") || line.Contains("died"))
                    ColAt(rtLog, line + "\n", Color.FromArgb(255, 200, 120));
                else if (line.Contains("Unknown switch"))
                    ColAt(rtLog, line + "\n", Color.FromArgb(140, 140, 140));
                else
                    ColAt(rtLog, line + "\n", Color.White);
            }
            if (rtLog.TextLength > 500000)
            {
                rtLog.Clear();
                readOffsets.Clear();
            }
            // trim stale monster list
            lstNear.Items.Clear();
            List<string> dead = new List<string>();
            foreach (var kv in nearMon)
            {
                if ((DateTime.UtcNow - kv.Value.Item2).TotalSeconds > 90) { dead.Add(kv.Key); continue; }
                lstNear.Items.Add(kv.Key + "  (dist " + kv.Value.Item1.ToString("0.#") + ")");
            }
            foreach (var d in dead) nearMon.Remove(d);
        }

        void ColAt(RichTextBox box, string text, Color c)
        {
            box.SelectionStart = box.TextLength;
            box.SelectionLength = 0;
            box.SelectionColor = c;
            box.AppendText(text);
        }

        void PickStatus(string line)
        {
            var m = rxHpSp.Match(line);
            if (m.Success)
            {
                int hp; int sp;
                int.TryParse(m.Groups[1].Value, out hp);
                int.TryParse(m.Groups[2].Value, out sp);
                lblHp.Text = "HP " + hp + "%";
                lblHp.BackColor = hp < 40 ? Color.FromArgb(255, 40, 40)
                                : hp < 70 ? Color.FromArgb(255, 150, 40)
                                : Color.FromArgb(60, 190, 60);
                lblSp.Text = "SP " + sp + "%";
            }
            var mm = rxMon.Match(line);
            if (mm.Success)
            {
                double d;
                double.TryParse(mm.Groups[1].Value.Replace(',', '.'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out d);
                var nm = mm.Groups[2].Value.Trim();
                nearMon[nm] = Tuple.Create(d, DateTime.UtcNow);
            }
            var mc = rxCoord.Match(line);
            if (mc.Success) lblMap.Text = "พิกัด: " + mc.Groups[1].Value.Trim();
            var me = rxExp.Match(line);
            if (me.Success)
            {
                double d;
                double.TryParse(me.Groups[1].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out d);
                expAcc += d;
                lblExp.Text = "Exp สะสมรอบนี้: " + expAcc.ToString("0.00") + "%";
            }
            if (line.Contains("You are sitting") || line.Contains("You are now: Sitting"))
                lblMap.Text = "สถานะ: นั่งพัก";
            else if (line.Contains("Map loaded"))
                lblMap.Text = "โหลดแมพ: " + line.Trim();
        }

        // ================= settings-file logic (unchanged) =================
        void LoadMonsters()
        {
            foreach (var cand in new[]
            {
                Path.Combine(BaseDir, "OpenKore", "tables", "dustin", "monsters.txt"),
                Path.Combine(BaseDir, "OpenKore", "tables", "monsters_table.txt"),
                Path.Combine(BaseDir, "OpenKore", "tables", "tRO", "monsters.txt")
            })
            {
                if (!File.Exists(cand)) continue;
                foreach (var line in File.ReadAllLines(cand, Encoding.UTF8))
                {
                    var l = line.Trim();
                    if (l.Length == 0 || l.StartsWith("#") || l.StartsWith("/") || l.StartsWith("ID\t")) continue;
                    var sp = l.IndexOf('\t');
                    if (sp < 0) sp = l.IndexOf(' ');
                    if (sp <= 0) continue;
                    var nm = l.Substring(sp + 1).Trim();
                    var sp2 = nm.IndexOf('\t');
                    if (sp2 >= 0) nm = nm.Substring(0, sp2);
                    if (nm.Length > 1 && !allMonsters.Contains(nm)) allMonsters.Add(nm);
                }
                if (allMonsters.Count > 100) break;
            }
            allMonsters.Sort();
        }

        static string ReadText(string f)
        {
            return File.Exists(f) ? File.ReadAllText(f, Encoding.UTF8) : "";
        }

        void LoadSettings()
        {
            var cfg = ReadText(ConfigFile);
            var m = System.Text.RegularExpressions.Regex.Match(cfg, @"(?m)^attackAuto\s+(\d+)");
            if (m.Success && cmbAttackAuto.Items.Count > 0)
            {
                int v;
                int.TryParse(m.Groups[1].Value, out v);
                if (v <= 0) cmbAttackAuto.SelectedIndex = 2;
                else if (v == 1) cmbAttackAuto.SelectedIndex = 1;
                else cmbAttackAuto.SelectedIndex = 0;
            }
            else cmbAttackAuto.SelectedIndex = 2;

            // sitAuto (defaults 40 / 100 / 0 / idle on)
            var mSitL = System.Text.RegularExpressions.Regex.Match(cfg, @"(?m)^sitAuto_hp_lower\s+(\d+)");
            if (mSitL.Success) numSitHpLower.Value = ParseClamp(mSitL.Groups[1].Value, numSitHpLower);
            var mSitU = System.Text.RegularExpressions.Regex.Match(cfg, @"(?m)^sitAuto_hp_upper\s+(\d+)");
            if (mSitU.Success) numSitHpUpper.Value = ParseClamp(mSitU.Groups[1].Value, numSitHpUpper);
            var mSitSp = System.Text.RegularExpressions.Regex.Match(cfg, @"(?m)^sitAuto_sp_lower\s+(\d+)");
            if (mSitSp.Success) numSitSpLower.Value = ParseClamp(mSitSp.Groups[1].Value, numSitSpLower);
            var mSitIdle = System.Text.RegularExpressions.Regex.Match(cfg, @"(?m)^sitAuto_idle\s+(\d+)");
            chkSitIdle.Checked = !(mSitIdle.Success && mSitIdle.Groups[1].Value == "0");

            // lockMap (farm zone)
            var mLock = System.Text.RegularExpressions.Regex.Match(cfg, @"(?m)^lockMap[ \t]+([^\r\n]*)[ \t]*$");
            var lockVal = mLock.Success ? mLock.Groups[1].Value.Trim() : "";
            if (cmbMap != null) cmbMap.Text = lockVal;
            var inOnly = System.Text.RegularExpressions.Regex.Match(cfg, @"(?m)^route_randomWalk_inLockOnly\s+(\d+)").Groups[1].Value;
            if (chkLockOnly != null) chkLockOnly.Checked = inOnly == "1";

            int i1 = cfg.IndexOf(BlockBegin, StringComparison.Ordinal);
            if (i1 >= 0)
            {
                var seg = cfg.Substring(i1);
                chkPot.Checked = !seg.Contains("disabled 1");
                // multiple useSelf_item sub-blocks -> grid rows
                foreach (System.Text.RegularExpressions.Match mseg in
                    System.Text.RegularExpressions.Regex.Matches(seg, @"useSelf_item\s+([^\n\{]+)\s*\{([^}]*)\}"))
                {
                    var item = mseg.Groups[1].Value.Trim();
                    var mh = System.Text.RegularExpressions.Regex.Match(mseg.Groups[2].Value, @"hp\s*<=\s*(\d+)%");
                    var ms = System.Text.RegularExpressions.Regex.Match(mseg.Groups[2].Value, @"sp\s*<=\s*(\d+)%");
                    int hp = 60, sp = 0;
                    int.TryParse(mh.Success ? mh.Groups[1].Value : "60", out hp);
                    int.TryParse(ms.Success ? ms.Groups[1].Value : "0", out sp);
                    gridPot.Rows.Add(item, hp.ToString(), sp.ToString());
                }
            }

            // skill block -> multiple rows
            int sk1 = cfg.IndexOf(SkillBegin, StringComparison.Ordinal);
            if (sk1 >= 0)
            {
                var seg2 = cfg.Substring(sk1);
                seg2 = seg2.Substring(0, Math.Max(1, seg2.IndexOf(SkillEnd, StringComparison.Ordinal) + 1));
                chkSkill.Checked = !seg2.Contains("disabled 1");
                foreach (System.Text.RegularExpressions.Match ms2 in
                    System.Text.RegularExpressions.Regex.Matches(seg2, @"useSelf_skill\s+([^\n\{]+)\s*\{([^}]*)\}"))
                {
                    var skName = ms2.Groups[1].Value.Trim();
                    var mh2 = System.Text.RegularExpressions.Regex.Match(ms2.Groups[2].Value, @"hp\s*<=\s*(\d+)%");
                    var ms3 = System.Text.RegularExpressions.Regex.Match(ms2.Groups[2].Value, @"sp\s*>=\s*(\d+)%");
                    int hp2 = 70, sp2 = 10;
                    int.TryParse(mh2.Success ? mh2.Groups[1].Value : "70", out hp2);
                    int.TryParse(ms3.Success ? ms3.Groups[1].Value : "10", out sp2);
                    gridSk.Rows.Add(skName, hp2.ToString(), sp2.ToString());
                }
            }

            // attackSkill block -> multiple rows (mage/archer attack spells)
            int atk1 = cfg.IndexOf(AtkBegin, StringComparison.Ordinal);
            if (atk1 >= 0)
            {
                var segA = cfg.Substring(atk1);
                segA = segA.Substring(0, Math.Max(1, segA.IndexOf(AtkEnd, StringComparison.Ordinal) + 1));
                chkAtk.Checked = !segA.Contains("disabled 1");
                foreach (System.Text.RegularExpressions.Match ma in
                    System.Text.RegularExpressions.Regex.Matches(segA, @"attackSkillSlot\s+([^\n\{]+)\s*\{([^}]*)\}"))
                {
                    var aName = ma.Groups[1].Value.Trim();
                    var mlv = System.Text.RegularExpressions.Regex.Match(ma.Groups[2].Value, @"lvl\s+(\d+)");
                    var mspA = System.Text.RegularExpressions.Regex.Match(ma.Groups[2].Value, @"sp\s*>\s*(\d+)%");
                    var mdist = System.Text.RegularExpressions.Regex.Match(ma.Groups[2].Value, @"dist\s+(\d+)");
                    gridAtk.Rows.Add(aName,
                        mlv.Success ? mlv.Groups[1].Value : "5",
                        mspA.Success ? mspA.Groups[1].Value : "10",
                        mdist.Success ? mdist.Groups[1].Value : "9");
                }
            }

            foreach (var line in ReadText(MonControlFile).Split('\n'))
            {
                var l = line.Trim();
                if (l.Length == 0 || l.StartsWith("#")) continue;
                var m2 = System.Text.RegularExpressions.Regex.Match(l, @"^([^#]+?)\s+(-?\d+)");
                if (!m2.Success) continue;
                var name = m2.Groups[1].Value.Trim();
                if (System.Text.RegularExpressions.Regex.IsMatch(name, @"^\d+$")) continue;
                int act;
                int.TryParse(m2.Groups[2].Value, out act);
                grid.Rows.Add(name, ActText[act == -1 ? 2 : (act == 0 ? 1 : 0)]);
            }
        }

        int ParseClamp(string s, NumericUpDown n)
        {
            int v;
            if (int.TryParse(s, out v)) return Math.Min((int)n.Maximum, Math.Max((int)n.Minimum, v));
            return (int)n.Minimum;
        }

        // This server's skill display names resolve through the kRO tables
        // (non-english), so config blocks must use the language-independent
        // HANDLE (e.g. MG_COLDBOLT). Map the common names the UI uses;
        // anything else (handles typed directly) passes through unchanged.
        string SkillHandle(string name)
        {
            var n = (name ?? "").Trim();
            var map = new[]
            {
                new[] {"Cold Bolt", "MG_COLDBOLT"},
                new[] {"Fire Bolt", "MG_FIREBOLT"},
                new[] {"Fire Ball", "MG_FIREBALL"},
                new[] {"Fire Wall", "MG_FIREWALL"},
                new[] {"Frost Diver", "MG_FROSTDIVER"},
                new[] {"Stone Curse", "MG_STONECURSE"},
                new[] {"Napalm Beat", "MG_NAPALMBEAT"},
                new[] {"Sight", "MG_SIGHT"},
                new[] {"Increase SP Recovery", "MG_SRECOVERY"},
                new[] {"Energy Coat", "MG_ENERGYCOAT"},
                new[] {"Heal", "AL_HEAL"},
                new[] {"Blessing", "AL_BLESSING"},
                new[] {"Increase AGI", "AL_INCAGI"},
                new[] {"Angelus", "AL_ANGELUS"},
                new[] {"First Aid", "NV_FIRSTAID"},
            };
            foreach (var m in map)
            {
                if (string.Equals(n, m[0], StringComparison.OrdinalIgnoreCase)) return m[1];
            }
            return n;
        }

        int ActValue(string display)
        {
            var m = System.Text.RegularExpressions.Regex.Match(display ?? "", @"\((-?\d+)\)");
            return m.Success ? int.Parse(m.Groups[1].Value) : 1;
        }

        void WriteText(string f, string content)
        {
            var tmp = f + ".tmp";
            File.WriteAllText(tmp, content, new UTF8Encoding(false));
            File.Delete(f);
            File.Move(tmp, f);
        }

        void OnSave(object s, EventArgs e)
        {
            try
            {
                var cfg = ReadText(ConfigFile);
                // drop the old healer region first: it is regenerated from the
                // UI at the very end (kept last so its keys win) and its
                // attackAuto/follow lines must not be touched by the
                // replacements below
                int hd1 = cfg.IndexOf(HealerBegin, StringComparison.Ordinal);
                if (hd1 >= 0)
                {
                    int hd2 = cfg.IndexOf(HealerEnd, StringComparison.Ordinal);
                    if (hd2 > hd1) cfg = cfg.Substring(0, hd1) + cfg.Substring(hd2 + HealerEnd.Length);
                    else cfg = cfg.Substring(0, hd1);
                }
                int aa = new[] { 2, 1, 0 }[cmbAttackAuto.SelectedIndex];
                if (System.Text.RegularExpressions.Regex.IsMatch(cfg, @"(?m)^attackAuto\s+\d+"))
                    cfg = System.Text.RegularExpressions.Regex.Replace(cfg, @"(?m)^attackAuto\s+\d+", "attackAuto " + aa);
                else
                    cfg += (cfg.EndsWith("\n") ? "" : "\n") + "attackAuto " + aa + "\n";

                // lockMap farm zone: drop old lines, then append fresh block
                var farmMap = (cmbMap.Text ?? "").Trim();
                var kept = cfg.Split('\n').Where(l =>
                {
                    var t = l.TrimStart();
                    return !t.StartsWith("lockMap") && !t.StartsWith("route_randomWalk_inLockOnly");
                });
                cfg = string.Join("\n", kept).TrimEnd('\r', '\n', ' ');
                var lockLines = (farmMap.Length > 0 ? "lockMap " + farmMap : "lockMap") + "\n"
                              + "lockMap_x\nlockMap_y\nlockMap_randX\nlockMap_randY\n"
                              + "route_randomWalk_inLockOnly " + (chkLockOnly.Checked ? "1" : "0") + "\n";
                cfg += (cfg.EndsWith("\n") ? "" : "\n") + lockLines;

                // sitAuto keys: replace-or-append
                // (CoreLogic: sit when hp<lower || sp<lower, stand when hp>=upper && sp>=upper,
                //  so when SP sitting is on we mirror hp_upper into sp_upper to avoid sit/stand thrash)
                var spU = numSitSpLower.Value > 0 ? ((int)numSitHpUpper.Value).ToString() : "0";
                var sitPairs = new[]
                {
                    new[] { "sitAuto_hp_lower", ((int)numSitHpLower.Value).ToString() },
                    new[] { "sitAuto_hp_upper", ((int)numSitHpUpper.Value).ToString() },
                    new[] { "sitAuto_sp_lower", ((int)numSitSpLower.Value).ToString() },
                    new[] { "sitAuto_sp_upper", spU },
                    new[] { "sitAuto_idle", chkSitIdle.Checked ? "1" : "0" }
                };
                foreach (var p in sitPairs)
                {
                    if (System.Text.RegularExpressions.Regex.IsMatch(cfg, @"(?m)^" + p[0] + @"\s+[^\r\n]*"))
                        cfg = System.Text.RegularExpressions.Regex.Replace(cfg, @"(?m)^" + p[0] + @"\s+[^\r\n]*", p[0] + " " + p[1]);
                    else
                        cfg += (cfg.EndsWith("\n") ? "" : "\n") + p[0] + " " + p[1] + "\n";
                }

                var sbCfg = new StringBuilder();
                sbCfg.AppendLine(BlockBegin);
                var potCount = 0;
                foreach (DataGridViewRow row in gridPot.Rows)
                {
                    var item = Convert.ToString(row.Cells["item"].Value ?? "").Trim();
                    if (item.Length == 0) continue;
                    int hp2, sp2;
                    int.TryParse(Convert.ToString(row.Cells["hp"].Value ?? "60").Trim(), out hp2);
                    int.TryParse(Convert.ToString(row.Cells["sp"].Value ?? "0").Trim(), out sp2);
                    hp2 = Math.Min(100, Math.Max(0, hp2));
                    sp2 = Math.Min(100, Math.Max(0, sp2));
                    sbCfg.AppendLine("useSelf_item " + item + " {");
                    if (hp2 > 0) sbCfg.AppendLine("\thp <= " + hp2 + "%");
                    if (sp2 > 0) sbCfg.AppendLine("\tsp <= " + sp2 + "%");
                    sbCfg.AppendLine("\tinLockMap 0");
                    sbCfg.AppendLine("\tdisabled " + (chkPot.Checked ? "0" : "1"));
                    sbCfg.AppendLine("}");
                    potCount++;
                }
                if (potCount == 0)
                {
                    sbCfg.AppendLine("useSelf_item Novice Potion {");
                    sbCfg.AppendLine("\thp <= 60%");
                    sbCfg.AppendLine("\tinLockMap 0");
                    sbCfg.AppendLine("\tdisabled " + (chkPot.Checked ? "0" : "1"));
                    sbCfg.AppendLine("}");
                }
                sbCfg.Append(BlockEnd);
                var block = sbCfg.ToString();

                int i1 = cfg.IndexOf(BlockBegin, StringComparison.Ordinal);
                if (i1 >= 0)
                {
                    int i2 = cfg.IndexOf(BlockEnd, StringComparison.Ordinal);
                    int after = i2 + BlockEnd.Length;
                    cfg = cfg.Substring(0, i1) + block + cfg.Substring(after);
                }
                else
                {
                    cfg += (cfg.EndsWith("\n") ? "" : "\n") + "\n" + block + "\n";
                }

                // ---- useSelf_skill block (independent markers) ----
                var sbSk = new StringBuilder();
                sbSk.AppendLine(SkillBegin);
                var skCount = 0;
                foreach (DataGridViewRow row in gridSk.Rows)
                {
                    var skName = Convert.ToString(row.Cells["skill"].Value ?? "").Trim();
                    if (skName.Length == 0) continue;
                    int skHp, skSp;
                    int.TryParse(Convert.ToString(row.Cells["hp"].Value ?? "70").Trim(), out skHp);
                    int.TryParse(Convert.ToString(row.Cells["sp"].Value ?? "10").Trim(), out skSp);
                    skHp = Math.Min(100, Math.Max(0, skHp));
                    skSp = Math.Min(100, Math.Max(0, skSp));
                    sbSk.AppendLine("useSelf_skill " + SkillHandle(skName) + " {");
                    sbSk.AppendLine("\tlvl 1");
                    if (skHp > 0) sbSk.AppendLine("\thp <= " + skHp + "%");
                    if (skSp > 0) sbSk.AppendLine("\tsp >= " + skSp + "%");
                    sbSk.AppendLine("\tinLockMap 0");
                    sbSk.AppendLine("\tdisabled " + (chkSkill.Checked ? "0" : "1"));
                    sbSk.AppendLine("}");
                    skCount++;
                }
                if (skCount == 0)
                {
                    sbSk.AppendLine("useSelf_skill First Aid {");
                    sbSk.AppendLine("\tlvl 1");
                    sbSk.AppendLine("\thp <= 70%");
                    sbSk.AppendLine("\tsp >= 10%");
                    sbSk.AppendLine("\tinLockMap 0");
                    sbSk.AppendLine("\tdisabled " + (chkSkill.Checked ? "0" : "1"));
                    sbSk.AppendLine("}");
                }
                sbSk.Append(SkillEnd);
                var skBlock = sbSk.ToString();
                int sk1 = cfg.IndexOf(SkillBegin, StringComparison.Ordinal);
                if (sk1 >= 0)
                {
                    int sk2 = cfg.IndexOf(SkillEnd, StringComparison.Ordinal);
                    int after2 = sk2 + SkillEnd.Length;
                    cfg = cfg.Substring(0, sk1) + skBlock + cfg.Substring(after2);
                }
                else
                {
                    cfg += (cfg.EndsWith("\n") ? "" : "\n") + "\n" + skBlock + "\n";
                }

                // ---- attackSkill block (mage/archer spells cast on monsters) ----
                var sbA = new StringBuilder();
                sbA.AppendLine(AtkBegin);
                var atkCount = 0;
                foreach (DataGridViewRow row in gridAtk.Rows)
                {
                    var aName = Convert.ToString(row.Cells["askill"].Value ?? "").Trim();
                    if (aName.Length == 0) continue;
                    int aLv, aSp, aDist;
                    int.TryParse(Convert.ToString(row.Cells["alvl"].Value ?? "5").Trim(), out aLv);
                    int.TryParse(Convert.ToString(row.Cells["asp"].Value ?? "10").Trim(), out aSp);
                    int.TryParse(Convert.ToString(row.Cells["adist"].Value ?? "9").Trim(), out aDist);
                    aLv = Math.Min(10, Math.Max(1, aLv));
                    aSp = Math.Min(100, Math.Max(0, aSp));
                    aDist = Math.Min(14, Math.Max(1, aDist));
                    sbA.AppendLine("attackSkillSlot " + SkillHandle(aName) + " {");
                    sbA.AppendLine("\tlvl " + aLv);
                    if (aSp > 0) sbA.AppendLine("\tsp > " + aSp + "%");
                    sbA.AppendLine("\tdist " + aDist);
                    sbA.AppendLine("\tdisabled " + (chkAtk.Checked ? "0" : "1"));
                    sbA.AppendLine("}");
                    atkCount++;
                }
                sbA.Append(AtkEnd);
                var atkBlock = sbA.ToString();
                int a1 = cfg.IndexOf(AtkBegin, StringComparison.Ordinal);
                if (a1 >= 0)
                {
                    int a2 = cfg.IndexOf(AtkEnd, StringComparison.Ordinal);
                    int afterA = a2 + AtkEnd.Length;
                    cfg = cfg.Substring(0, a1) + atkBlock + cfg.Substring(afterA);
                }
                else if (atkCount > 0)
                {
                    cfg += (cfg.EndsWith("\n") ? "" : "\n") + "\n" + atkBlock + "\n";
                }

                // ---- healer/follow region (kept LAST in the file: kore uses the
                // last occurrence of a key, so follow/attackAuto here override
                // whatever the settings tab wrote) ----
                var sbH = new StringBuilder();
                sbH.AppendLine(HealerBegin);
                if (chkHealer.Checked)
                {
                    var tgt = (txtHealerTarget.Text ?? "").Trim();
                    if (tgt.Length == 0)
                    {
                        MessageBox.Show("โหมดฮีลเลอร์ต้องระบุ \"ชื่อตัวหลักที่ตาม\" ก่อน",
                            "ขาดชื่อตัวหลัก", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    else
                    {
                        int dist = (int)numFollowDist.Value;
                        int hHp = (int)numHealHp.Value;
                        int hLvl = (int)numHealLvl.Value;
                        int hSp = (int)numHealSp.Value;
                        sbH.AppendLine("follow 1");
                        sbH.AppendLine("followTarget " + tgt);
                        sbH.AppendLine("followDistance " + dist);
                        sbH.AppendLine("followLostStep 100");
                        sbH.AppendLine("attackAuto 0");
                        sbH.AppendLine("itemsTakeAuto 0");
                        sbH.AppendLine("itemsGatherAuto 0");
                        sbH.AppendLine("partySkill " + SkillHandle("Heal") + " {");
                        sbH.AppendLine("\tlvl " + hLvl);
                        sbH.AppendLine("\ttarget_hp < " + hHp + "%");
                        sbH.AppendLine("\tsp > " + hSp + "%");
                        sbH.AppendLine("\tnotWhileSitting 0");
                        sbH.AppendLine("\tdisabled 0");
                        sbH.AppendLine("}");
                        if (chkBuffBless.Checked)
                        {
                            sbH.AppendLine("partySkill " + SkillHandle("Blessing") + " {");
                            sbH.AppendLine("\tlvl 10");
                            sbH.AppendLine("\ttarget_whenStatusInactive " + SkillHandle("Blessing"));
                            sbH.AppendLine("\ttarget_timeout 120");
                            sbH.AppendLine("\tsp > " + hSp + "%");
                            sbH.AppendLine("\tnotWhileSitting 0");
                            sbH.AppendLine("\tdisabled 0");
                            sbH.AppendLine("}");
                        }
                        if (chkBuffAgi.Checked)
                        {
                            sbH.AppendLine("partySkill " + SkillHandle("Increase AGI") + " {");
                            sbH.AppendLine("\tlvl 10");
                            sbH.AppendLine("\ttarget_whenStatusInactive " + SkillHandle("Increase AGI"));
                            sbH.AppendLine("\ttarget_timeout 120");
                            sbH.AppendLine("\tsp > " + hSp + "%");
                            sbH.AppendLine("\tnotWhileSitting 0");
                            sbH.AppendLine("\tdisabled 0");
                            sbH.AppendLine("}");
                        }
                        sbH.AppendLine("useSelf_skill " + SkillHandle("Heal") + " {");
                        sbH.AppendLine("\tlvl " + hLvl);
                        sbH.AppendLine("\thp < 60%");
                        sbH.AppendLine("\tsp > " + hSp + "%");
                        sbH.AppendLine("\tdisabled 0");
                        sbH.AppendLine("}");
                    }
                }
                sbH.Append(HealerEnd);
                var hlBlock = sbH.ToString();
                // always append LAST so this region's keys win over every
                // earlier occurrence (kore: last config line wins)
                cfg = cfg.TrimEnd('\r', '\n', ' ');
                cfg += "\n\n" + hlBlock + "\n";
                WriteText(ConfigFile, cfg);

                var gridActs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (DataGridViewRow row in grid.Rows)
                {
                    var name = Convert.ToString(row.Cells["mon"].Value ?? "").Trim();
                    if (name.Length == 0) continue;
                    gridActs[name.ToLower()] = Convert.ToString(row.Cells["act"].Value);
                }
                var header = ReadText(MonControlFile).Split('\n').Select(l => l.TrimEnd('\r')).ToList();
                var handled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var outLines = new List<string>();
                foreach (var oline in header)
                {
                    var l = oline.Trim();
                    if (l.Length == 0 || l.StartsWith("#")) { outLines.Add(oline); continue; }
                    var m3 = System.Text.RegularExpressions.Regex.Match(l, @"^(.+?)\s+(-?\d+)");
                    if (!m3.Success) continue;
                    var nm = m3.Groups[1].Value.Trim().ToLower();
                    string newAct;
                    if (gridActs.TryGetValue(nm, out newAct))
                    {
                        outLines.Add(m3.Groups[1].Value.Trim() + " " + ActValue(newAct));
                        handled.Add(nm);
                    }
                    else
                    {
                        outLines.Add(oline);
                    }
                }
                foreach (var kv in gridActs)
                    if (!handled.Contains(kv.Key))
                        outLines.Add(kv.Key + " " + ActValue(kv.Value));
                WriteText(MonControlFile, string.Join("\r\n", outLines) + "\r\n");

                lblStatus.Text = "บันทึกแล้ว ✅ Kore โหลดใหม่เองใน ~1-2 วิ";
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.ToString(), "Save failed");
                lblStatus.Text = "ผิดพลาด ❌";
            }
        }

        // Multi-window: prepare this slot's private control folder. Slot 0 uses
        // the original OpenKore/control as-is; slot N>0 copies it once, then
        // patches its config.txt (XKore_listenPort -> 7001+2N, master -> the
        // slot's own [Dustin RO slotN] entry in tables/servers.txt).
        static void PrepareSlot(int slot)
        {
            if (slot == 0) return;
            try
            {
                string src = Path.Combine(BaseDir, "OpenKore", "control");
                string dst = Path.Combine(BaseDir, "OpenKore", "control_" + slot);
                if (!Directory.Exists(dst) && Directory.Exists(src))
                {
                    Directory.CreateDirectory(dst);
                    foreach (var f in new DirectoryInfo(src).GetFiles())
                    {
                        if (f.Name == "_console_in.txt") continue; // never replay old commands
                        File.Copy(f.FullName, Path.Combine(dst, f.Name), true);
                    }
                    // A new bot starts with a CLEAN personal config: keep only
                    // the Dustin plumbing (master/ports/XKore) copied above,
                    // and drop the first bot's personal settings (farm map,
                    // attack/potion table, monster list) so every bot is
                    // configured independently from its own Control window.
                    string cfg0 = Path.Combine(dst, "config.txt");
                    if (File.Exists(cfg0))
                    {
                        var fresh = new List<string>();
                        bool inBlock = false;
                        foreach (string l in File.ReadAllLines(cfg0))
                        {
                            string t = l.Trim();
                            if (t.StartsWith("##### DustinKoreSettings BEGIN", StringComparison.Ordinal) ||
                                t.StartsWith("##### DustinKoreSettings SKILL BEGIN", StringComparison.Ordinal)) { inBlock = true; continue; }
                            if (t.StartsWith("##### DustinKoreSettings END", StringComparison.Ordinal) ||
                                t.StartsWith("##### DustinKoreSettings SKILL END", StringComparison.Ordinal)) { inBlock = false; continue; }
                            if (inBlock) continue;
                            if (t.StartsWith("lockMap", StringComparison.OrdinalIgnoreCase)) continue;
                            fresh.Add(l);
                        }
                        File.WriteAllLines(cfg0, fresh);
                    }
                    string mon0 = Path.Combine(dst, "mon_control.txt");
                    if (File.Exists(mon0)) File.WriteAllText(mon0, "");
                }
                string cfg = Path.Combine(dst, "config.txt");
                if (File.Exists(cfg))
                {
                    string[] lines = File.ReadAllLines(cfg);
                    bool dirty = false;
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string t = lines[i].TrimStart();
                        string newLine = null;
                        if (t.StartsWith("XKore_listenPort ", StringComparison.OrdinalIgnoreCase) ||
                            t.StartsWith("XKore_listenPort\t", StringComparison.OrdinalIgnoreCase))
                            newLine = "XKore_listenPort " + (7001 + 2 * slot);
                        else if (t.StartsWith("master ", StringComparison.OrdinalIgnoreCase))
                            newLine = "master Dustin RO slot" + slot;
                        if (newLine != null && lines[i] != newLine) { lines[i] = newLine; dirty = true; }
                    }
                    if (dirty) File.WriteAllLines(cfg, lines);
                }
            }
            catch { }
            EnsureSlotServerEntry(slot);
        }

        // Runtime-generate this slot's master entry in tables/servers.txt so
        // any slot number works without ever editing the file by hand
        // (slot 1/2 entries may already exist; idempotent check first).
        static void EnsureSlotServerEntry(int slot)
        {
            try
            {
                string f = Path.Combine(BaseDir, "OpenKore", "tables", "servers.txt");
                if (!File.Exists(f)) return;
                string want = "[Dustin RO slot" + slot + "]";
                if (File.ReadAllText(f, Encoding.UTF8)
                        .IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0) return;
                string entry =
                    "\r\n\r\n" + want + "\r\n" +
                    "ip 127.0.0.1\r\n" +
                    "port " + (6902 + 2 * slot) + "\r\n" +
                    "master_version 1\r\n" +
                    "version 55\r\n" +
                    "serverType kRO_RagexeRE_2021_11_03\r\n" +
                    "serverEncoding Thai\r\n" +
                    "addTableFolders dustin;kRO/Ragexe_2021_11_03;kRO\r\n" +
                    "recvpackets dustin_recvpackets.txt\r\n" +
                    "charBlockSize 175\r\n" +
                    "gameGuard 0\r\n" +
                    "private 1\r\n";
                File.AppendAllText(f, entry, Encoding.UTF8);
            }
            catch { }
        }

        [STAThread]
        static void Main(string[] args)
        {
            // multi-window: DustinWeb.exe launches us with --slot N; slot 0 is
            // the original stack (also the default when started by hand).
            // Any slot number is accepted - control_N + the servers.txt master
            // entry are generated on demand, so windows never run out of slots.
            int slot = 0;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--slot")
                {
                    int v;
                    if (int.TryParse(args[i + 1], out v) && v >= 0) slot = v;
                }
                if (args[i] == "--parent")
                {
                    int v;
                    if (int.TryParse(args[i + 1], out v) && v > 0) ParentPid = v;
                }
            }
            PrepareSlot(slot);
            // one instance per slot: a second settings window for the same slot
            // would spawn a second kore for the same account -> server closes
            // the session instantly. Other slots are independent.
            string mutexName = slot == 0 ? "DustinKore_Settings_Mutex" : "DustinKore_Settings_Mutex_" + slot;
            Slot = slot;
            bool createdNew;
            using (var mutex = new System.Threading.Mutex(true, mutexName, out createdNew))
            {
                if (!createdNew) return;
                Application.EnableVisualStyles();
                Application.Run(new MainForm());
            }
        }
    }
}
