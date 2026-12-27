// WifiPrint: makes a USB printer on this PC look like a standard IPP network printer.
// Receives PWG raster or JPEG pages and prints them through the installed Windows driver.
// Kept to C# 4 / .NET 4.0 so it compiles with the compiler built into Windows 7.
//   WifiPrint.exe                      run as Windows service
//     --printer NAME  Windows printer to share (exact name, or part of it)
//     --name NAME     name shown to phones and computers (default: the printer name)
//     --archive DIR   keep a PDF copy of every print in DIR, deleted after 90 days
//   WifiPrint.exe --console [--port N] [--png DIR]   run in a window; --png saves pages instead of printing
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Threading;

static class Config
{
    public static int Port = 631;
    public static string PngDir = null;
    public static string Bind = "+";
    public static string ArchiveDir = null;     // printed jobs are kept here as PDF
    public const int KeepDays = 90;
    public static string PrinterMatch = null;   // Windows printer to share
    public static string Shown = null;
    public static string DisplayName { get { return Cut(Shown ?? PrinterMatch ?? "Printer", 60); } }
    public static string HostLabel { get { return Cut("print-" + Plain(Environment.MachineName, '-').ToLowerInvariant(), 60); } }
    // Stays the same after a restart, and differs between two PCs or two printers
    public static string Uuid
    {
        get
        {
            using (System.Security.Cryptography.SHA256 h = new System.Security.Cryptography.SHA256Managed())
            {
                byte[] b = new byte[16]; Array.Copy(h.ComputeHash(Encoding.UTF8.GetBytes("WifiPrint|" + Environment.MachineName + "|" + PrinterMatch + "|" + Port)), b, 16);
                b[7] = (byte)((b[7] & 0x0f) | 0x80); b[8] = (byte)((b[8] & 0x3f) | 0x80);
                return new Guid(b).ToString();
            }
        }
    }
    public static string Plain(string s, char fill)
    {
        StringBuilder b = new StringBuilder();
        foreach (char c in s) b.Append(c < 128 && char.IsLetterOrDigit(c) ? c : fill);
        return b.ToString().Trim(fill);
    }
    static string Cut(string s, int bytes) { while (Encoding.UTF8.GetByteCount(s) > bytes) s = s.Substring(0, s.Length - 1); return s.Trim(); }
    public const long MaxBytes = 1024L * 1024 * 1024;
    public static string BaseDir = AppDomain.CurrentDomain.BaseDirectory;
    public static string SpoolDir { get { return Path.Combine(BaseDir, "spool"); } }
}

static class Log
{
    static readonly object L = new object();
    public static void W(string s)
    {
        try
        {
            lock (L)
            {
                string p = Path.Combine(Config.BaseDir, "log.txt");
                if (File.Exists(p) && new FileInfo(p).Length > 1000000)
                {
                    File.Copy(p, p + ".old", true);
                    File.Delete(p);
                }
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + s;
                File.AppendAllText(p, line + "\r\n");
                if (Environment.UserInteractive) Console.WriteLine(line);
            }
        }
        catch { }
    }
}

// ---------- IPP encoding ----------
class IppWriter
{
    readonly MemoryStream m = new MemoryStream();
    public HashSet<string> Only;   // null = write everything
    public void B(int v) { m.WriteByte((byte)v); }
    public void S(int v) { B(v >> 8); B(v); }
    public void I(int v) { S(v >> 16); S(v); }
    public byte[] Done() { B(3); return m.ToArray(); }
    static byte[] Int(int v) { return new byte[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v }; }
    void Raw(int tag, string name, byte[] v)
    {
        byte[] n = Encoding.UTF8.GetBytes(name);
        B(tag); S(n.Length); m.Write(n, 0, n.Length); S(v.Length); m.Write(v, 0, v.Length);
    }
    bool Want(string name) { return Only == null || Only.Contains(name); }
    public void Str(int tag, string name, params string[] vals)
    {
        if (!Want(name)) return;
        for (int i = 0; i < vals.Length; i++) Raw(tag, i == 0 ? name : "", Encoding.UTF8.GetBytes(vals[i]));
    }
    public void Kw(string name, params string[] v) { Str(0x44, name, v); }
    public void Num(int tag, string name, params int[] vals)
    {
        if (!Want(name)) return;
        for (int i = 0; i < vals.Length; i++) Raw(tag, i == 0 ? name : "", Int(vals[i]));
    }
    public void Integer(string name, params int[] v) { Num(0x21, name, v); }
    public void Enum(string name, params int[] v) { Num(0x23, name, v); }
    public void Bool(string name, bool v) { if (Want(name)) Raw(0x22, name, new byte[] { (byte)(v ? 1 : 0) }); }
    public void Range(string name, int a, int b)
    {
        if (!Want(name)) return;
        byte[] r = new byte[8]; Int(a).CopyTo(r, 0); Int(b).CopyTo(r, 4); Raw(0x33, name, r);
    }
    public void Res(string name, params int[] dpis)
    {
        if (!Want(name)) return;
        for (int i = 0; i < dpis.Length; i++)
        {
            byte[] r = new byte[9]; Int(dpis[i]).CopyTo(r, 0); Int(dpis[i]).CopyTo(r, 4); r[8] = 3;
            Raw(0x32, i == 0 ? name : "", r);
        }
    }
    public void Date(string name, DateTime d)
    {
        if (!Want(name)) return;
        d = d.ToUniversalTime();
        Raw(0x31, name, new byte[] { (byte)(d.Year >> 8), (byte)d.Year, (byte)d.Month, (byte)d.Day, (byte)d.Hour,
            (byte)d.Minute, (byte)d.Second, 0, (byte)'+', 0, 0 });
    }
    void MemberInt(string n, int v) { Raw(0x4a, "", Encoding.UTF8.GetBytes(n)); Raw(0x21, "", Int(v)); }
    void MemberKw(string n, string v) { Raw(0x4a, "", Encoding.UTF8.GetBytes(n)); Raw(0x44, "", Encoding.UTF8.GetBytes(v)); }
    void Size(int x, int y)
    {
        Raw(0x34, "", new byte[0]);
        MemberInt("x-dimension", x); MemberInt("y-dimension", y);
        Raw(0x37, "", new byte[0]);
    }
    public void MediaSizes(string name, Media[] list)
    {
        if (!Want(name)) return;
        for (int i = 0; i < list.Length; i++)
        {
            Raw(0x34, i == 0 ? name : "", new byte[0]);
            MemberInt("x-dimension", list[i].X); MemberInt("y-dimension", list[i].Y);
            Raw(0x37, "", new byte[0]);
        }
    }
    public void MediaCols(string name, Media[] list)
    {
        if (!Want(name)) return;
        for (int i = 0; i < list.Length; i++)
        {
            Raw(0x34, i == 0 ? name : "", new byte[0]);
            Raw(0x4a, "", Encoding.UTF8.GetBytes("media-size")); Size(list[i].X, list[i].Y);
            MemberInt("media-top-margin", Media.Margin); MemberInt("media-bottom-margin", Media.Margin);
            MemberInt("media-left-margin", Media.Margin); MemberInt("media-right-margin", Media.Margin);
            MemberKw("media-source", "auto"); MemberKw("media-type", "stationery");
            Raw(0x37, "", new byte[0]);
        }
    }
}

class Media
{
    public const int Margin = 423;   // hundredths of a millimetre
    public string Name; public int X, Y;
    public Media(string n, int x, int y) { Name = n; X = x; Y = y; }
    public static readonly Media[] All = {
        new Media("iso_a4_210x297mm", 21000, 29700), new Media("iso_a5_148x210mm", 14800, 21000),
        new Media("iso_a6_105x148mm", 10500, 14800), new Media("jis_b5_182x257mm", 18200, 25700),
        new Media("na_letter_8.5x11in", 21590, 27940), new Media("na_legal_8.5x14in", 21590, 35560) };
    public static string[] Names { get { return Array.ConvertAll(All, delegate(Media m) { return m.Name; }); } }
}

