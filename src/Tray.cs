// Small tray icon for the printer PC: shows the printer state, warns about problems, opens the print page.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

static class Tray
{
    const string Url = "http://127.0.0.1:631/";
    static NotifyIcon icon; static string level = "", message = ""; static bool busy; static int misses; static SynchronizationContext ui;
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

    [STAThread]
    static void Main(string[] args)
    {
        bool first;
        using (Mutex m = new Mutex(true, "WifiPrintTray", out first))
        {
            if (!first) return;
            Application.EnableVisualStyles();
            ContextMenuStrip menu = new ContextMenuStrip();
            ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            ToolStripItem open = menu.Items.Add("Open print page", null, delegate { Open(Url); });
            open.Font = new Font(open.Font, FontStyle.Bold);
            menu.Items.Add("Open printed files", null, delegate
            {
                string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "Printed files");
                if (Directory.Exists(d)) Open(d);
            });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Close this icon", null, delegate { icon.Visible = false; Application.Exit(); });
            icon = new NotifyIcon(); icon.ContextMenuStrip = menu;
            icon.DoubleClick += delegate { Open(Url); };
            icon.BalloonTipClicked += delegate { Open(Url); };
            Show("starting", "Checking the printer...");
            icon.Visible = true;
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer(); t.Interval = 8000;
            t.Tick += delegate { Check(); }; t.Start(); Check();
            Application.Run();
        }
    }
    static void Open(string what) { try { Process.Start(what); } catch (Exception e) { MessageBox.Show(e.Message, "Printer"); } }

    static void Check()
    {
        if (busy) return; busy = true;
        ThreadPool.QueueUserWorkItem(delegate
        {
            string a = null;
            try
            {
                HttpWebRequest r = (HttpWebRequest)WebRequest.Create(Url + "api/tray"); r.Timeout = 5000; r.Proxy = null;
                using (WebResponse w = r.GetResponse()) using (StreamReader s = new StreamReader(w.GetResponseStream())) a = s.ReadToEnd();
            }
            catch { }
            ui.Post(delegate
            {
                busy = false;
                if (a == null) { if (++misses >= 4) Show("problem", "The print service is not running."); return; }   // allow for a slow start
                misses = 0; string[] p = a.Split(new char[] { '\n' }, 2);
                Show(p[0], p.Length > 1 ? p[1] : "");
            }, null);
        });
    }
    static void Show(string l, string m)
    {
        if (l == level && m == message) return;
        bool alert = l == "problem" && (level != "problem" || m != message), fixedNow = l != "problem" && level == "problem";
        level = l; message = m;
        Color c = l == "problem" ? Color.FromArgb(214, 48, 36) : l == "printing" ? Color.FromArgb(40, 120, 210) : l == "ready" ? Color.FromArgb(40, 150, 90) : Color.Gray;
        Icon old = icon.Icon; icon.Icon = Draw(c, l == "problem"); if (old != null) old.Dispose();
        string tip = "Printer: " + m; icon.Text = tip.Length > 63 ? tip.Substring(0, 60) + "..." : tip;
        if (alert) icon.ShowBalloonTip(15000, "Printer needs attention", m, ToolTipIcon.Warning);
        else if (fixedNow) icon.ShowBalloonTip(5000, "Printer", "The printer is working again.", ToolTipIcon.Info);
    }
    static Icon Draw(Color c, bool bang)
    {
        using (Bitmap b = new Bitmap(16, 16))
        {
            using (Graphics g = Graphics.FromImage(b)) using (SolidBrush f = new SolidBrush(c))
            {
                g.FillRectangle(Brushes.White, 4, 1, 8, 5); g.DrawRectangle(Pens.DimGray, 4, 1, 7, 5);
                g.FillRectangle(f, 1, 5, 14, 7);
                g.FillRectangle(Brushes.White, 4, 9, 8, 6); g.DrawRectangle(Pens.DimGray, 4, 9, 7, 5);
                if (bang) { g.FillRectangle(f, 7, 10, 2, 2); g.FillRectangle(f, 7, 13, 2, 1); }
            }
            IntPtr h = b.GetHicon();
            try { using (Icon t = Icon.FromHandle(h)) return (Icon)t.Clone(); } finally { DestroyIcon(h); }
        }
    }
}
