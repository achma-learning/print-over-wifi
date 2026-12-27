// Tray icon that keeps Snappy Driver Installer Origin in Share Mode. Runs without administrator rights.
// SdioShare.exe [--share | --stop] [--dir C:\SDIO] [--args "..."] [--log file] [--delay seconds]
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

class SdioShare : ApplicationContext
{
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc e, IntPtr l);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
    [DllImport("user32")] static extern IntPtr GetDlgItem(IntPtr h, int id);
    [DllImport("ntdll")] static extern int NtSetInformationProcess(IntPtr h, int what, ref int v, int size);
    [DllImport("user32")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32")] static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32")] static extern bool ShowWindowAsync(IntPtr h, int c);
    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32")] static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int InternalGetWindowText(IntPtr h, StringBuilder s, int n);   // does not wait when SDIO is busy
    [DllImport("user32")] static extern bool DestroyIcon(IntPtr h);
    struct RECT { public int L, T, R, B; }

    const int Share = 325, Stop = 326, Close = 327, License = 304;   // button numbers in SDIO's windows
    const string Key = @"Software\SdioShare";
    static string dir = @"C:\SDIO", args = "-uplimit:3000 -connections:100 -checkupdates -expertmode -scale:256 -wndsc:2", log;
    static int delay = -1;                          // seconds to wait at boot; -1 = the normal 5 minutes
    enum St { Off, Starting, Sharing, Open, Problem }

    readonly NotifyIcon icon = new NotifyIcon();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    readonly ToolStripMenuItem mStatus = new ToolStripMenuItem(), mShare = new ToolStripMenuItem("Start sharing now"), mStop = new ToolStripMenuItem("Stop sharing and close SDIO"),
        mShow = new ToolStripMenuItem("Show the SDIO window"), mBoot = new ToolStripMenuItem("Start sharing at boot");
    St state = St.Off; string text = "Not sharing"; int pid; DateTime started, nextClick, pressed, logged; bool told, following; int clicks; DateTime due = DateTime.MaxValue, idle = DateTime.MinValue;
    readonly EventWaitHandle ask; static EventWaitHandle askStop;

    [STAThread] static void Main(string[] a)
    {
        bool now = false, halt = false;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] == "--share") now = true;
            else if (a[i] == "--stop") halt = true;
            else if (a[i] == "--dir" && i + 1 < a.Length) dir = a[++i];
            else if (a[i] == "--args" && i + 1 < a.Length) args = a[++i];
            else if (a[i] == "--delay" && i + 1 < a.Length) delay = int.Parse(a[++i]);
            else if (a[i] == "--log" && i + 1 < a.Length) log = a[++i];
        }
        string id = "SdioShare_" + dir.ToLowerInvariant().Replace('\\', '_').Replace(':', '_');
        bool first; EventWaitHandle ev = new EventWaitHandle(false, EventResetMode.AutoReset, id, out first);
        EventWaitHandle ev2 = new EventWaitHandle(false, EventResetMode.AutoReset, id + "_stop");
        if (!first) { if (now) ev.Set(); if (halt) ev2.Set(); return; }
        if (halt) return;
        askStop = ev2;       // icon already running: pass the request on
        Application.EnableVisualStyles();
        Application.Run(new SdioShare(ev, now));
    }

    static bool Boot
    {
        get { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Key)) return k == null || !0.Equals(k.GetValue("ShareAtBoot", 1)); }
        set { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue("ShareAtBoot", value ? 1 : 0, RegistryValueKind.DWord); }
    }

    SdioShare(EventWaitHandle ev, bool now)
    {
        ask = ev;
        ContextMenuStrip m = new ContextMenuStrip();
        mStatus.Enabled = false; mBoot.Checked = Boot;
        mShare.Click += delegate { Begin(); };
        mStop.Click += delegate { End(); };
        mShow.Click += delegate { ShowSdio(); };
        mBoot.Click += delegate { Boot = !mBoot.Checked; if (!Boot && due != DateTime.MaxValue) { due = DateTime.MaxValue; Set(St.Off, "Not sharing"); } mBoot.Checked = Boot; Log("start at boot: " + mBoot.Checked); };
        m.Items.AddRange(new ToolStripItem[] { mStatus, new ToolStripSeparator(), mShare, mStop, mShow, new ToolStripSeparator(), mBoot, new ToolStripSeparator(),
            new ToolStripMenuItem("Open the drivers folder", null, delegate { Process.Start("explorer.exe", "\"" + Path.Combine(dir, "drivers") + "\""); }),
            new ToolStripMenuItem("Close this icon", null, delegate { icon.Visible = false; ExitThread(); }) });
        icon.ContextMenuStrip = m; icon.DoubleClick += delegate { ShowSdio(); };
        Set(St.Off, "Not sharing"); icon.Visible = true;
        Log("icon started, share at boot: " + Boot);
        // Printing comes first: right after Windows starts, sharing waits 5 minutes
        bool justBooted = (uint)Environment.TickCount < 600000;
        if (now) Begin();
        else if (Boot && (justBooted || delay >= 0)) { due = DateTime.Now.AddSeconds(delay >= 0 ? delay : 300); Log("waiting until " + due.ToString("HH:mm:ss") + ", printing goes first"); }
        else if (Boot) Begin();
        timer.Interval = 2000; timer.Tick += delegate { try { Tick(); } catch (Exception e) { Log("error " + e.Message); } }; timer.Start();
    }

    static void Log(string s) { if (log != null) try { File.AppendAllText(log, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + s + "\r\n"); } catch { } }

    void Set(St s, string t)
    {
        if (s == state && t == text && icon.Icon != null) return;
        if (s != state || (DateTime.Now - logged).TotalMinutes >= 10) { Log(s + ": " + t); logged = DateTime.Now; }
        state = s; text = t;
        Color c = s == St.Sharing ? Color.FromArgb(40, 160, 80) : s == St.Starting ? Color.FromArgb(230, 150, 20) : s == St.Problem ? Color.FromArgb(200, 45, 45) : Color.Gray;
        using (Bitmap b = new Bitmap(16, 16))
        {
            using (Graphics g = Graphics.FromImage(b))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (Brush f = new SolidBrush(c)) g.FillEllipse(f, 0, 0, 15, 15);
                g.FillPolygon(Brushes.White, new Point[] { new Point(8, 3), new Point(12, 8), new Point(9, 8), new Point(9, 12), new Point(6, 12), new Point(6, 8), new Point(3, 8) });
            }
            IntPtr h = b.GetHicon(); Icon old = icon.Icon;
            using (Icon t2 = Icon.FromHandle(h)) icon.Icon = (Icon)t2.Clone();
            DestroyIcon(h); if (old != null) old.Dispose();
        }
        icon.Text = ("Drivers: " + t).Length > 63 ? ("Drivers: " + t).Substring(0, 63) : "Drivers: " + t;
        mStatus.Text = t;
        mShare.Enabled = s == St.Off || s == St.Problem; mStop.Enabled = s == St.Sharing || s == St.Starting || s == St.Problem; mShow.Enabled = s != St.Off;
    }

    void Tell(string t, ToolTipIcon i) { icon.ShowBalloonTip(8000, "Driver sharing", t, i); }

    // SDIO started from our folder. Its path cannot be read when it runs as administrator, so that counts as a match too.
    static int Find()
    {
        foreach (Process p in Process.GetProcesses())
            using (p)
                if (p.ProcessName.StartsWith("SDIO_", StringComparison.OrdinalIgnoreCase))
                {
                    string f = null; try { f = p.MainModule.FileName; } catch { }
                    if (f == null ? dir.Equals(@"C:\SDIO", StringComparison.OrdinalIgnoreCase) : f.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)) return p.Id;
                }
        return 0;
    }

    static bool Active(IntPtr d) { return !IsWindowEnabled(GetDlgItem(d, Share)) && IsWindowEnabled(GetDlgItem(d, Stop)); }
    static bool Mine(int id) { try { using (Process p = Process.GetProcessById(id)) return p.MainModule.FileName != null; } catch { return false; } }

    static List<IntPtr> Windows(int pid)
    {
        List<IntPtr> r = new List<IntPtr>();
        EnumWindows(delegate(IntPtr h, IntPtr l) { uint p; GetWindowThreadProcessId(h, out p); if (p == pid) r.Add(h); return true; }, IntPtr.Zero);
        return r;
    }
    static string Class(IntPtr h) { StringBuilder s = new StringBuilder(100); GetClassName(h, s, 100); return s.ToString(); }
    static string Label(IntPtr d, int id) { StringBuilder s = new StringBuilder(200); InternalGetWindowText(GetDlgItem(d, id), s, 200); return s.ToString(); }
    static IntPtr MainWindow(int pid) { foreach (IntPtr h in Windows(pid)) if (Class(h) == "classSDIOMain") return h; return IntPtr.Zero; }
    static IntPtr Dialog(int pid, int child) { foreach (IntPtr h in Windows(pid)) if (Class(h) == "#32770" && GetDlgItem(h, child) != IntPtr.Zero) return h; return IntPtr.Zero; }

    void Begin()
    {
        due = DateTime.MaxValue;
        if (state == St.Starting || state == St.Sharing) return;
        if (Find() != 0) { Set(St.Open, "SDIO is already open"); Tell("SDIO is already open. It may be downloading, so it was left alone.", ToolTipIcon.Info); return; }
        string d = Path.Combine(dir, "drivers"); string[] exe = Directory.Exists(dir) ? Directory.GetFiles(dir, "SDIO_x64_R*.exe") : new string[0];
        if (exe.Length == 0) { Set(St.Problem, "SDIO was not found in " + dir); return; }
        if (!Directory.Exists(d) || Directory.GetFiles(d, "*.7z").Length == 0) { Set(St.Problem, "There are no driver packs to share yet"); return; }
        Array.Sort(exe, StringComparer.OrdinalIgnoreCase);
        ProcessStartInfo i = new ProcessStartInfo(exe[exe.Length - 1], args); i.WorkingDirectory = dir; i.UseShellExecute = false; i.WindowStyle = ProcessWindowStyle.Minimized;
        i.EnvironmentVariables["__COMPAT_LAYER"] = "RunAsInvoker";     // sharing needs no administrator rights
        try { using (Process p = Process.Start(i)) { pid = p.Id; Lower(p); } }
        catch (Exception e) { Set(St.Problem, "SDIO could not start"); Log(e.Message); return; }
        started = DateTime.Now; nextClick = started.AddSeconds(15); pressed = DateTime.MinValue; told = false; following = false; clicks = 0; timer.Interval = 250;
        Set(St.Starting, "Starting, please wait");
    }

    // Low processor and disk priority, so that printing and normal use go first
    static void Lower(Process p)
    {
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; int low = 1; Log("low priority set, disk result " + NtSetInformationProcess(p.Handle, 33, ref low, 4)); } catch (Exception e) { Log("priority: " + e.Message); }
    }

    static bool PrintReady()
    {
        try { using (System.Net.Sockets.TcpClient c = new System.Net.Sockets.TcpClient()) { c.Connect("127.0.0.1", 631); return true; } } catch { return false; }
    }

    void End()
    {
        int p = pid != 0 ? pid : Find(); IntPtr h = p == 0 ? IntPtr.Zero : MainWindow(p);
        IntPtr d = p == 0 ? IntPtr.Zero : Dialog(p, Close); if (d != IntPtr.Zero) PostMessage(GetDlgItem(d, Close), 0xF5, IntPtr.Zero, IntPtr.Zero);
        if (h != IntPtr.Zero) PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero);
        pid = 0; following = false; Set(St.Off, "Not sharing");
    }

    void Follow(IntPtr d)
    {
        following = true;
        Match m = Regex.Match(Label(d, 341), @"\((\d+)\s*%\)");         // a percentage only appears while the packs are checked
        if (m.Success) { timer.Interval = 2000; Set(St.Starting, "Checking packs before sharing: " + m.Groups[1].Value + "%"); return; }
        string up = Label(d, 335); int c = up.IndexOf(':'); up = c < 0 ? "" : up.Substring(c + 1).Trim();
        timer.Interval = 2000;
        Set(St.Sharing, up == "" || up.IndexOf('%') >= 0 ? "Sharing driver packs" : "Sharing, sent " + up);
    }

    void ShowSdio() { int p = pid != 0 ? pid : Find(); IntPtr h = p == 0 ? IntPtr.Zero : MainWindow(p); if (h != IntPtr.Zero) { ShowWindowAsync(h, 9); IntPtr d = Dialog(p, Share); if (d != IntPtr.Zero) { ShowWindowAsync(d, 5); h = d; } SetForegroundWindow(h); } }

    void Tick()
    {
        if (ask.WaitOne(0)) Begin();
        if (askStop.WaitOne(0) && mStop.Enabled) End();
        if (due != DateTime.MaxValue)
        {
            double left = (due - DateTime.Now).TotalSeconds;
            if (left > 0) { Set(St.Off, "Printing first. Sharing starts in " + (left > 60 ? (int)Math.Ceiling(left / 60) + " min" : "less than 1 min")); return; }
            if (left > -600 && !PrintReady()) { Set(St.Off, "Waiting for the print service"); return; }     // after 10 more minutes, go on without it
            Log("print service ready: " + PrintReady()); Begin(); return;
        }
        if (state == St.Open)
        {
            // Pick sharing up again, also when it was started before this icon. An SDIO opened as administrator is left alone.
            int f = Find(); IntPtr o = f != 0 && Mine(f) ? Dialog(f, Share) : IntPtr.Zero;
            if (o != IntPtr.Zero && Active(o)) { pid = f; Log("sharing found"); Follow(o); return; }
        }
        if (state == St.Open && Find() == 0) { Set(St.Off, "Not sharing"); return; }
        if (pid == 0) return;
        bool alive; try { using (Process p = Process.GetProcessById(pid)) alive = !p.HasExited; } catch { alive = false; }
        if (!alive) { pid = 0; Set(St.Off, "Not sharing"); return; }
        if (state == St.Sharing || (state == St.Starting && following))
        {
            IntPtr d = Dialog(pid, Share); if (d == IntPtr.Zero) { Set(St.Sharing, "Sharing driver packs"); return; }   // window closed by hand: SDIO goes on sharing
            // SDIO's window blinks now and then, so only believe that sharing stopped after 30 seconds
            if (Active(d)) { idle = DateTime.MinValue; Follow(d); return; }
            if (idle == DateTime.MinValue) idle = DateTime.Now;
            if ((DateTime.Now - idle).TotalSeconds > 30) { idle = DateTime.MinValue; following = false; Set(St.Open, "SDIO is open, not sharing"); }
            return;
        }
        if (state != St.Starting) return;

        IntPtr main = MainWindow(pid); if (main == IntPtr.Zero) return;
        if (Dialog(pid, License) != IntPtr.Zero)
        {
            if (!told) { told = true; Tell("SDIO is waiting for you to accept its licence.", ToolTipIcon.Info); }
            started = DateTime.Now; nextClick = started.AddSeconds(10); return;
        }
        IntPtr dlg = Dialog(pid, Share);
        if (dlg != IntPtr.Zero)
        {
            if (IsIconic(main) && IsWindowVisible(dlg)) ShowWindowAsync(dlg, 0);      // keep the Updates window out of sight too
            IntPtr share = GetDlgItem(dlg, Share), stop = GetDlgItem(dlg, Stop);
            if (pressed != DateTime.MinValue && !IsWindowEnabled(share) && IsWindowEnabled(stop) && (DateTime.Now - pressed).TotalSeconds > 5)
            {
                Log("SDIO says: " + Label(dlg, 341) + " | " + Label(dlg, 331) + " | " + Label(dlg, 332) + " | " + Label(dlg, 335) + " | " + Label(dlg, 334));
                Follow(dlg); return;
            }
            if (IsWindowEnabled(share) && DateTime.Now > nextClick) {
                // Minimise first: SDIO stops answering once it starts reading the packs
                if (!IsIconic(main)) { Log("minimise"); ShowWindowAsync(main, 7); nextClick = DateTime.Now.AddSeconds(3); return; }
                Log("press Share"); PostMessage(dlg, 0x111, new IntPtr(Share), share); pressed = DateTime.Now; nextClick = DateTime.Now.AddSeconds(30); }
        }
        else if (DateTime.Now > nextClick)
        {
            // SDIO starts minimised and takes the click that way. Only if that fails twice is its window opened.
            if (IsIconic(main) && clicks >= 2) { Log("restore the window"); ShowWindowAsync(main, 4); nextClick = DateTime.Now.AddSeconds(3); return; }
            // Expert mode shows an "Updates" button on the left of the main window. The bar in the list is not used: it is gone when nothing is new.
            RECT r; if (IsIconic(main) || (GetClientRect(main, out r) && r.R > 600 && r.B > 500))
            {
                IntPtr at = new IntPtr((369 << 16) | 52); clicks++; Log("open Updates" + (IsIconic(main) ? ", minimised" : ""));
                PostMessage(main, 0x200, IntPtr.Zero, at); PostMessage(main, 0x201, new IntPtr(1), at); PostMessage(main, 0x202, IntPtr.Zero, at);
            }
            nextClick = DateTime.Now.AddSeconds(15);
        }
        if ((DateTime.Now - started).TotalMinutes > 10) { Set(St.Problem, "Sharing did not start. Check the internet connection"); Tell(text, ToolTipIcon.Warning); }
    }
}