class IppRequest
{
    public int Major, Minor, Op, Id;
    public Dictionary<string, List<byte[]>> A = new Dictionary<string, List<byte[]>>();
    static int Rd(Stream s) { int b = s.ReadByte(); if (b < 0) throw new EndOfStreamException(); return b; }
    static int Rs(Stream s) { int a = Rd(s); return (a << 8) | Rd(s); }
    static byte[] Rn(Stream s, int n) { byte[] b = new byte[n]; Util.Fill(s, b, n); return b; }
    public static IppRequest Parse(Stream s)
    {
        IppRequest r = new IppRequest();
        r.Major = Rd(s); r.Minor = Rd(s); r.Op = Rs(s); r.Id = (Rs(s) << 16) | Rs(s);
        List<byte[]> cur = null; int depth = 0, total = 0;
        while (true)
        {
            int tag = Rd(s);
            if (tag == 3) break;
            if (tag < 0x10) { cur = null; continue; }
            string name = Encoding.UTF8.GetString(Rn(s, Rs(s)));
            byte[] v = Rn(s, Rs(s));
            total += v.Length + name.Length + 5;
            if (total > 1000000) throw new InvalidDataException("attributes too long");
            if (tag == 0x37) { depth--; continue; }
            if (tag == 0x34) { depth++; if (name.Length > 0) cur = null; continue; }
            if (depth > 0) continue;   // paper size is read from the page itself
            if (name.Length > 0) { cur = new List<byte[]>(); r.A[name] = cur; }
            if (cur != null) cur.Add(v);
        }
        return r;
    }
    public string Str(string n) { return A.ContainsKey(n) && A[n].Count > 0 ? Encoding.UTF8.GetString(A[n][0]) : null; }
    public int Int(string n, int def)
    {
        if (!A.ContainsKey(n) || A[n].Count == 0 || A[n][0].Length != 4) return def;
        byte[] b = A[n][0]; return (b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3];
    }
    public HashSet<string> Requested()
    {
        if (!A.ContainsKey("requested-attributes")) return null;
        HashSet<string> h = new HashSet<string>();
        foreach (byte[] b in A["requested-attributes"]) h.Add(Encoding.UTF8.GetString(b));
        return h;
    }
}

static class Util
{
    public static void Fill(Stream s, byte[] b, int n)
    {
        int o = 0;
        while (o < n) { int k = s.Read(b, o, n - o); if (k <= 0) throw new EndOfStreamException(); o += k; }
    }
}

// ---------- PWG raster ----------
class PwgReader : IDisposable
{
    readonly BufferedStream s;
    public int Width, Height, Dpi, DpiY; public float PtsW, PtsH;
    public PwgReader(string file)
    {
        s = new BufferedStream(File.OpenRead(file), 1 << 16);
        byte[] m = new byte[4]; Util.Fill(s, m, 4);
        if (Encoding.ASCII.GetString(m) != "RaS2") { s.Close(); throw new InvalidDataException("not PWG raster"); }
    }
    static int BE(byte[] h, int o) { return (h[o] << 24) | (h[o + 1] << 16) | (h[o + 2] << 8) | h[o + 3]; }
    // Returns an 8-bit grayscale page, or null at the end of the document
    public Bitmap Next()
    {
        int first = s.ReadByte();
        if (first < 0) return null;
        byte[] h = new byte[1796]; h[0] = (byte)first;
        byte[] rest = new byte[1795]; Util.Fill(s, rest, 1795); rest.CopyTo(h, 1);
        Dpi = BE(h, 276); DpiY = BE(h, 280); PtsW = BE(h, 352); PtsH = BE(h, 356);
        Width = BE(h, 372); Height = BE(h, 376);
        int bpp = BE(h, 388), bpl = BE(h, 392), cs = BE(h, 400);
        if (Width < 1 || Height < 1 || Width > 20000 || Height > 30000 || Dpi < 72 || DpiY < 72 || Dpi > 1200 || DpiY > 1200)
            throw new InvalidDataException("bad page header");
        if (!(bpp == 1 || bpp == 8 || bpp == 24) || bpl != (Width * bpp + 7) / 8)
            throw new InvalidDataException("unsupported pixel format bpp=" + bpp + " bpl=" + bpl);
        if (PtsW < 1 || PtsH < 1) { PtsW = Width * 72f / Dpi; PtsH = Height * 72f / DpiY; }
        bool black = cs == 3;   // 0 means white in "black" colour space
        int unit = bpp == 24 ? 3 : 1;
        Bitmap bmp = new Bitmap(Width, Height, PixelFormat.Format8bppIndexed);
        try
        {
            ColorPalette pal = bmp.Palette;
            for (int i = 0; i < 256; i++) pal.Entries[i] = Color.FromArgb(i, i, i);
            bmp.Palette = pal;
            BitmapData d = bmp.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.WriteOnly, PixelFormat.Format8bppIndexed);
            try
            {
                byte[] line = new byte[bpl], gray = new byte[Width], px = new byte[3];
                int y = 0;
                while (y < Height)
                {
                    int rep = s.ReadByte(); if (rep < 0) throw new EndOfStreamException();
                    rep++;
                    int o = 0;
                    while (o < bpl)
                    {
                        int c = s.ReadByte(); if (c < 0) throw new EndOfStreamException();
                        if (c == 128) { byte w = (byte)(black ? 0 : 255); while (o < bpl) line[o++] = w; }
                        else if (c < 128)
                        {
                            Util.Fill(s, px, unit);
                            for (int k = 0; k <= c && o + unit <= bpl; k++) for (int j = 0; j < unit; j++) line[o++] = px[j];
                        }
                        else
                        {
                            int n = (257 - c) * unit;
                            if (o + n > bpl) throw new InvalidDataException("line overflow");
                            byte[] t = new byte[n]; Util.Fill(s, t, n); Buffer.BlockCopy(t, 0, line, o, n); o += n;
                        }
                    }
                    if (bpp == 24) for (int x = 0, p = 0; x < Width; x++, p += 3) gray[x] = (byte)((line[p] * 77 + line[p + 1] * 150 + line[p + 2] * 29) >> 8);
                    else if (bpp == 8) Buffer.BlockCopy(line, 0, gray, 0, Width);
                    else for (int x = 0; x < Width; x++) gray[x] = (byte)((line[x >> 3] >> (7 - (x & 7)) & 1) * 255);
                    if (black) for (int x = 0; x < Width; x++) gray[x] = (byte)(255 - gray[x]);
                    for (int k = 0; k < rep && y < Height; k++, y++)
                        Marshal.Copy(gray, 0, new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), Width);
                }
            }
            finally { bmp.UnlockBits(d); }
            return bmp;
        }
        catch { bmp.Dispose(); throw; }
    }
    public void Dispose() { s.Close(); }
}

