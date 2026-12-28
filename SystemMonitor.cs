using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SystemMonitor
{
    class Row
    {
        public string Label, Value;
        public float Percent = -1;   // -1 = no bar
        public Color Accent;
        public Row(string l, Color c) { Label = l; Value = ""; Accent = c; }
    }

    class MonitorForm : Form
    {
        // ---------- WinAPI ----------
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        class MEMORYSTATUSEX
        {
            public uint dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            public uint dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile,
                         ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX m);
        [DllImport("kernel32.dll")]
        static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        const double GB = 1024.0 * 1024 * 1024;
        const int W = 150;                       // ~4 cm on a 96 DPI screen (Windows scales automatically)
        const string RegPath = @"Software\SystemMonitorWidget";

        static readonly Font fLabel = new Font("Segoe UI Semibold", 7.5f);
        static readonly Font fValue = new Font("Segoe UI", 7.5f);
        static readonly Color cGray = Color.FromArgb(150, 154, 170);

        Row rCpu, rRam, rGpu, rVram, rDown, rUp;
        List<KeyValuePair<string, Row>> rDisks = new List<KeyValuePair<string, Row>>();
        List<Row> rows = new List<Row>();
        System.Windows.Forms.Timer timer;
        ToolTip tip = new ToolTip();

        string cpuName = "CPU", cpuInfo = "", gpuName = "GPU";
        long gpuTotalVram = 0;
        volatile float gpuUsage = -1;
        long gpuMemUsed = -1;
        int procCount = 0;

        long lastIdle, lastKernel, lastUser;
        long lastRx = -1, lastTx = -1;
        Stopwatch netWatch = Stopwatch.StartNew();
        int tick = 0;
        Point dragStart;

        public MonitorForm()
        {
            Text = "System Monitor";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = true;
            TopMost = true;
            BackColor = Color.FromArgb(18, 19, 25);
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            LoadStaticInfo();

            rCpu = Add("CPU", Color.FromArgb(80, 160, 255));
            rRam = Add("RAM", Color.FromArgb(170, 110, 255));
            rGpu = Add("GPU", Color.FromArgb(80, 210, 140));
            rVram = Add("VRAM", Color.FromArgb(80, 210, 140));
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    rDisks.Add(new KeyValuePair<string, Row>(d.Name, Add(d.Name.TrimEnd('\\'), Color.FromArgb(240, 140, 70))));
                }
                catch { }
            }
            rDown = Add("NET ↓", Color.FromArgb(60, 200, 230));
            rUp = Add("NET ↑", Color.FromArgb(255, 170, 60));

            int h = 6;
            foreach (Row r in rows) h += RowHeight(r);
            ClientSize = new Size(W, h + 4);

            LoadSettings();
            BuildMenu();

            // move the widget with left click + drag
            MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) dragStart = e.Location; };
            MouseMove += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                    Location = new Point(Location.X + e.X - dragStart.X, Location.Y + e.Y - dragStart.Y);
            };
            MouseUp += (s, e) => { if (e.Button == MouseButtons.Left) SaveSettings(); };
            tip.InitialDelay = 600;

            GetSystemTimes(out lastIdle, out lastKernel, out lastUser);
            StartThread(GpuLoop);
            StartThread(ProcLoop);

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 1000;
            timer.Tick += delegate { UpdateAll(); };
            timer.Start();
            UpdateAll();
        }

        Row Add(string label, Color c) { var r = new Row(label, c); rows.Add(r); return r; }
        static int RowHeight(Row r) { return r.Percent >= 0 || r.Label == "CPU" || r.Label == "RAM" || r.Label == "GPU" || r.Label.EndsWith(":") ? 20 : 15; }
        static void StartThread(ThreadStart f) { var t = new Thread(f); t.IsBackground = true; t.Start(); }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int round = 3; DwmSetWindowAttribute(Handle, 33, ref round, 4); } catch { } // rounded corners (Win 11)
        }

        // ---------- Right-click menu ----------
        void BuildMenu()
        {
            var menu = new ContextMenuStrip();
            var trans = new ToolStripMenuItem("Opacity");
            foreach (int p in new[] { 40, 55, 70, 85, 100 })
            {
                int pp = p;
                var it = new ToolStripMenuItem(p + "%");
                it.Click += delegate { Opacity = pp / 100.0; SaveSettings(); };
                trans.DropDownItems.Add(it);
            }
            trans.DropDownOpening += delegate
            {
                foreach (ToolStripMenuItem it in trans.DropDownItems)
                    it.Checked = it.Text == ((int)Math.Round(Opacity * 100)) + "%";
            };
            var top = new ToolStripMenuItem("Always on top");
            top.Click += delegate { TopMost = !TopMost; SaveSettings(); };
            var startup = new ToolStripMenuItem("Start with Windows");
            startup.Click += delegate { SetStartup(!IsStartup()); };
            menu.Opening += delegate { top.Checked = TopMost; startup.Checked = IsStartup(); };
            var exit = new ToolStripMenuItem("Exit");
            exit.Click += delegate { Close(); };
            menu.Items.Add(trans);
            menu.Items.Add(top);
            menu.Items.Add(startup);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exit);
            ContextMenuStrip = menu;
        }

        bool IsStartup()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                    return k != null && k.GetValue("SystemMonitorWidget") != null;
            }
            catch { return false; }
        }
        void SetStartup(bool on)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                {
                    if (on) k.SetValue("SystemMonitorWidget", "\"" + Application.ExecutablePath + "\"");
                    else k.DeleteValue("SystemMonitorWidget", false);
                }
            }
            catch { }
        }

        void LoadSettings()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int x = wa.Right - Width - 12, y = wa.Top + 12;
            double op = 0.70;
            bool top = true;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RegPath))
                    if (k != null)
                    {
                        x = Convert.ToInt32(k.GetValue("X", x));
                        y = Convert.ToInt32(k.GetValue("Y", y));
                        op = Convert.ToInt32(k.GetValue("Opacity", 70)) / 100.0;
                        top = Convert.ToInt32(k.GetValue("TopMost", 1)) == 1;
                    }
            }
            catch { }
            // make sure it is still visible on screen
            bool visible = Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(new Rectangle(x, y, Width, Height)));
            if (!visible) { x = wa.Right - Width - 12; y = wa.Top + 12; }
            Location = new Point(x, y);
            Opacity = op;
            TopMost = top;
        }
        void SaveSettings()
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RegPath))
                {
                    k.SetValue("X", Location.X);
                    k.SetValue("Y", Location.Y);
                    k.SetValue("Opacity", (int)Math.Round(Opacity * 100));
                    k.SetValue("TopMost", TopMost ? 1 : 0);
                }
            }
            catch { }
        }

        // ---------- Drawing ----------
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            var right = new StringFormat { Alignment = StringAlignment.Far, Trimming = StringTrimming.None, FormatFlags = StringFormatFlags.NoWrap };

            int y = 6;
            using (var gray = new SolidBrush(cGray))
            using (var white = new SolidBrush(Color.White))
            using (var track = new SolidBrush(Color.FromArgb(50, 52, 64)))
                foreach (Row r in rows)
                {
                    using (var lb = new SolidBrush(r.Accent)) g.DrawString(r.Label, fLabel, lb, 6, y);
                    g.DrawString(r.Value, fValue, white, new RectangleF(36, y, W - 42, 14), right);
                    int rh = RowHeight(r);
                    if (r.Percent >= 0)
                    {
                        float p = Math.Max(0, Math.Min(100, r.Percent));
                        Color c = p >= 90 ? Color.FromArgb(235, 80, 80) : p >= 75 ? Color.FromArgb(240, 180, 60) : r.Accent;
                        g.FillRectangle(track, 8, y + 15, W - 16, 3);
                        using (var fb = new SolidBrush(c)) g.FillRectangle(fb, 8, y + 15, (W - 16) * p / 100f, 3);
                    }
                    y += rh;
                }
        }

        // ---------- Static info ----------
        void LoadStaticInfo()
        {
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed FROM Win32_Processor"))
                {
                    int cores = 0, threads = 0, mhz = 0;
                    foreach (ManagementObject o in s.Get())
                    {
                        cpuName = Convert.ToString(o["Name"]).Trim();
                        cores += Convert.ToInt32(o["NumberOfCores"]);
                        threads += Convert.ToInt32(o["NumberOfLogicalProcessors"]);
                        mhz = Convert.ToInt32(o["MaxClockSpeed"]);
                    }
                    cpuInfo = cores + " Core / " + threads + " Thread, " + (mhz / 1000.0).ToString("0.00") + " GHz";
                }
            }
            catch { cpuInfo = Environment.ProcessorCount + " Thread"; }

            var names = new List<string>();
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController"))
                    foreach (ManagementObject o in s.Get())
                    {
                        string n = Convert.ToString(o["Name"]);
                        if (!string.IsNullOrEmpty(n)) names.Add(n.Trim());
                    }
            }
            catch { }
            if (names.Count > 0) gpuName = string.Join(" + ", names.ToArray());

            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                    if (k != null)
                        foreach (string sub in k.GetSubKeyNames())
                        {
                            try
                            {
                                using (var sk = k.OpenSubKey(sub))
                                {
                                    if (sk == null) continue;
                                    object v = sk.GetValue("HardwareInformation.qwMemorySize");
                                    long size = 0;
                                    if (v is long) size = (long)v;
                                    else if (v is byte[] && ((byte[])v).Length >= 8) size = BitConverter.ToInt64((byte[])v, 0);
                                    else
                                    {
                                        object v2 = sk.GetValue("HardwareInformation.MemorySize");
                                        if (v2 is int) size = (uint)(int)v2;
                                        else if (v2 is byte[] && ((byte[])v2).Length >= 4) size = BitConverter.ToUInt32((byte[])v2, 0);
                                    }
                                    if (size > gpuTotalVram) gpuTotalVram = size;
                                }
                            }
                            catch { }
                        }
            }
            catch { }
        }

        // ---------- GPU (separate thread) ----------
        void GpuLoop()
        {
            var engines = new Dictionary<string, PerformanceCounter>();
            var mems = new Dictionary<string, PerformanceCounter>();
            int n = 0;
            while (true)
            {
                try
                {
                    if (n % 5 == 0)
                    {
                        Sync(engines, "GPU Engine", "Utilization Percentage");
                        Sync(mems, "GPU Adapter Memory", "Dedicated Usage");
                    }
                    n++;
                    var perGroup = new Dictionary<string, float>();
                    foreach (var kv in engines.ToList())
                    {
                        float v;
                        try { v = kv.Value.NextValue(); }
                        catch { kv.Value.Dispose(); engines.Remove(kv.Key); continue; }
                        string key = GroupKey(kv.Key);
                        float cur;
                        perGroup.TryGetValue(key, out cur);
                        perGroup[key] = cur + v;
                    }
                    float best = 0;
                    foreach (float v in perGroup.Values) best = Math.Max(best, v);
                    gpuUsage = engines.Count == 0 ? -1 : Math.Min(100, best);

                    long memMax = -1;
                    foreach (var kv in mems.ToList())
                    {
                        try { memMax = Math.Max(memMax, (long)kv.Value.NextValue()); }
                        catch { kv.Value.Dispose(); mems.Remove(kv.Key); }
                    }
                    Interlocked.Exchange(ref gpuMemUsed, memMax);
                }
                catch { gpuUsage = -1; }
                Thread.Sleep(1000);
            }
        }

        static void Sync(Dictionary<string, PerformanceCounter> dict, string cat, string counter)
        {
            string[] inst;
            try { inst = new PerformanceCounterCategory(cat).GetInstanceNames(); }
            catch { return; }
            var set = new HashSet<string>(inst);
            foreach (var k in dict.Keys.ToList())
                if (!set.Contains(k)) { dict[k].Dispose(); dict.Remove(k); }
            foreach (string i in inst)
                if (!dict.ContainsKey(i))
                {
                    try { var pc = new PerformanceCounter(cat, counter, i, true); pc.NextValue(); dict[i] = pc; }
                    catch { }
                }
        }

        static string GroupKey(string name)
        {
            int li = name.IndexOf("luid_"), pi = name.IndexOf("_phys_"), ei = name.IndexOf("engtype_");
            string luid = (li >= 0 && pi > li) ? name.Substring(li, pi - li) : "";
            string type = ei >= 0 ? name.Substring(ei + 8) : name;
            return luid + "|" + type;
        }

        void ProcLoop()
        {
            while (true)
            {
                try { Process[] ps = Process.GetProcesses(); procCount = ps.Length; foreach (var p in ps) p.Dispose(); }
                catch { }
                Thread.Sleep(2000);
            }
        }

        // ---------- Update every second ----------
        void UpdateAll()
        {
            tick++;

            long idle, kernel, user;
            if (GetSystemTimes(out idle, out kernel, out user))
            {
                long di = idle - lastIdle, dk = kernel - lastKernel, du = user - lastUser;
                lastIdle = idle; lastKernel = kernel; lastUser = user;
                long total = dk + du;
                float cpu = total > 0 ? (float)(100.0 * (total - di) / total) : 0;
                cpu = Math.Max(0, Math.Min(100, cpu));
                rCpu.Value = cpu.ToString("0") + "%";
                rCpu.Percent = cpu;
            }

            var m = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(m))
            {
                double tot = m.ullTotalPhys / GB, used = (m.ullTotalPhys - m.ullAvailPhys) / GB;
                rRam.Value = used.ToString("0.0") + "/" + tot.ToString("0.0") + " GB";
                rRam.Percent = (float)(used / tot * 100);
            }

            float gu = gpuUsage;
            long gm = Interlocked.Read(ref gpuMemUsed);
            rGpu.Value = gu < 0 ? "N/A" : gu.ToString("0") + "%";
            rGpu.Percent = gu < 0 ? 0 : gu;
            if (gm >= 0 && gpuTotalVram > 0)
                rVram.Value = (gm / GB).ToString("0.0") + "/" + (gpuTotalVram / GB).ToString("0.0") + " GB";
            else if (gpuTotalVram > 0) rVram.Value = (gpuTotalVram / GB).ToString("0.0") + " GB";
            else rVram.Value = gm >= 0 ? (gm / GB).ToString("0.0") + " GB" : "N/A";

            if (tick % 3 == 1)
                foreach (var kv in rDisks)
                {
                    try
                    {
                        var d = new DriveInfo(kv.Key);
                        double tot = d.TotalSize / GB, used = tot - d.TotalFreeSpace / GB;
                        kv.Value.Value = used.ToString("0") + "/" + tot.ToString("0") + " GB";
                        kv.Value.Percent = (float)(used / tot * 100);
                    }
                    catch { kv.Value.Value = "N/A"; kv.Value.Percent = 0; }
                }

            long rx = 0, tx = 0;
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    var st = ni.GetIPStatistics();
                    rx += st.BytesReceived; tx += st.BytesSent;
                }
            }
            catch { }
            double secs = netWatch.Elapsed.TotalSeconds;
            netWatch.Restart();
            if (lastRx >= 0 && secs > 0)
            {
                rDown.Value = Speed(Math.Max(0, rx - lastRx) / secs);
                rUp.Value = Speed(Math.Max(0, tx - lastTx) / secs);
            }
            else { rDown.Value = "..."; rUp.Value = "..."; }
            lastRx = rx; lastTx = tx;

            if (tick % 3 == 1)
                tip.SetToolTip(this, cpuName + "\n" + cpuInfo + ", " + procCount + " processes\n" + gpuName +
                    "\n\nRight-click: opacity / exit\nDrag to move");

            Invalidate();
        }

        static string Speed(double bps)
        {
            if (bps >= 1024 * 1024) return (bps / 1024 / 1024).ToString("0.0") + " MB/s";
            if (bps >= 1024) return (bps / 1024).ToString("0") + " KB/s";
            return bps.ToString("0") + " B/s";
        }

        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MonitorForm());
        }
    }
}