// ---------- PDF copies ----------
// A problem here is logged but never stops the printing itself.
class Archive
{
    static readonly System.Text.RegularExpressions.Regex Ours =
        new System.Text.RegularExpressions.Regex(@"^(\d{4}-\d\d-\d\d)_\d{6}_job\d+_.*\.pdf$");
    FileStream f; string temp, final; bool broken;
    readonly List<long> offs = new List<long>(); readonly List<int> pages = new List<int>();
    public static Archive Open(Job j)
    {
        Archive a = new Archive();
        if (Config.ArchiveDir == null) { a.broken = true; return a; }
        try
        {
            Directory.CreateDirectory(Config.ArchiveDir);
            StringBuilder n = new StringBuilder();
            foreach (char c in j.Name) n.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c);
            string s = n.ToString().Trim(); if (s.Length > 60) s = s.Substring(0, 60).Trim();
            if (s.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 4);
            a.final = Path.Combine(Config.ArchiveDir, DateTime.Now.ToString("yyyy-MM-dd_HHmmss") + "_job" + j.Id + "_" + s + ".pdf");
            a.temp = Path.Combine(Config.SpoolDir, j.Id + ".pdf.job");
            a.f = File.Create(a.temp); a.T("%PDF-1.4\n"); a.offs.Add(0); a.offs.Add(0);   // objects 1 and 2 are written last
        }
        catch (Exception e) { a.Fail(e); }
        return a;
    }
    void Fail(Exception e) { broken = true; Log.W("archive: " + e.Message); if (f != null) { f.Close(); try { File.Delete(temp); } catch { } } }
    void T(string s) { byte[] b = Encoding.ASCII.GetBytes(s); f.Write(b, 0, b.Length); }
    int Obj() { offs.Add(f.Position); T(offs.Count + " 0 obj\n"); return offs.Count; }
    static string N(double d) { return d.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture); }
    public void Add(Bitmap b, float w, float h)
    {
        if (broken) return;
        try
        {
            if (w < 1) { bool land = b.Width > b.Height; w = land ? 842 : 595; h = land ? 595 : 842; }
            double z = Math.Min(1.0, Math.Min(w * 300 / 72 / b.Width, h * 300 / 72 / b.Height));   // 300 dpi keeps files small
            int pw = Math.Max(1, (int)Math.Round(b.Width * z)), ph = Math.Max(1, (int)Math.Round(b.Height * z));
            byte[] jpg;
            using (Bitmap c = new Bitmap(pw, ph, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(c))
                { g.Clear(Color.White); g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.PixelOffsetMode = PixelOffsetMode.Half; g.DrawImage(b, new Rectangle(0, 0, pw, ph)); }
                MemoryStream m = new MemoryStream();
                EncoderParameters ep = new EncoderParameters(1); ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 80L);
                foreach (ImageCodecInfo k in ImageCodecInfo.GetImageEncoders()) if (k.MimeType == "image/jpeg") c.Save(m, k, ep);
                jpg = m.ToArray();
            }
            int im = Obj();
            T("<</Type/XObject/Subtype/Image/Width " + pw + "/Height " + ph + "/ColorSpace/DeviceRGB/BitsPerComponent 8/Filter/DCTDecode/Length " + jpg.Length + ">>stream\n");
            f.Write(jpg, 0, jpg.Length); T("\nendstream endobj\n");
            double s = Math.Min(w / pw, h / ph), dw = pw * s, dh = ph * s;
            string cs = "q " + N(dw) + " 0 0 " + N(dh) + " " + N((w - dw) / 2) + " " + N((h - dh) / 2) + " cm /I Do Q";
            int ct = Obj(); T("<</Length " + cs.Length + ">>stream\n" + cs + "\nendstream endobj\n");
            pages.Add(Obj());
            T("<</Type/Page/Parent 2 0 R/MediaBox[0 0 " + N(w) + " " + N(h) + "]/Resources<</XObject<</I " + im + " 0 R>>>>/Contents " + ct + " 0 R>>endobj\n");
        }
        catch (Exception e) { Fail(e); }
    }
    public void Close()
    {
        if (broken) return;
        try
        {
            if (pages.Count > 0)
            {
                offs[0] = f.Position; T("1 0 obj\n<</Type/Catalog/Pages 2 0 R>>endobj\n");
                offs[1] = f.Position; T("2 0 obj\n<</Type/Pages/Count " + pages.Count + "/Kids[");
                foreach (int p in pages) T(p + " 0 R ");
                T("]>>endobj\n");
                long x = f.Position; T("xref\n0 " + (offs.Count + 1) + "\n0000000000 65535 f \n");
                foreach (long o in offs) T(o.ToString("0000000000") + " 00000 n \n");
                T("trailer<</Size " + (offs.Count + 1) + "/Root 1 0 R>>\nstartxref\n" + x + "\n%%EOF\n");
            }
            f.Close();
            if (pages.Count > 0) File.Move(temp, final); else File.Delete(temp);
        }
        catch (Exception e) { Fail(e); }
    }
    // Deletes only files this program named itself; anything else in the folder is left alone
    public static void Clean()
    {
        if (Config.ArchiveDir == null || !Directory.Exists(Config.ArchiveDir)) return;
        foreach (string p in Directory.GetFiles(Config.ArchiveDir, "*.pdf"))
        {
            System.Text.RegularExpressions.Match m = Ours.Match(Path.GetFileName(p)); DateTime d;
            if (!m.Success || !DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out d)) continue;
            if ((DateTime.Today - d).TotalDays <= Config.KeepDays) continue;
            try { File.Delete(p); Log.W("archive: deleted after " + Config.KeepDays + " days: " + Path.GetFileName(p)); } catch (Exception e) { Log.W("archive: " + e.Message); }
        }
    }
    public static void StartCleaner()
    {
        Thread t = new Thread(delegate() { while (true) { try { Clean(); } catch (Exception e) { Log.W("archive: " + e.Message); } Thread.Sleep(TimeSpan.FromHours(6)); } });
        t.IsBackground = true; t.Start();
    }
}

// ---------- jobs ----------
class Job
{
    public int Id, State = 3, Copies = 1, Pages; public string Name = "", User = "", Reason = "none", File, From = "";
    public DateTime Created = DateTime.Now, Finished; public volatile bool Cancel;
    public bool Ended { get { return State >= 7; } }
}

static class Printing
{
    static readonly List<Job> jobs = new List<Job>();
    static readonly Queue<Job> queue = new Queue<Job>();
    static int nextId = (int)((DateTime.UtcNow - new DateTime(2026, 1, 1)).TotalMinutes);
    public static volatile bool Busy;
    public static void Start()
    {
        Directory.CreateDirectory(Config.SpoolDir);
        try { LoadHistory(); } catch (Exception e) { Log.W("history: " + e.Message); }
        foreach (string f in Directory.GetFiles(Config.SpoolDir, "*.job")) try { System.IO.File.Delete(f); } catch { }
        Thread t = new Thread(Worker); t.IsBackground = true; t.Start();
    }
    // Finished jobs are remembered in history.txt so the page still shows them after a restart
    static string HistoryFile { get { return Path.Combine(Config.BaseDir, "history.txt"); } }
    static string Clean(string s) { return s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '); }
    static void SaveHistory(Job j)
    {
        try
        {
            string line = string.Join("\t", new string[] { j.Id.ToString(), j.Created.ToUniversalTime().Ticks.ToString(), j.State.ToString(), j.Pages.ToString(), j.Copies.ToString(), Clean(j.From), Clean(j.User), Clean(j.Name) });
            lock (HistoryLock) System.IO.File.AppendAllText(HistoryFile, line + "\n", Encoding.UTF8);
        }
        catch (Exception e) { Log.W("history: " + e.Message); }
    }
    static readonly object HistoryLock = new object();
    static void LoadHistory()
    {
        if (!System.IO.File.Exists(HistoryFile)) return;
        List<string> keep = new List<string>();
        foreach (string l in System.IO.File.ReadAllLines(HistoryFile, Encoding.UTF8))
        {
            string[] c = l.Split('\t'); long ticks; int id;
            if (c.Length != 8 || !int.TryParse(c[0], out id) || !long.TryParse(c[1], out ticks)) continue;
            Job j = new Job(); j.Id = id; j.Created = new DateTime(ticks, DateTimeKind.Utc).ToLocalTime(); j.Finished = j.Created;
            if ((DateTime.Now - j.Created).TotalDays > Config.KeepDays) continue;
            j.State = int.Parse(c[2]); j.Pages = int.Parse(c[3]); j.Copies = int.Parse(c[4]); j.From = c[5]; j.User = c[6]; j.Name = c[7];
            if (!j.Ended) continue;
            int same = jobs.FindIndex(delegate(Job x) { return x.Id == id; });   // a later line replaces an earlier one
            if (same >= 0) { jobs[same] = j; keep[same] = l; continue; }
            keep.Add(l); jobs.Add(j); nextId = Math.Max(nextId, id);
        }
        if (jobs.Count > 100) jobs.RemoveRange(0, jobs.Count - 100);
        System.IO.File.WriteAllText(HistoryFile, keep.Count == 0 ? "" : string.Join("\n", keep.ToArray()) + "\n", Encoding.UTF8);
    }
    public static List<Job> All() { lock (jobs) return new List<Job>(jobs); }
    public static void CancelJob(Job j)
    {
        j.Cancel = true;
        if (j.File == null && !j.Ended) End(j, 7, "job-canceled-by-user");
    }
    public static Job Create(IppRequest r, string from)
    {
        Job j = new Job(); j.From = from;
        j.Name = r.Str("job-name") ?? r.Str("document-name") ?? "Document";
        j.User = r.Str("requesting-user-name") ?? "";
        j.Copies = Math.Max(1, Math.Min(99, r.Int("copies", 1)));
        lock (jobs)
        {
            j.Id = ++nextId; jobs.Add(j);
            while (jobs.Count > 100 && jobs[0].Ended) jobs.RemoveAt(0);
        }
        return j;
    }
    public static Job Find(int id) { lock (jobs) return jobs.Find(delegate(Job j) { return j.Id == id; }); }
    public static List<Job> List(bool done) { lock (jobs) return jobs.FindAll(delegate(Job j) { return j.Ended == done; }); }
    public static int Waiting { get { lock (jobs) return jobs.FindAll(delegate(Job j) { return !j.Ended; }).Count; } }
    public static void Enqueue(Job j) { lock (queue) { queue.Enqueue(j); Monitor.Pulse(queue); } }
    public static void End(Job j, int state, string reason) { j.Reason = reason; j.Finished = DateTime.Now; j.State = state; SaveHistory(j); }
    static void Worker()
    {
        while (true)
        {
            Job j;
            lock (queue) { while (queue.Count == 0) Monitor.Wait(queue); j = queue.Dequeue(); }
            Busy = true;
            try
            {
                if (j.Cancel) End(j, 7, "job-canceled-by-user");
                else
                {
                    j.State = 5; j.Reason = "job-printing";
                    Print(j);
                    if (j.Cancel) End(j, 7, "job-canceled-by-user"); else End(j, 9, "job-completed-successfully");
                }
                Log.W("job " + j.Id + " finished, state " + j.State + ", pages " + j.Pages + ", copies " + j.Copies);
            }
            catch (Exception e) { End(j, 8, "aborted-by-system"); Log.W("job " + j.Id + " FAILED: " + e); }
            Busy = false;
            try { System.IO.File.Delete(j.File); } catch { }
        }
    }
    public static string FindPrinter()
    {
        if (string.IsNullOrEmpty(Config.PrinterMatch)) return null;
        foreach (string p in PrinterSettings.InstalledPrinters)
            if (p.Equals(Config.PrinterMatch, StringComparison.OrdinalIgnoreCase)) return p;
        foreach (string p in PrinterSettings.InstalledPrinters)
            if (p.IndexOf(Config.PrinterMatch, StringComparison.OrdinalIgnoreCase) >= 0) return p;
        return null;
    }
    static void Print(Job j)
    {
        byte[] m = new byte[4];
        using (FileStream f = System.IO.File.OpenRead(j.File)) Util.Fill(f, m, 4);
        bool jpeg = m[0] == 0xFF && m[1] == 0xD8;
        PwgReader rd = jpeg ? null : new PwgReader(j.File);
        Bitmap page = null;
        Archive arc = Archive.Open(j);
        try
        {
            page = jpeg ? new Bitmap(j.File) : rd.Next();
            if (page == null) throw new InvalidDataException("document has no pages");
            if (Config.PngDir != null)
            {
                while (page != null)
                {
                    j.Pages++;
                    arc.Add(page, jpeg ? 0 : rd.PtsW, jpeg ? 0 : rd.PtsH);
                    page.Save(Path.Combine(Config.PngDir, "job" + j.Id + "-p" + j.Pages + ".png"), ImageFormat.Png);
                    page.Dispose(); page = jpeg ? null : rd.Next();
                }
                return;
            }
            string name = FindPrinter();
            if (name == null) throw new InvalidOperationException("printer not installed");
            using (PrintDocument d = new PrintDocument())
            {
                d.PrinterSettings.PrinterName = name;
                d.PrinterSettings.Copies = (short)j.Copies;
                d.DocumentName = Spooler.Prefix + j.Id + ": " + j.Name;
                d.PrintController = new StandardPrintController();
                d.QueryPageSettings += delegate(object o, QueryPageSettingsEventArgs e)
                {
                    float w = jpeg ? 595 : rd.PtsW, h = jpeg ? 842 : rd.PtsH;
                    bool land = jpeg ? page.Width > page.Height : w > h;
                    if (w > h) { float t = w; w = h; h = t; }
                    PaperSize best = null; double err = 12;   // hundredths of an inch
                    foreach (PaperSize ps in d.PrinterSettings.PaperSizes)
                    {
                        double k = Math.Max(Math.Abs(ps.Width - w * 100 / 72), Math.Abs(ps.Height - h * 100 / 72));
                        if (k < err) { err = k; best = ps; }
                    }
                    if (best != null) e.PageSettings.PaperSize = best;
                    e.PageSettings.Landscape = land;
                };
                d.PrintPage += delegate(object o, PrintPageEventArgs e)
                {
                    if (j.Cancel) { e.Cancel = true; return; }
                    Graphics g = e.Graphics;
                    g.TranslateTransform(-e.PageSettings.HardMarginX, -e.PageSettings.HardMarginY);
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    if (jpeg)
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        RectangleF a = e.PageBounds; a.Inflate(-20, -20);
                        float z = Math.Min(a.Width / page.Width, a.Height / page.Height);
                        g.DrawImage(page, a.X + (a.Width - page.Width * z) / 2, a.Y + (a.Height - page.Height * z) / 2, page.Width * z, page.Height * z);
                    }
                    else
                    {
                        g.InterpolationMode = InterpolationMode.NearestNeighbor;
                        g.DrawImage(page, 0f, 0f, page.Width * 100f / rd.Dpi, page.Height * 100f / rd.DpiY);
                    }
                    j.Pages++;
                    arc.Add(page, jpeg ? 0 : rd.PtsW, jpeg ? 0 : rd.PtsH);
                    page.Dispose(); page = null;
                    page = jpeg ? null : rd.Next();
                    e.HasMorePages = page != null;
                };
                d.Print();
            }
        }
        finally { arc.Close(); if (page != null) page.Dispose(); if (rd != null) rd.Dispose(); }
    }
}

// ---------- Windows print queue ----------
class WinJob { public int Id, Status, Pages, Printed; public string Document, User, StatusText; public DateTime Time; }
class QueueState { public bool Found; public int Status, Attributes; public List<WinJob> Jobs = new List<WinJob>(); }
static class Spooler
{
    public const string Prefix = "WiFi #";
    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool OpenPrinter(string n, out IntPtr h, IntPtr d);
    [DllImport("winspool.drv")] static extern bool ClosePrinter(IntPtr h);
    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool GetPrinter(IntPtr h, int level, IntPtr b, int size, out int need);
    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool EnumJobs(IntPtr h, int first, int count, int level, IntPtr b, int size, out int need, out int got);
    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetJob(IntPtr h, int id, int level, IntPtr b, int cmd);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct JobInfo
    {
        public int JobId; public string Printer, Machine, User, Document, Datatype, StatusText; public int Status, Priority, Position, Total, Printed;
        public short Y, Mo, Dw, D, H, Mi, S, Ms;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PrinterInfo2
    {
        public string Server, Name, Share, Port, Driver, Comment, Location; public IntPtr DevMode; public string Sep, Proc, Datatype, Params; public IntPtr Sec;
        public int Attributes, Priority, DefaultPriority, StartTime, UntilTime, Status, Jobs, Ppm;
    }
    static readonly object L = new object(); static QueueState last; static DateTime lastTime;
    public static QueueState Read()
    {
        lock (L)
        {
            if (last != null && Math.Abs((DateTime.UtcNow - lastTime).TotalSeconds) < 2) return last;
            QueueState q = new QueueState(); string name = Printing.FindPrinter(); IntPtr h, b; int need, got;
            if (name != null && OpenPrinter(name, out h, IntPtr.Zero))
            {
                try
                {
                    GetPrinter(h, 2, IntPtr.Zero, 0, out need);
                    b = Marshal.AllocHGlobal(Math.Max(need, 1));
                    try
                    {
                        if (GetPrinter(h, 2, b, need, out need))
                        { PrinterInfo2 p = (PrinterInfo2)Marshal.PtrToStructure(b, typeof(PrinterInfo2)); q.Found = true; q.Status = p.Status; q.Attributes = p.Attributes; }
                    }
                    finally { Marshal.FreeHGlobal(b); }
                    EnumJobs(h, 0, 100, 1, IntPtr.Zero, 0, out need, out got);
                    if (need > 0)
                    {
                        b = Marshal.AllocHGlobal(need);
                        try
                        {
                            if (EnumJobs(h, 0, 100, 1, b, need, out need, out got))
                                for (int i = 0; i < got; i++)
                                {
                                    JobInfo x = (JobInfo)Marshal.PtrToStructure(new IntPtr(b.ToInt64() + (long)i * Marshal.SizeOf(typeof(JobInfo))), typeof(JobInfo));
                                    WinJob w = new WinJob(); w.Id = x.JobId; w.Status = x.Status; w.Pages = x.Total; w.Printed = x.Printed; w.Document = x.Document ?? ""; w.User = x.User ?? ""; w.StatusText = x.StatusText;
                                    try { w.Time = new DateTime(x.Y, x.Mo, x.D, x.H, x.Mi, x.S, DateTimeKind.Utc).ToLocalTime(); } catch { w.Time = DateTime.Now; }
                                    q.Jobs.Add(w);
                                }
                        }
                        finally { Marshal.FreeHGlobal(b); }
                    }
                }
                finally { ClosePrinter(h); }
            }
            last = q; lastTime = DateTime.UtcNow; Watch(q);
            return q;
        }
    }
    public static bool Delete(int id)
    {
        IntPtr h; string name = Printing.FindPrinter();
        if (name == null || !OpenPrinter(name, out h, IntPtr.Zero)) return false;
        try { return SetJob(h, id, 0, IntPtr.Zero, 5); } finally { ClosePrinter(h); lock (L) last = null; }
    }
    // Our own job number, or 0 for a print made directly on this PC
    public static int OurId(WinJob w)
    {
        int id = 0; int k = w.Document.IndexOf(": ");
        if (w.Document.StartsWith(Prefix) && k > Prefix.Length) int.TryParse(w.Document.Substring(Prefix.Length, k - Prefix.Length), out id);
        return id;
    }
    // A print that makes no progress for 3 minutes counts as stuck, because this printer rarely reports why
    static int headId, headPrinted; static DateTime headSince = DateTime.UtcNow;
    static void Watch(QueueState q)
    {
        int id = q.Jobs.Count > 0 ? q.Jobs[0].Id : 0, pr = q.Jobs.Count > 0 ? q.Jobs[0].Printed : 0;
        if (id != headId || pr != headPrinted) { headId = id; headPrinted = pr; headSince = DateTime.UtcNow; }
    }
    public static void Describe(QueueState q, out string level, out string msg)
    {
        level = "problem"; int s = q.Status, js = 0;
        foreach (WinJob w in q.Jobs) js |= w.Status;
        if (!q.Found) msg = "The printer is not installed on the printer PC.";
        else if ((s & 0x8) != 0) msg = "Paper jam. Open the printer and remove the paper.";
        else if ((s & 0x50) != 0 || (js & 0x40) != 0) msg = "No paper, or a paper problem. Check the paper tray.";
        else if ((s & 0x400000) != 0) msg = "A printer door is open.";
        else if ((s & 0x40000) != 0) msg = "The toner is empty.";
        else if ((s & 0x1080) != 0 || (q.Attributes & 0x400) != 0 || (js & 0x20) != 0) msg = "The printer is offline. Check that it is on and its USB cable is plugged in.";
        else if ((s & 0x1) != 0) msg = "Printing is paused on the printer PC.";
        else if ((s & 0x100002) != 0 || (js & 0x602) != 0) msg = "The printer reports an error. Check its screen, paper and toner.";
        else if (q.Jobs.Count > 0 && (DateTime.UtcNow - headSince).TotalMinutes >= 3) msg = "A print seems stuck. Check the printer's screen, paper and USB cable.";
        else if (q.Jobs.Count > 0 || Printing.Waiting > 0) { level = "printing"; int n = Math.Max(q.Jobs.Count, Printing.Waiting); msg = n == 1 ? "1 print in progress." : n + " prints in the queue."; }
        else { level = "ready"; msg = (s & 0x20000) != 0 ? "Ready, but the toner is low." : "The printer is on and has nothing waiting."; }
    }
}

// ---------- status page ----------
static class Web
{
    static readonly byte[] page = Load();
    static byte[] Load()
    {
        using (Stream s = typeof(Web).Assembly.GetManifestResourceStream("page.html")) { byte[] b = new byte[s.Length]; Util.Fill(s, b, b.Length); return b; }
    }
    static string J(string s)
    {
        StringBuilder b = new StringBuilder("\"");
        foreach (char c in s) if (c == '"' || c == '\\') b.Append('\\').Append(c); else if (c < 32 || c == '<') b.Append("\\u" + ((int)c).ToString("x4")); else b.Append(c);
        return b.Append('"').ToString();
    }
    static long Epoch(DateTime d) { return (long)(d.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds; }
    // Only addresses typed as an IP or localhost, so another web site cannot pose as this one
    static bool SafeHost(HttpListenerContext c) { IPAddress ip; string h = c.Request.Url.Host.Trim('[', ']'); return h == "localhost" || IPAddress.TryParse(h, out ip); }
    static string Row(int id, int win, string name, string status, bool bad, int pages, int copies, string from, DateTime t)
    {
        return "{\"id\":" + id + ",\"win\":" + win + ",\"name\":" + J(name) + ",\"status\":" + J(status) + ",\"bad\":" + (bad ? "true" : "false") +
            ",\"pages\":" + pages + ",\"copies\":" + copies + ",\"from\":" + J(from) + ",\"time\":" + Epoch(t) + "}";
    }
    public static void Get(HttpListenerContext c)
    {
        string path = c.Request.Url.AbsolutePath;
        c.Response.Headers["Cache-Control"] = "no-store"; c.Response.Headers["X-Content-Type-Options"] = "nosniff"; c.Response.Headers["X-Frame-Options"] = "DENY";
        if (path == "/api/status") { Server.Send(c, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(Status(c))); return; }
        if (path == "/api/tray") { string l, m; Spooler.Describe(Spooler.Read(), out l, out m); Server.Send(c, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(l + "\n" + m)); return; }
        if (path == "/") { Server.Send(c, "text/html; charset=utf-8", page); return; }
        c.Response.StatusCode = 404; c.Response.Close();
    }
    static string Status(HttpListenerContext c)
    {
        QueueState q = Spooler.Read(); string level, msg; Spooler.Describe(q, out level, out msg);
        IPAddress me = c.Request.RemoteEndPoint.Address; bool safe = SafeHost(c), local = safe && IPAddress.IsLoopback(me);
        List<Job> all = Printing.All(); List<string> now = new List<string>(), old = new List<string>(); HashSet<int> inQueue = new HashSet<int>();
        foreach (WinJob w in q.Jobs)
        {
            int id = Spooler.OurId(w); Job j = id == 0 ? null : all.Find(delegate(Job x) { return x.Id == id; });
            if (j != null) inQueue.Add(id);
            bool bad = (w.Status & 0x662) != 0;
            string st = (w.Status & 0x104) != 0 ? "Cancelling" : bad ? "Problem" : (w.Status & 0x10) != 0 ? "Printing" : "Waiting";
            bool show = local || (safe && j != null && j.From == me.ToString());
            now.Add(Row(id, w.Id, show ? (j != null ? j.Name : w.Document) : "Document", st, bad, j != null ? j.Pages : w.Pages, j != null ? j.Copies : 1,
                j != null ? Device(j.From, me) : "printer PC", j != null ? j.Created : w.Time));
        }
        all.Reverse();
        foreach (Job j in all)
        {
            if (inQueue.Contains(j.Id)) continue;
            bool show = local || (safe && j.From == me.ToString());
            string st = !j.Ended ? (j.State == 5 ? "Preparing" : j.File == null ? "Receiving" : "Waiting") : j.State == 9 ? "Sent to printer" : j.State == 7 ? "Cancelled" : "Failed";
            string row = Row(j.Id, 0, show ? j.Name : "Document", st, j.State == 8, j.Pages, j.Copies, Device(j.From, me), j.Created);
            if (!j.Ended) now.Add(row); else if (old.Count < 20) old.Add(row);
        }
        return "{\"printer\":" + J(Config.DisplayName) + ",\"archive\":" + (Config.ArchiveDir != null ? "true" : "false") + ",\"level\":" + J(level) + ",\"message\":" + J(msg) + ",\"local\":" + (local ? "true" : "false") + ",\"queue\":[" + string.Join(",", now.ToArray()) + "],\"recent\":[" + string.Join(",", old.ToArray()) + "]}";
    }
    static string Device(string from, IPAddress me) { return from == me.ToString() ? "this device" : "device " + from; }
    public static void Cancel(HttpListenerContext c)
    {
        // The custom header stops other web sites from cancelling prints through a visitor's browser
        if (c.Request.Headers["X-WifiPrint"] != "1" || !SafeHost(c)) { c.Response.StatusCode = 403; c.Response.Close(); return; }
        int id, win; int.TryParse(c.Request.QueryString["id"], out id); int.TryParse(c.Request.QueryString["win"], out win); bool ok = false;
        Job j = id == 0 ? null : Printing.Find(id);
        if (j != null && !j.Ended) { Printing.CancelJob(j); ok = true; }
        foreach (WinJob w in Spooler.Read().Jobs) if (w.Id == win && Spooler.OurId(w) == id) if (Spooler.Delete(win)) { ok = true; if (j != null && j.State == 9) Printing.End(j, 7, "job-canceled-by-user"); }
        Log.W("cancel id=" + id + " win=" + win + " from " + c.Request.RemoteEndPoint.Address + " ok=" + ok);
        Server.Send(c, "application/json", Encoding.ASCII.GetBytes(ok ? "{\"ok\":true}" : "{\"ok\":false}"));
    }
}

// ---------- IPP over HTTP ----------
class Server
{
    readonly HttpListener http = new HttpListener();
    static readonly DateTime started = DateTime.Now;
    static readonly int[] Ops = { 2, 4, 5, 6, 8, 9, 10, 11, 0x39, 0x3B, 0x3C };
    public void Start()
    {
        http.Prefixes.Add("http://" + Config.Bind + ":" + Config.Port + "/");
        http.Start();
        for (int i = 0; i < 4; i++) { Thread t = new Thread(Loop); t.IsBackground = true; t.Start(); }
        Log.W("listening on port " + Config.Port + ", printer: " + (Printing.FindPrinter() ?? "NOT FOUND"));
    }
    public void Stop() { try { http.Close(); } catch { } }
    void Loop()
    {
        while (http.IsListening)
        {
            HttpListenerContext c;
            try { c = http.GetContext(); } catch { return; }
            try { Handle(c); }
            catch (Exception e) { Log.W("request error from " + c.Request.RemoteEndPoint + ": " + e.Message); try { c.Response.Abort(); } catch { } }
        }
    }
    public static void Send(HttpListenerContext c, string type, byte[] b)
    {
        c.Response.ContentType = type; c.Response.ContentLength64 = b.Length;
        c.Response.OutputStream.Write(b, 0, b.Length); c.Response.Close();
    }
    void Handle(HttpListenerContext c)
    {
        if (c.Request.HttpMethod != "POST")
        {
            Web.Get(c); return;
        }
        if (c.Request.Url.AbsolutePath == "/api/cancel") { Web.Cancel(c); return; }
        if (c.Request.ContentType == null || !c.Request.ContentType.StartsWith("application/ipp", StringComparison.OrdinalIgnoreCase))
        { c.Response.StatusCode = 415; c.Response.Close(); return; }
        BufferedStream body = new BufferedStream(c.Request.InputStream, 1 << 16);
        IppRequest r = IppRequest.Parse(body);
        byte[] reply = Run(r, body, c.Request.Url.Authority, c.Request.RemoteEndPoint);
        byte[] junk = new byte[8192]; while (body.Read(junk, 0, junk.Length) > 0) { }
        Send(c, "application/ipp", reply);
    }
    static IppWriter Head(IppRequest r, int status)
    {
        IppWriter w = new IppWriter();
        w.B(r.Major >= 2 ? 2 : 1); w.B(r.Major >= 2 ? 0 : 1); w.S(status); w.I(r.Id);
        w.B(1); w.Str(0x47, "attributes-charset", "utf-8"); w.Str(0x48, "attributes-natural-language", "en");
        return w;
    }
    static int JobId(IppRequest r)
    {
        int id = r.Int("job-id", 0); string u = r.Str("job-uri");
        if (id == 0 && u != null) int.TryParse(u.Substring(u.LastIndexOf('/') + 1), out id);
        return id;
    }
    static bool SaveData(Job j, Stream s)
    {
        string path = Path.Combine(Config.SpoolDir, j.Id + ".job"); long total = 0;
        try
        {
            using (FileStream f = File.Create(path))
            {
                byte[] b = new byte[65536]; int n;
                while ((n = s.Read(b, 0, b.Length)) > 0)
                {
                    total += n; if (total > Config.MaxBytes) throw new InvalidDataException("document too large");
                    f.Write(b, 0, n);
                }
            }
        }
        catch { try { File.Delete(path); } catch { } Printing.End(j, 8, "aborted-by-system"); throw; }
        if (total == 0) { File.Delete(path); return false; }
        j.File = path;
        return true;
    }
    static bool FormatOk(IppRequest r)
    {
        string f = r.Str("document-format");
        return f == null || f == "image/pwg-raster" || f == "image/jpeg" || f == "application/octet-stream";
    }
    static void JobAttrs(IppWriter w, Job j, string host)
    {
        w.B(2);
        w.Str(0x45, "job-uri", "ipp://" + host + "/ipp/print/" + j.Id); w.Integer("job-id", j.Id);
        w.Str(0x45, "job-printer-uri", "ipp://" + host + "/ipp/print");
        w.Enum("job-state", j.State); w.Kw("job-state-reasons", j.Reason);
        w.Str(0x42, "job-name", j.Name); w.Str(0x42, "job-originating-user-name", j.User);
        w.Integer("job-impressions-completed", j.Pages);
        w.Integer("time-at-creation", Up(j.Created));
        w.Integer("job-printer-up-time", Up(DateTime.Now));
        if (j.State >= 5) w.Integer("time-at-processing", Up(j.Created)); else w.Str(0x13, "time-at-processing", "");
        if (j.Ended) w.Integer("time-at-completed", Up(j.Finished)); else w.Str(0x13, "time-at-completed", "");
    }
    static int Up(DateTime t) { return Math.Max(1, (int)(t - started).TotalSeconds + 1); }
    byte[] Run(IppRequest r, Stream body, string host, IPEndPoint from)
    {
        IppWriter w; Job j;
        if (r.Op != 11 && r.Op != 9) Log.W("op 0x" + r.Op.ToString("X4") + " from " + from.Address + " format=" + r.Str("document-format"));
        switch (r.Op)
        {
            case 0x02: case 0x04: case 0x05:
                if (!FormatOk(r)) return Head(r, 0x040A).Done();
                if (r.Op == 4) return Head(r, 0).Done();
                j = Printing.Create(r, from.Address.ToString());
                if (r.Op == 2)
                {
                    if (!SaveData(j, body)) { Printing.End(j, 8, "aborted-by-system"); return Head(r, 0x0400).Done(); }
                    Printing.Enqueue(j);
                }
                w = Head(r, 0); JobAttrs(w, j, host); return w.Done();
            case 0x06:
                j = Printing.Find(JobId(r));
                if (j == null) return Head(r, 0x0406).Done();
                if (!FormatOk(r)) return Head(r, 0x040A).Done();
                if (j.File != null || j.Ended)
                {
                    byte[] one = new byte[1];
                    if (body.Read(one, 0, 1) > 0) return Head(r, 0x0509).Done();   // one document per job
                }
                else if (SaveData(j, body)) Printing.Enqueue(j);
                else Printing.End(j, 8, "aborted-by-system");
                w = Head(r, 0); JobAttrs(w, j, host); return w.Done();
            case 0x08:
                j = Printing.Find(JobId(r));
                if (j == null) return Head(r, 0x0406).Done();
                if (j.Ended) return Head(r, 0x0404).Done();
                Printing.CancelJob(j);
                return Head(r, 0).Done();
            case 0x39: case 0x3C: return Head(r, 0).Done();
            case 0x3B:
                j = Printing.Find(JobId(r));
                if (j == null) return Head(r, 0x0406).Done();
                w = Head(r, 0); JobAttrs(w, j, host); return w.Done();
            case 0x09:
                j = Printing.Find(JobId(r));
                if (j == null) return Head(r, 0x0406).Done();
                w = Head(r, 0); Filter(w, r, "job-template", "job-description"); JobAttrs(w, j, host); return w.Done();
            case 0x0A:
                w = Head(r, 0);
                w.Only = r.Requested() ?? new HashSet<string>(new string[] { "job-id", "job-uri" });
                if (w.Only.Contains("all")) w.Only = null;
                int limit = r.Int("limit", 100);
                foreach (Job x in Printing.List(r.Str("which-jobs") == "completed")) { if (limit-- <= 0) break; JobAttrs(w, x, host); }
                return w.Done();
            case 0x0B:
                w = Head(r, 0); w.B(4);
                HashSet<string> q = r.Requested();
                bool db = q != null && q.Contains("media-col-database");
                Filter(w, r, "printer-description", "job-template");
                PrinterAttrs(w, host, db);
                return w.Done();
        }
        return Head(r, 0x0501).Done();
    }
    static void Filter(IppWriter w, IppRequest r, params string[] groups)
    {
        HashSet<string> q = r.Requested();
        if (q == null || q.Contains("all")) return;
        foreach (string g in groups) if (q.Contains(g)) return;
        w.Only = q;
    }
    static void PrinterAttrs(IppWriter w, string host, bool db)
    {
        string uri = "ipp://" + host + "/ipp/print";
        Media[] a4 = { Media.All[0] };
        w.Str(0x45, "printer-uri-supported", uri); w.Kw("uri-security-supported", "none"); w.Kw("uri-authentication-supported", "none");
        w.Str(0x42, "printer-name", Config.Plain(Config.DisplayName, '_')); w.Str(0x41, "printer-info", Config.DisplayName);
        w.Str(0x41, "printer-dns-sd-name", Config.DisplayName);
        w.Str(0x41, "printer-make-and-model", Config.DisplayName); w.Str(0x41, "printer-location", "");
        w.Str(0x41, "printer-device-id", "MFG:WifiPrint;MDL:" + Config.DisplayName.Replace(';', ' ').Replace(':', ' ') + ";CMD:PWGRaster,JPEG;");
        w.Str(0x45, "printer-uuid", "urn:uuid:" + Config.Uuid);
        w.Str(0x45, "printer-more-info", "http://" + host + "/"); w.Str(0x45, "printer-supply-info-uri", "http://" + host + "/");
        w.Str(0x41, "printer-organization", ""); w.Str(0x41, "printer-organizational-unit", ""); w.Str(0x45, "printer-geo-location", "geo:0,0");
        w.Enum("printer-state", Printing.Busy ? 4 : 3); w.Kw("printer-state-reasons", "none");
        w.Bool("printer-is-accepting-jobs", true); w.Integer("queued-job-count", Printing.Waiting);
        w.Integer("printer-up-time", Up(DateTime.Now)); w.Date("printer-current-time", DateTime.Now);
        w.Integer("printer-state-change-time", 1); w.Date("printer-state-change-date-time", started);
        w.Integer("printer-config-change-time", 1); w.Date("printer-config-change-date-time", started);
        w.Kw("ipp-versions-supported", "1.1", "2.0"); w.Kw("ipp-features-supported", "ipp-everywhere");
        w.Enum("operations-supported", Ops);
        w.Str(0x47, "charset-configured", "utf-8"); w.Str(0x47, "charset-supported", "utf-8");
        w.Str(0x48, "natural-language-configured", "en"); w.Str(0x48, "generated-natural-language-supported", "en");
        w.Str(0x49, "document-format-default", "image/pwg-raster"); w.Str(0x49, "document-format-preferred", "image/pwg-raster");
        w.Str(0x49, "document-format-supported", "image/pwg-raster", "image/jpeg", "application/octet-stream");
        w.Kw("compression-supported", "none"); w.Kw("pdl-override-supported", "attempted");
        w.Bool("multiple-document-jobs-supported", false); w.Integer("multiple-operation-time-out", 120);
        w.Kw("multiple-operation-time-out-action", "abort-job"); w.Kw("which-jobs-supported", "completed", "not-completed");
        w.Bool("job-ids-supported", true); w.Bool("preferred-attributes-supported", false); w.Kw("identify-actions-default", "display");
        w.Kw("identify-actions-supported", "display");
        w.Kw("job-creation-attributes-supported", "copies", "media", "media-col", "orientation-requested", "print-color-mode", "print-quality", "printer-resolution", "sides", "output-bin");
        w.Integer("copies-default", 1); w.Range("copies-supported", 1, 99);
        w.Kw("media-default", Media.All[0].Name); w.Kw("media-supported", Media.Names); w.Kw("media-ready", Media.All[0].Name);
        w.MediaCols("media-col-default", a4); w.MediaCols("media-col-ready", a4); w.MediaSizes("media-size-supported", Media.All);
        w.Kw("media-col-supported", "media-size", "media-top-margin", "media-bottom-margin", "media-left-margin", "media-right-margin", "media-source", "media-type");
        w.Integer("media-top-margin-supported", Media.Margin); w.Integer("media-bottom-margin-supported", Media.Margin);
        w.Integer("media-left-margin-supported", Media.Margin); w.Integer("media-right-margin-supported", Media.Margin);
        w.Kw("media-source-supported", "auto"); w.Kw("media-type-supported", "stationery");
        if (db) w.MediaCols("media-col-database", Media.All);
        w.Enum("orientation-requested-default", 3); w.Enum("orientation-requested-supported", 3, 4);
        w.Kw("sides-default", "one-sided"); w.Kw("sides-supported", "one-sided");
        w.Kw("output-bin-default", "face-down"); w.Kw("output-bin-supported", "face-down");
        w.Bool("color-supported", false); w.Kw("print-color-mode-default", "monochrome"); w.Kw("print-color-mode-supported", "monochrome", "auto");
        w.Enum("print-quality-default", 4); w.Enum("print-quality-supported", 4);
        w.Kw("print-content-optimize-default", "auto"); w.Kw("print-content-optimize-supported", "auto");
        w.Kw("print-rendering-intent-default", "auto"); w.Kw("print-rendering-intent-supported", "auto");
        w.Enum("finishings-default", 3); w.Enum("finishings-supported", 3);
        w.Kw("overrides-supported", "document-number", "pages");
        w.Bool("page-ranges-supported", false); w.Integer("pages-per-minute", 18);
        w.Res("printer-resolution-default", 600); w.Res("printer-resolution-supported", 600);
        w.Res("pwg-raster-document-resolution-supported", 600); w.Kw("pwg-raster-document-sheet-back", "normal");
        w.Kw("pwg-raster-document-type-supported", "sgray_8", "srgb_8");
        w.Kw("printer-kind", "document"); w.Kw("printer-get-attributes-supported", "document-format");
    }
}

// ---------- mDNS (automatic discovery) ----------
class Mdns
{
    static readonly IPAddress Group = IPAddress.Parse("224.0.0.251");
    static readonly string Host = Config.HostLabel + ".local", Type = "_ipp._tcp.local", Sub = "_print._sub._ipp._tcp.local", Meta = "_services._dns-sd._udp.local";
    static readonly string Inst = Config.DisplayName;
    public void Start() { Thread t = new Thread(Run); t.IsBackground = true; t.Start(); }
    static IPAddress LocalIp()
    {
        foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            IPInterfaceProperties p = n.GetIPProperties(); bool gw = false;
            foreach (GatewayIPAddressInformation g in p.GatewayAddresses) if (g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)) gw = true;
            if (gw) foreach (UnicastIPAddressInformation u in p.UnicastAddresses) if (u.Address.AddressFamily == AddressFamily.InterNetwork) return u.Address;
        }
        return null;
    }
    static void Lab(MemoryStream m, string s) { byte[] b = Encoding.UTF8.GetBytes(s); m.WriteByte((byte)b.Length); m.Write(b, 0, b.Length); }
    static byte[] Name(string n, bool inst)
    {
        MemoryStream m = new MemoryStream(); if (inst) Lab(m, Inst);
        foreach (string p in n.Split('.')) Lab(m, p);
        m.WriteByte(0); return m.ToArray();
    }
    static void S(MemoryStream m, int v) { m.WriteByte((byte)(v >> 8)); m.WriteByte((byte)v); }
    static void RR(MemoryStream m, byte[] name, int type, int cls, int ttl, byte[] data)
    { m.Write(name, 0, name.Length); S(m, type); S(m, cls); S(m, ttl >> 16); S(m, ttl); S(m, data.Length); m.Write(data, 0, data.Length); }
    static byte[] Packet(IPAddress ip, int id, byte[] question)
    {
        MemoryStream m = new MemoryStream(); bool legacy = question != null;
        int fl = legacy ? 1 : 0x8001, ttl = legacy ? 10 : 120;
        S(m, id); S(m, 0x8400); S(m, legacy ? 1 : 0); S(m, 6); S(m, 0); S(m, 0);
        if (legacy) m.Write(question, 0, question.Length);
        byte[] inst = Name(Type, true);
        RR(m, Name(Type, false), 12, 1, ttl, inst); RR(m, Name(Sub, false), 12, 1, ttl, inst);
        RR(m, Name(Meta, false), 12, 1, ttl, Name(Type, false));
        MemoryStream d = new MemoryStream(); S(d, 0); S(d, 0); S(d, Config.Port); byte[] h = Name(Host, false); d.Write(h, 0, h.Length);
        RR(m, inst, 33, fl, ttl, d.ToArray());
        d = new MemoryStream();
        foreach (string t in new string[] { "txtvers=1", "qtotal=1", "rp=ipp/print", "ty=" + Config.DisplayName, "product=(" + Config.DisplayName + ")", "note=",
            "pdl=image/pwg-raster,image/jpeg", "UUID=" + Config.Uuid, "Color=F", "Duplex=F", "kind=document", "PaperMax=legal-A4", "priority=50" }) Lab(d, t);
        RR(m, inst, 16, fl, ttl, d.ToArray());
        RR(m, h, 1, fl, ttl, ip.GetAddressBytes());
        return m.ToArray();
    }
    static string RdName(byte[] b, ref int o)
    {
        StringBuilder s = new StringBuilder(); int p = o, hops = 0; bool jumped = false;
        while (true)
        {
            int n = b[p++];
            if (n == 0) break;
            if ((n & 0xC0) == 0xC0) { int t = ((n & 63) << 8) | b[p++]; if (!jumped) o = p; jumped = true; p = t; if (++hops > 10) throw new InvalidDataException(); continue; }
            if (s.Length > 0) s.Append('.');
            s.Append(Encoding.UTF8.GetString(b, p, n)); p += n;
        }
        if (!jumped) o = p;
        return s.ToString();
    }
    void Run()
    {
        while (true)
        {
            try
            {
                IPAddress ip = LocalIp();
                if (ip == null) { Thread.Sleep(5000); continue; }
                using (Socket k = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    k.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    k.Bind(new IPEndPoint(IPAddress.Any, 5353));
                    k.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(Group, ip));
                    k.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, ip.GetAddressBytes());
                    k.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
                    Log.W("announcing on " + ip);
                    IPEndPoint all = new IPEndPoint(Group, 5353); DateTime next = DateTime.MinValue; byte[] buf = new byte[9000];
                    while (true)
                    {
                        if (DateTime.Now >= next)
                        {
                            if (!ip.Equals(LocalIp())) break;
                            k.SendTo(Packet(ip, 0, null), all); next = DateTime.Now.AddSeconds(50);
                        }
                        if (!k.Poll(2000000, SelectMode.SelectRead)) continue;
                        EndPoint from = new IPEndPoint(IPAddress.Any, 0); int n;
                        try { n = k.ReceiveFrom(buf, ref from); } catch (SocketException) { continue; }
                        try
                        {
                            if (n < 12 || (buf[2] & 0x80) != 0) continue;
                            int qd = (buf[4] << 8) | buf[5], o = 12; bool hit = false, uni = false;
                            for (int i = 0; i < qd && o < n; i++)
                            {
                                string q = RdName(buf, ref o).ToLowerInvariant(); if ((buf[o + 2] & 0x80) != 0) uni = true; o += 4;
                                if (q == Type || q == Sub || q == Meta || q == Host || q == (Inst + "." + Type).ToLowerInvariant()) hit = true;
                            }
                            if (!hit) continue;
                            IPEndPoint f = (IPEndPoint)from;
                            if (f.Port != 5353)
                            {
                                if (qd == 1) { byte[] qs = new byte[o - 12]; Buffer.BlockCopy(buf, 12, qs, 0, qs.Length); k.SendTo(Packet(ip, (buf[0] << 8) | buf[1], qs), f); }
                            }
                            else { if (uni) k.SendTo(Packet(ip, 0, null), f); k.SendTo(Packet(ip, 0, null), all); }
                        }
                        catch (IndexOutOfRangeException) { }
                        catch (InvalidDataException) { }
                        catch (ArgumentException) { }
                    }
                }
            }
            catch (Exception e) { Log.W("discovery: " + e.Message); }
            Thread.Sleep(10000);
        }
    }
}

class Program : ServiceBase
{
    Server s;
    public Program() { ServiceName = "WifiPrint"; }
    void Go() { Printing.Start(); s = new Server(); s.Start(); Archive.StartCleaner(); if (Config.Bind == "+") new Mdns().Start(); }
    protected override void OnStart(string[] args) { try { Go(); } catch (Exception e) { Log.W("start failed: " + e); throw; } }
    protected override void OnStop() { if (s != null) s.Stop(); Log.W("stopped"); }
    static void Main(string[] args)
    {
        bool console = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--console") console = true;
            else if (args[i] == "--port") Config.Port = int.Parse(args[++i]);
            else if (args[i] == "--bind") Config.Bind = args[++i];
            else if (args[i] == "--printer") Config.PrinterMatch = args[++i];
            else if (args[i] == "--name") Config.Shown = args[++i];
            else if (args[i] == "--archive") Config.ArchiveDir = args[++i];
            else if (args[i] == "--png") Config.PngDir = args[++i];
        }
        if (!console) { ServiceBase.Run(new Program()); return; }
        new Program().Go(); Thread.Sleep(Timeout.Infinite);
    }
}
