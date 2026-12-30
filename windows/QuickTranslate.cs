using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

static class Program
{
    public const string AppName = "Quick Translate";

    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);

    [STAThread]
    static void Main(string[] args)
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QuickTranslate");
        for (int i = 0; i + 1 < args.Length; i++)
            if (args[i] == "--data") dir = Path.GetFullPath(args[i + 1]);

        bool created;
        string mutexName = "QuickTranslate_" + dir.ToLowerInvariant().GetHashCode().ToString("x");
        using (var mutex = new Mutex(true, mutexName, out created))
        {
            if (!created)
            {
                IntPtr h = FindWindow(null, AppName);
                if (h != IntPtr.Zero) { ShowWindow(h, 9); SetForegroundWindow(h); }
                return;
            }
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)(3072 | 12288);
            SetProcessDPIAware();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Crash(dir, e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Crash(dir, e.ExceptionObject as Exception);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(new Store(dir)));
        }
    }

    static void Crash(string dir, Exception e)
    {
        string text = DateTime.Now.ToString("s") + " " + e + Environment.NewLine;
        try { Directory.CreateDirectory(dir); File.AppendAllText(Path.Combine(dir, "error.log"), text); } catch { }
        MessageBox.Show(e == null ? "Unknown error" : e.Message, AppName + " error", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}

class Config
{
    public const string DefaultPrompt =
        "You are a translator. Translate the user's message into {to}. Keep the meaning, tone, slang, " +
        "emoji and formatting (Discord markdown, mentions, links, code), and make it read like a natural " +
        "chat message. Output only the translation, with no notes or quotes.";

    public string BaseUrl = "https://openrouter.ai/api/v1";
    public string ApiKey = "";
    public string Model = "anthropic/claude-sonnet-5.5";
    public string Mine = "Korean";
    public string Theirs = "Chinese";
    public string Prompt = DefaultPrompt;
    public bool AutoPaste = true;
    public bool AutoCopy = true;
    public bool BackCheck = true;
    public bool KeepLog = true;
    public bool OnTop = true;
    public int X = int.MinValue, Y = int.MinValue, Width = 0;

    public Config Clone() { return (Config)MemberwiseClone(); }

    public string FillPrompt(string to)
    {
        return Prompt.Replace("{to}", to).Replace("{mine}", Mine).Replace("{theirs}", Theirs);
    }

    public bool IsOpenRouter
    {
        get
        {
            Uri u;
            return Uri.TryCreate(BaseUrl, UriKind.Absolute, out u) && u.Host == "openrouter.ai";
        }
    }
}

class LogEntry
{
    public string Id, Input, Output, Back, To, Model;
    public long At;
}

class Store
{
    public const int LogMax = 1000;
    public readonly string Dir;
    public event EventHandler LogChanged;
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

    public Store(string dir) { Dir = dir; }
    string CfgPath { get { return Path.Combine(Dir, "config.json"); } }
    string LogPath { get { return Path.Combine(Dir, "log.json"); } }
    public bool HasConfig { get { return File.Exists(CfgPath); } }

    static string Str(Dictionary<string, object> d, string k, string def)
    {
        object v;
        return d.TryGetValue(k, out v) && v is string ? (string)v : def;
    }
    static bool Bool(Dictionary<string, object> d, string k, bool def)
    {
        object v;
        return d.TryGetValue(k, out v) && v is bool ? (bool)v : def;
    }
    static int Int(Dictionary<string, object> d, string k, int def)
    {
        object v;
        if (!d.TryGetValue(k, out v) || v == null) return def;
        try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); } catch { return def; }
    }

    public Config LoadConfig()
    {
        var c = new Config();
        Dictionary<string, object> d = null;
        try { d = Json.DeserializeObject(File.ReadAllText(CfgPath, Encoding.UTF8)) as Dictionary<string, object>; }
        catch { }
        if (d == null) return c;
        c.BaseUrl = Str(d, "baseUrl", c.BaseUrl);
        c.Model = Str(d, "model", c.Model);
        c.Mine = Str(d, "mine", c.Mine);
        c.Theirs = Str(d, "theirs", c.Theirs);
        c.Prompt = Str(d, "prompt", c.Prompt);
        if (!c.Prompt.Contains("{to}")) c.Prompt = Config.DefaultPrompt;
        c.AutoPaste = Bool(d, "autoPaste", c.AutoPaste);
        c.AutoCopy = Bool(d, "autoCopy", c.AutoCopy);
        c.BackCheck = Bool(d, "backCheck", c.BackCheck);
        c.KeepLog = Bool(d, "keepLog", c.KeepLog);
        c.OnTop = Bool(d, "onTop", c.OnTop);
        c.X = Int(d, "x", c.X);
        c.Y = Int(d, "y", c.Y);
        c.Width = Int(d, "width", c.Width);
        string prot = Str(d, "apiKeyProtected", "");
        if (prot.Length > 0)
        {
            try
            {
                c.ApiKey = Encoding.UTF8.GetString(ProtectedData.Unprotect(
                    Convert.FromBase64String(prot), null, DataProtectionScope.CurrentUser));
            }
            catch { }
        }
        else c.ApiKey = Str(d, "apiKey", "");
        return c;
    }

    public void SaveConfig(Config c)
    {
        var d = new Dictionary<string, object>();
        d["baseUrl"] = c.BaseUrl;
        d["apiKeyProtected"] = c.ApiKey.Length == 0 ? "" : Convert.ToBase64String(ProtectedData.Protect(
            Encoding.UTF8.GetBytes(c.ApiKey), null, DataProtectionScope.CurrentUser));
        d["model"] = c.Model;
        d["mine"] = c.Mine;
        d["theirs"] = c.Theirs;
        d["prompt"] = c.Prompt;
        d["autoPaste"] = c.AutoPaste;
        d["autoCopy"] = c.AutoCopy;
        d["backCheck"] = c.BackCheck;
        d["keepLog"] = c.KeepLog;
        d["onTop"] = c.OnTop;
        d["x"] = c.X;
        d["y"] = c.Y;
        d["width"] = c.Width;
        Write(CfgPath, Json.Serialize(d));
    }

    void Write(string path, string text)
    {
        Directory.CreateDirectory(Dir);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        if (File.Exists(path)) File.Replace(tmp, path, null);
        else File.Move(tmp, path);
    }

    public List<LogEntry> ReadLog()
    {
        var list = new List<LogEntry>();
        object[] arr = null;
        try { arr = Json.DeserializeObject(File.ReadAllText(LogPath, Encoding.UTF8)) as object[]; }
        catch { }
        if (arr == null) return list;
        foreach (var o in arr)
        {
            var d = o as Dictionary<string, object>;
            if (d == null) continue;
            object at;
            list.Add(new LogEntry
            {
                Id = Str(d, "id", ""),
                Input = Str(d, "input", ""),
                Output = Str(d, "output", ""),
                Back = Str(d, "back", ""),
                To = Str(d, "to", ""),
                Model = Str(d, "model", ""),
                At = d.TryGetValue("at", out at) && at != null ? Convert.ToInt64(at, CultureInfo.InvariantCulture) : 0,
            });
        }
        return list;
    }

    void WriteLog(List<LogEntry> log)
    {
        var arr = log.Select(e =>
        {
            var d = new Dictionary<string, object>();
            d["id"] = e.Id;
            d["at"] = e.At;
            d["input"] = e.Input;
            d["output"] = e.Output;
            if (!string.IsNullOrEmpty(e.Back)) d["back"] = e.Back;
            d["to"] = e.To;
            d["model"] = e.Model;
            return d;
        }).ToArray();
        Write(LogPath, Json.Serialize(arr));
        if (LogChanged != null) LogChanged(this, EventArgs.Empty);
    }

    public string AddLog(string input, string output, string to, string model)
    {
        var log = ReadLog();
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string id = now.ToString(CultureInfo.InvariantCulture) + Guid.NewGuid().ToString("N").Substring(0, 4);
        log.Insert(0, new LogEntry { Id = id, At = now, Input = input, Output = output, To = to, Model = model });
        if (log.Count > LogMax) log.RemoveRange(LogMax, log.Count - LogMax);
        WriteLog(log);
        return id;
    }

    public void SetLogBack(string id, string back)
    {
        var log = ReadLog();
        var e = log.FirstOrDefault(x => x.Id == id);
        if (e == null) return;
        e.Back = back;
        WriteLog(log);
    }

    public void ClearLog()
    {
        try { File.Delete(LogPath); } catch { }
        if (LogChanged != null) LogChanged(this, EventArgs.Empty);
    }
}

static class Lang
{
    static readonly KeyValuePair<string, Regex>[] Scripts =
    {
        Pair("hangul", @"[ᄀ-ᇿ㄰-㆏ꥠ-꥿가-퟿]"),
        Pair("han", @"[⺀-⿟々〇〡-〩〸-〻㐀-䶿一-鿿豈-﫿]"),
        Pair("cyrillic", @"[Ѐ-ԯ]"),
        Pair("arabic", @"[؀-ۿݐ-ݿࢠ-ࣿﭐ-﷿ﹰ-﻿]"),
        Pair("hebrew", @"[֐-׿]"),
        Pair("thai", @"[฀-๿]"),
        Pair("greek", @"[Ͱ-Ͽἀ-῿]"),
        Pair("devanagari", @"[ऀ-ॿ]"),
    };
    static readonly Regex Kana = new Regex(@"[぀-ヿㇰ-ㇿｦ-ﾝ]");

    static readonly KeyValuePair<string, Regex>[] LangScript =
    {
        Pair("hangul", "korean|한국"),
        Pair("kana", "japanese|日本"),
        Pair("han", "chinese|mandarin|cantonese|中文|汉语|漢語"),
        Pair("cyrillic", "russian|ukrainian|belarusian|bulgarian|serbian|kazakh"),
        Pair("arabic", "arabic|persian|farsi|urdu"),
        Pair("hebrew", "hebrew"),
        Pair("thai", "thai"),
        Pair("greek", "greek"),
        Pair("devanagari", "hindi|marathi|nepali"),
    };

    static KeyValuePair<string, Regex> Pair(string k, string re)
    {
        return new KeyValuePair<string, Regex>(k, new Regex(re, RegexOptions.IgnoreCase));
    }

    static string ScriptOfLanguage(string name)
    {
        foreach (var p in LangScript) if (p.Value.IsMatch(name)) return p.Key;
        return null;
    }

    static string ScriptOfText(string text)
    {
        if (Kana.IsMatch(text)) return "kana";
        var counts = new Dictionary<string, int>();
        foreach (char ch in text)
        {
            string s = ch.ToString();
            foreach (var p in Scripts)
            {
                if (!p.Value.IsMatch(s)) continue;
                int n;
                counts.TryGetValue(p.Key, out n);
                counts[p.Key] = n + 1;
                break;
            }
        }
        return counts.Count == 0 ? null : counts.OrderByDescending(kv => kv.Value).First().Key;
    }

    public static string Direction(Config cfg, string text)
    {
        string mine = ScriptOfLanguage(cfg.Mine);
        if (mine != null) return ScriptOfText(text) == mine ? "out" : "in";
        string theirs = ScriptOfLanguage(cfg.Theirs);
        if (theirs != null) return ScriptOfText(text) == theirs ? "in" : "out";
        return null;
    }
}

class ApiException : Exception
{
    public readonly int Status;
    public ApiException(int status, string msg) : base(msg) { Status = status; }
}

static class Llm
{
    static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

    static object Get(object o, params object[] path)
    {
        foreach (var k in path)
        {
            if (o == null) return null;
            if (k is string)
            {
                var d = o as Dictionary<string, object>;
                object v = null;
                if (d == null || !d.TryGetValue((string)k, out v)) return null;
                o = v;
            }
            else
            {
                var a = o as object[];
                int i = (int)k;
                if (a == null || i >= a.Length) return null;
                o = a[i];
            }
        }
        return o;
    }

    static string ErrorMessage(object j)
    {
        object e = Get(j, "error");
        if (e is string) return (string)e;
        object m = Get(e, "message") ?? Get(j, "message");
        if (m is string) return (string)m;
        return e != null ? Json.Serialize(e) : null;
    }

    public static async Task<string> Translate(Config cfg, string system, string text, CancellationToken ct, Action<string> onText)
    {
        string baseUrl = cfg.BaseUrl.TrimEnd('/');
        var body = new Dictionary<string, object>
        {
            { "model", cfg.Model },
            { "stream", true },
            { "messages", new object[]
                {
                    new Dictionary<string, object> { { "role", "system" }, { "content", system } },
                    new Dictionary<string, object> { { "role", "user" }, { "content", text } },
                }
            },
        };
        var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/chat/completions");
        req.Content = new StringContent(Json.Serialize(body), Encoding.UTF8, "application/json");
        if (cfg.ApiKey.Length > 0) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.ApiKey);
        if (cfg.IsOpenRouter) req.Headers.TryAddWithoutValidation("X-Title", Program.AppName);

        using (var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
        using (ct.Register(() => res.Dispose()))
        {
            if (!res.IsSuccessStatusCode)
            {
                string msg = (int)res.StatusCode + " " + res.ReasonPhrase;
                try
                {
                    string m = ErrorMessage(Json.DeserializeObject(await res.Content.ReadAsStringAsync()));
                    if (!string.IsNullOrEmpty(m)) msg = m;
                }
                catch { }
                throw new ApiException((int)res.StatusCode, msg);
            }

            var ctype = res.Content.Headers.ContentType;
            if (ctype == null || ctype.MediaType != "text/event-stream")
            {
                object j = Json.DeserializeObject(await res.Content.ReadAsStringAsync());
                string all = Get(j, "choices", 0, "message", "content") as string ?? "";
                onText(all);
                return all;
            }

            var sb = new StringBuilder();
            using (var reader = new StreamReader(await res.Content.ReadAsStreamAsync(), Encoding.UTF8))
            {
                string line;
                while ((line = await reader.ReadLineAsync()) != null)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!line.StartsWith("data:")) continue;
                    string data = line.Substring(5).Trim();
                    if (data.Length == 0) continue;
                    if (data == "[DONE]") break;
                    object j;
                    try { j = Json.DeserializeObject(data); } catch { continue; }
                    if (Get(j, "error") != null) throw new ApiException(0, ErrorMessage(j));
                    string piece = Get(j, "choices", 0, "delta", "content") as string;
                    if (string.IsNullOrEmpty(piece)) continue;
                    sb.Append(piece);
                    onText(sb.ToString());
                }
            }
            ct.ThrowIfCancellationRequested();
            return sb.ToString();
        }
    }
}

static class Dpi
{
    public static readonly float K = GetK();
    static float GetK() { using (var g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f; }
    public static int S(int px) { return (int)Math.Round(px * K); }
    public static Padding P(int all) { return new Padding(S(all)); }
    public static Padding P(int l, int t, int r, int b) { return new Padding(S(l), S(t), S(r), S(b)); }
}


class Theme
{
    public bool Dark;
    public Color Bg, Field, Sunk, Text, Muted, Line, LineStrong, Accent, Err;

    static int Reg(string key, string name, int def)
    {
        try
        {
            object v = Registry.GetValue(@"HKEY_CURRENT_USER\" + key, name, null);
            return v is int ? (int)v : def;
        }
        catch { return def; }
    }

    public static bool SystemDark
    {
        get { return Reg(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 1) == 0; }
    }

    public static Theme Current()
    {
        var t = new Theme();
        t.Dark = Reg(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) == 0;
        int abgr = Reg(@"Software\Microsoft\Windows\DWM", "AccentColor", unchecked((int)0xFFD47800));
        t.Accent = Color.FromArgb(abgr & 0xFF, (abgr >> 8) & 0xFF, (abgr >> 16) & 0xFF);
        if (t.Dark)
        {
            t.Bg = Color.FromArgb(0x20, 0x20, 0x20);
            t.Field = Color.FromArgb(0x2B, 0x2B, 0x2B);
            t.Sunk = Color.FromArgb(0x26, 0x26, 0x26);
            t.Text = Color.FromArgb(0xF2, 0xF2, 0xF2);
            t.Muted = Color.FromArgb(0x9E, 0x9E, 0x9E);
            t.Line = Color.FromArgb(0x45, 0x45, 0x45);
            t.LineStrong = Color.FromArgb(0x60, 0x60, 0x60);
            t.Err = Color.FromArgb(0xFF, 0x84, 0x8B);
        }
        else
        {
            t.Bg = Color.FromArgb(0xF7, 0xF7, 0xF7);
            t.Field = Color.White;
            t.Sunk = Color.FromArgb(0xF0, 0xF0, 0xF0);
            t.Text = Color.FromArgb(0x1B, 0x1B, 0x1B);
            t.Muted = Color.FromArgb(0x6B, 0x6B, 0x6B);
            t.Line = Color.FromArgb(0xD1, 0xD1, 0xD1);
            t.LineStrong = Color.FromArgb(0xA0, 0xA0, 0xA0);
            t.Err = Color.FromArgb(0xD7, 0x00, 0x22);
        }
        return t;
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public void TitleBar(Form f)
    {
        int on = Dark ? 1 : 0;
        DwmSetWindowAttribute(f.Handle, 20, ref on, 4);
    }

    public void Paint(Control root)
    {
        root.BackColor = Bg;
        root.ForeColor = Text;
        foreach (Control c in root.Controls)
        {
            if (c is TextBoxBase)
            {
                c.BackColor = Field;
                c.ForeColor = Text;
                var tb = c as TextBox;
                if (tb != null)
                {
                    if (tb.IsHandleCreated) InnerMargins(tb);
                    else tb.HandleCreated += delegate { InnerMargins(tb); };
                }
            }
            else if (c is Button)
            {
                var b = (Button)c;
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderColor = LineStrong;
                b.BackColor = Field;
                b.ForeColor = Text;
            }
            else if (c is LinkLabel) { ((LinkLabel)c).LinkColor = Text; ((LinkLabel)c).ActiveLinkColor = Text; }
            else if (c is CheckBox) { ((CheckBox)c).FlatStyle = Dark ? FlatStyle.Flat : FlatStyle.Standard; c.ForeColor = Text; }
            Paint(c);
            if (c is TextBoxBase) c.BackColor = Field;
            if (c.Tag as string == "muted") c.ForeColor = Muted;
        }
    }

    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

    static void InnerMargins(TextBox tb)
    {
        int m = Dpi.S(5);
        SendMessage(tb.Handle, 0xD3, (IntPtr)3, (IntPtr)(m | (m << 16)));
    }

    public static Icon AppIcon(bool forDarkBackground)
    {
        string name = forDarkBackground ? "icon-light.ico" : "icon-dark.ico";
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            return s == null ? null : new Icon(s);
    }
}

class Edit : TextBox
{
    public string Cue = "";
    public Color CueColor = Color.Gray;
    public event EventHandler Pasted;

    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

    public int LineCount { get { return Math.Max(1, SendMessage(Handle, 0xBA, IntPtr.Zero, IntPtr.Zero).ToInt32()); } }

    public void ScrollTop() { SendMessage(Handle, 0x115, (IntPtr)6, IntPtr.Zero); }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == 0x302 && Pasted != null) Pasted(this, EventArgs.Empty);
        if (m.Msg == 0x0F && TextLength == 0 && Cue.Length > 0)
            using (var g = CreateGraphics())
                TextRenderer.DrawText(g, Cue, Font, new Rectangle(1, 0, ClientSize.Width - 1, ClientSize.Height),
                    CueColor, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPadding |
                    TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
}

class Box : Panel
{
    public readonly Edit Edit;
    public Color Line, Accent;
    readonly int padX, padY, maxLines;

    public Box(Edit edit, int padX, int padY, int maxLines)
    {
        Edit = edit;
        this.padX = padX;
        this.padY = padY;
        this.maxLines = maxLines;
        edit.BorderStyle = BorderStyle.None;
        edit.Multiline = true;
        edit.WordWrap = true;
        edit.ScrollBars = ScrollBars.None;
        Controls.Add(edit);
        edit.GotFocus += delegate { Invalidate(); };
        edit.LostFocus += delegate { Invalidate(); };
        Click += delegate { edit.Focus(); };
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
    }

    public new Color BackColor
    {
        get { return base.BackColor; }
        set { base.BackColor = value; Edit.BackColor = value; }
    }

    public int Fit(int width)
    {
        int lineH = Edit.Font.Height;
        int innerW = width - 2 * padX;
        Edit.SetBounds(padX, padY, innerW, Edit.Height);
        int lines = Edit.LineCount;
        bool scroll = lines > maxLines;
        if (Edit.ScrollBars != (scroll ? ScrollBars.Vertical : ScrollBars.None))
        {
            Edit.ScrollBars = scroll ? ScrollBars.Vertical : ScrollBars.None;
            lines = Edit.LineCount;
        }
        int h = Math.Min(lines, maxLines) * lineH;
        Edit.SetBounds(padX, padY, innerW, h);
        if (scroll) Edit.ScrollToCaret();
        else Edit.ScrollTop();
        return h + 2 * padY;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        bool focus = Edit.Focused;
        int w = focus ? 2 : 1;
        using (var p = new Pen(focus ? Accent : Line, w))
        {
            p.Alignment = System.Drawing.Drawing2D.PenAlignment.Inset;
            g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            if (w == 2) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }
    }
}

class BackLabel : Control
{
    public Color Line;
    public int Indent;
    public BackLabel()
    {
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
    }
    const TextFormatFlags Flags = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
    public int Fit(int width)
    {
        return TextRenderer.MeasureText(Text.Length == 0 ? " " : Text, Font, new Size(width - Indent, int.MaxValue), Flags).Height;
    }
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        using (var b = new SolidBrush(Line)) e.Graphics.FillRectangle(b, 0, 0, Math.Max(2, Indent / 5), Height);
        TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(Indent, 0, Width - Indent, Height), ForeColor, Flags);
    }
}

class MainForm : Form
{
    const int MaxAuto = 5000;
    const int IdOnTop = 0x1010, IdSettings = 0x1020, IdLog = 0x1030;

    readonly Store store;
    Config cfg;
    Theme theme;
    readonly Edit input = new Edit { Cue = "Paste, or type and press Enter", AcceptsReturn = true };
    readonly Edit output = new Edit { Cue = "Translation", ReadOnly = true, AcceptsReturn = true };
    readonly Box inBox, outBox;
    readonly BackLabel back = new BackLabel();
    readonly LinkLabel status = new LinkLabel { AutoSize = false, LinkBehavior = LinkBehavior.AlwaysUnderline };
    readonly ContextMenuStrip menu = new ContextMenuStrip();
    readonly ToolStripMenuItem onTopItem = new ToolStripMenuItem("Always on top");

    CancellationTokenSource ctl;
    string lastText = "";
    string lastTried = "";
    string lastClip = null;
    bool statusErr;
    SettingsForm settingsForm;
    LogForm logForm;
    static int S(int px) { return Dpi.S(px); }

    public MainForm(Store store)
    {
        this.store = store;
        cfg = store.LoadConfig();
        theme = Theme.Current();

        Text = Program.AppName;
        Font = new Font("Segoe UI", 9.75f);
        MaximizeBox = false;
        KeyPreview = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;

        var textFont = new Font("Microsoft YaHei UI", 10f);
        input.Font = textFont;
        output.Font = textFont;
        inBox = new Box(input, S(10), S(7), 8);
        outBox = new Box(output, S(10), S(7), 8);
        back.Font = new Font("Microsoft YaHei UI", 9f);
        back.Indent = S(10);
        back.Visible = false;
        status.Font = new Font("Segoe UI", 9f);
        status.Visible = false;
        status.LinkClicked += delegate { OpenSettings(); };
        Controls.AddRange(new Control[] { inBox, outBox, back, status });

        onTopItem.Click += delegate { SetOnTop(!cfg.OnTop); };
        menu.Items.Add(onTopItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Settings…", null, delegate { OpenSettings(); });
        menu.Items.Add("Translation log", null, delegate { OpenLog(); });
        ContextMenuStrip = menu;
        back.ContextMenuStrip = menu;

        input.TextChanged += delegate { Relayout(); };
        input.Pasted += delegate { BeginInvoke((Action)Translate); };
        input.KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.Enter && !e.Shift)
            {
                e.SuppressKeyPress = true;
                BeginInvoke((Action)Translate);
            }
        };
        input.KeyDown += SelectAllKey;
        output.KeyDown += SelectAllKey;
        output.Enter += delegate
        {
            string text = input.Text.Trim();
            if (text.Length > 0 && text != lastText) Translate();
        };

        int w = cfg.Width > 0 ? cfg.Width : S(380);
        ClientSize = new Size(w, S(100));
        var area = Screen.FromPoint(new Point(cfg.X, cfg.Y)).WorkingArea;
        if (cfg.X == int.MinValue || !area.Contains(cfg.X + 40, cfg.Y + 10))
        {
            area = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + area.Height / 3);
        }
        else Location = new Point(cfg.X, cfg.Y);
        TopMost = cfg.OnTop;
        onTopItem.Checked = cfg.OnTop;

        ApplyTheme();
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        var newest = store.ReadLog().FirstOrDefault();
        if (newest != null)
        {
            lastText = lastTried = newest.Input;
            input.Text = newest.Input;
            output.Text = newest.Output;
            if (newest.Back.Length > 0) { back.Text = newest.Back; back.Visible = true; }
        }
    }

    static void SelectAllKey(object sender, KeyEventArgs e)
    {
        if (e.Control && e.KeyCode == Keys.A) { ((TextBox)sender).SelectAll(); e.SuppressKeyPress = true; }
    }

    void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General || e.Category == UserPreferenceCategory.Color)
            BeginInvoke((Action)ApplyTheme);
    }

    void ApplyTheme()
    {
        theme = Theme.Current();
        BackColor = theme.Bg;
        foreach (var b in new[] { inBox, outBox }) { b.Line = theme.Line; b.Accent = theme.Accent; b.Invalidate(); }
        inBox.BackColor = theme.Field;
        outBox.BackColor = theme.Sunk;
        input.ForeColor = output.ForeColor = theme.Text;
        input.CueColor = output.CueColor = theme.Muted;
        back.BackColor = theme.Bg;
        back.ForeColor = theme.Muted;
        back.Line = theme.Line;
        back.Invalidate();
        status.BackColor = theme.Bg;
        status.ForeColor = statusErr ? theme.Err : theme.Muted;
        status.LinkColor = status.ActiveLinkColor = status.VisitedLinkColor = status.ForeColor;
        if (IsHandleCreated) theme.TitleBar(this);
        var icon = Theme.AppIcon(Theme.SystemDark);
        if (icon != null) Icon = icon;
        if (settingsForm != null) settingsForm.ApplyTheme(theme);
        if (logForm != null) logForm.ApplyTheme(theme);
    }

    [DllImport("user32.dll")] static extern IntPtr GetSystemMenu(IntPtr hWnd, bool revert);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string text);
    [DllImport("user32.dll")] static extern uint CheckMenuItem(IntPtr menu, uint id, uint check);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        theme.TitleBar(this);
        IntPtr m = GetSystemMenu(Handle, false);
        AppendMenu(m, 0x800, UIntPtr.Zero, null);
        AppendMenu(m, cfg.OnTop ? 8u : 0u, (UIntPtr)IdOnTop, "Always on top");
        AppendMenu(m, 0, (UIntPtr)IdSettings, "Settings…");
        AppendMenu(m, 0, (UIntPtr)IdLog, "Translation log");
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x112)
        {
            int id = m.WParam.ToInt32() & 0xFFF0;
            if (id == IdOnTop) { SetOnTop(!cfg.OnTop); return; }
            if (id == IdSettings) { OpenSettings(); return; }
            if (id == IdLog) { OpenLog(); return; }
        }
        base.WndProc(ref m);
    }

    void SetOnTop(bool on)
    {
        cfg.OnTop = on;
        TopMost = on;
        onTopItem.Checked = on;
        CheckMenuItem(GetSystemMenu(Handle, false), IdOnTop, on ? 8u : 0u);
        SaveConfig();
    }

    void SaveConfig()
    {
        try { store.SaveConfig(cfg); }
        catch (Exception ex)
        {
            try { File.AppendAllText(Path.Combine(store.Dir, "error.log"), DateTime.Now.ToString("s") + " save: " + ex + Environment.NewLine); } catch { }
            if (!IsDisposed) SetStatus("Couldn't save settings: " + ex.Message, true);
        }
    }

    void OpenSettings()
    {
        if (settingsForm == null || settingsForm.IsDisposed)
        {
            settingsForm = new SettingsForm(cfg, theme, saved =>
            {
                saved.OnTop = cfg.OnTop;
                saved.X = cfg.X; saved.Y = cfg.Y; saved.Width = cfg.Width;
                cfg = saved;
                SaveConfig();
                if (statusErr) SetStatus("");
            }, OpenLog);
            settingsForm.Show(this);
        }
        settingsForm.Activate();
    }

    void OpenLog()
    {
        if (logForm == null || logForm.IsDisposed)
        {
            logForm = new LogForm(store, theme);
            logForm.Show(this);
        }
        logForm.Activate();
    }

    void Relayout()
    {
        int pad = S(12), gap = S(8);
        int w = ClientSize.Width - 2 * pad;
        int y = pad;
        int h = inBox.Fit(w);
        inBox.SetBounds(pad, y, w, h);
        y += h + gap;
        h = outBox.Fit(w);
        outBox.SetBounds(pad, y, w, h);
        y += h;
        if (back.Visible)
        {
            h = back.Fit(w);
            back.SetBounds(pad, y + gap, w, h);
            y += gap + h;
        }
        if (status.Visible)
        {
            h = TextRenderer.MeasureText(status.Text, status.Font, new Size(w - S(22), int.MaxValue), TextFormatFlags.WordBreak).Height;
            status.SetBounds(pad + S(11), y + gap, w - S(22), h);
            y += gap + h;
        }
        y += pad;
        var size = SizeFromClientSize(new Size(ClientSize.Width, y));
        MinimumSize = new Size(S(260), size.Height);
        MaximumSize = new Size(10000, size.Height);
        if (ClientSize.Height != y) ClientSize = new Size(ClientSize.Width, y);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (inBox != null && WindowState == FormWindowState.Normal) Relayout();
    }

    void SetOutput(string text) { output.Text = text; Relayout(); }

    void SetBack(string text, bool pending)
    {
        back.Visible = text.Length > 0 || pending;
        back.Text = text.Length > 0 ? text : "…";
        Relayout();
    }

    void SetStatus(string msg, bool err = false, bool settingsLink = false)
    {
        statusErr = err;
        msg = msg ?? "";
        string link = settingsLink ? "Open settings" : "";
        status.Text = msg + (link.Length > 0 ? " " + link : "");
        status.LinkArea = link.Length > 0 ? new LinkArea(msg.Length + 1, link.Length) : new LinkArea(0, 0);
        status.ForeColor = err ? theme.Err : theme.Muted;
        status.LinkColor = status.ActiveLinkColor = status.VisitedLinkColor = status.ForeColor;
        status.Visible = status.Text.Length > 0;
        Relayout();
    }

    static bool LooksSecretOrLink(string text) { return Regex.IsMatch(text, @"^[\x21-\x7e]+$"); }

    static string ReadClipboard()
    {
        for (int i = 0; i < 5; i++)
        {
            try { return Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
            catch (ExternalException) { Thread.Sleep(30); }
        }
        return "";
    }

    bool CopyText(string text)
    {
        try
        {
            Clipboard.SetDataObject(text, true, 10, 50);
            lastClip = text;
            return true;
        }
        catch { return false; }
    }

    [DllImport("user32.dll")] static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    bool IsOwnText(string clip)
    {
        uint pid;
        GetWindowThreadProcessId(GetClipboardOwner(), out pid);
        if (pid == System.Diagnostics.Process.GetCurrentProcess().Id) return true;
        clip = clip.Replace("\r\n", "\n");
        Func<string, bool> same = t => t.Replace("\r\n", "\n").Trim() == clip;
        return same(input.Text) || same(output.Text) || same(back.Text) || store.ReadLog().Take(50).Any(e => same(e.Output));
    }

    void CheckClipboard()
    {
        if (!cfg.AutoPaste) return;
        string clip = ReadClipboard().Trim();
        if (clip.Length == 0 || clip == lastClip) return;
        lastClip = clip;
        if (LooksSecretOrLink(clip) || clip.Length > MaxAuto) return;
        if (Lang.Direction(cfg, clip) == "out" || IsOwnText(clip)) return;
        string draft = input.Text.Trim();
        if (draft.Length > 0 && draft != lastTried) return;
        input.Text = clip;
        input.Focus();
        input.SelectAll();
        Translate();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Relayout();
        input.Focus();
        if (cfg.ApiKey.Length == 0 && cfg.IsOpenRouter) SetStatus("Add your API key first.", true, true);
        if (!store.HasConfig) OpenSettings();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        BeginInvoke((Action)CheckClipboard);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape) { WindowState = FormWindowState.Minimized; e.Handled = true; }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (WindowState == FormWindowState.Normal)
        {
            cfg.X = Left; cfg.Y = Top; cfg.Width = ClientSize.Width;
            SaveConfig();
        }
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }

    async void Translate()
    {
        string text = input.Text.Trim();
        if (text.Length == 0) return;
        lastText = lastTried = text;
        if (cfg.ApiKey.Length == 0 && cfg.IsOpenRouter) { SetStatus("Add your API key first.", true, true); return; }
        if (ctl != null) ctl.Cancel();
        var my = ctl = new CancellationTokenSource();
        Func<bool> live = () => ctl == my;
        var c = cfg;

        string dir = Lang.Direction(c, text);
        string to = dir == "out" ? c.Theirs : dir == "in" ? c.Mine
            : c.Mine + " (if it is already in " + c.Mine + ", translate it into " + c.Theirs + " instead)";
        bool checkBack = dir == "out" && c.BackCheck;

        SetOutput("");
        SetBack("", false);
        SetStatus("Translating…");
        try
        {
            string result = (await Llm.Translate(c, c.FillPrompt(to), text, my.Token, t => { if (live()) SetOutput(t); })).Trim();
            if (!live()) return;
            if (result.Length == 0) { SetStatus("The model returned nothing.", true); return; }
            SetOutput(result);
            string logId = null;
            if (c.KeepLog)
                try { logId = store.AddLog(text, result, dir == "out" ? c.Theirs : c.Mine, c.Model); } catch { }

            bool copied = false;
            if (c.AutoCopy && dir != "in")
            {
                copied = CopyText(result);
                if (!copied) SetStatus("Couldn't copy. Select the translation and press Ctrl+C.", true);
            }

            if (checkBack)
            {
                if (copied) SetStatus("Copied · checking…");
                SetBack("", true);
                try
                {
                    string b = (await Llm.Translate(c, c.FillPrompt(c.Mine), result, my.Token, t => { if (live()) SetBack(t, true); })).Trim();
                    if (!live()) return;
                    SetBack(b, false);
                    if (logId != null && b.Length > 0) try { store.SetLogBack(logId, b); } catch { }
                }
                catch
                {
                    if (my.IsCancellationRequested) return;
                    SetBack("", false);
                }
            }
            if (copied) SetStatus("Copied");
            else if (!c.AutoCopy || dir == "in") SetStatus("");
        }
        catch (Exception e)
        {
            if (my.IsCancellationRequested) return;
            lastText = "";
            var api = e as ApiException;
            bool auth = api != null && (api.Status == 401 || api.Status == 403);
            bool network = api == null && (e is HttpRequestException || e is WebException || e is IOException
                || e is TaskCanceledException || e is ObjectDisposedException);
            SetStatus(network ? "Can't reach the API." : e.Message, true, network || auth);
        }
    }
}

class SettingsForm : Form
{
    readonly TextBox baseUrl = new TextBox(), apiKey = new TextBox { UseSystemPasswordChar = true }, model = new TextBox();
    readonly TextBox mine = new TextBox(), theirs = new TextBox();
    readonly TextBox prompt = new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true, Height = Dpi.S(110) };
    readonly CheckBox autoPaste = new CheckBox { Text = "Translate the clipboard when I switch to this window", AutoSize = true };
    readonly CheckBox autoCopy = new CheckBox { Text = "Copy the translation when done", AutoSize = true };
    readonly CheckBox backCheck = new CheckBox { Text = "Translate my messages back so I can check them", AutoSize = true };
    readonly CheckBox keepLog = new CheckBox { Text = "Keep a translation log", AutoSize = true };
    readonly Label saved = new Label { AutoSize = true, Tag = "muted", Anchor = AnchorStyles.Left };

    public SettingsForm(Config cfg, Theme theme, Action<Config> onSave, Action openLog)
    {
        Text = "Quick Translate settings";
        Font = new Font("Segoe UI", 9.75f);
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Load += delegate
        {
            if (Owner == null) return;
            var area = Screen.FromControl(Owner).WorkingArea;
            int x = Owner.Left + (Owner.Width - Width) / 2, y = Owner.Top + (Owner.Height - Height) / 2;
            Location = new Point(Math.Max(area.Left, Math.Min(x, area.Right - Width)), Math.Max(area.Top, Math.Min(y, area.Bottom - Height)));
        };
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = Dpi.P(16);
        Icon = Theme.AppIcon(Theme.SystemDark);

        baseUrl.Text = cfg.BaseUrl;
        apiKey.Text = cfg.ApiKey;
        model.Text = cfg.Model;
        mine.Text = cfg.Mine;
        theirs.Text = cfg.Theirs;
        prompt.Text = cfg.Prompt.Replace("\r\n", "\n").Replace("\n", "\r\n");
        autoPaste.Checked = cfg.AutoPaste;
        autoCopy.Checked = cfg.AutoCopy;
        backCheck.Checked = cfg.BackCheck;
        keepLog.Checked = cfg.KeepLog;

        var t = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi.S(250)));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi.S(250)));
        Action<string, Control, int> field = (label, box, span) =>
        {
            var l = new Label { Text = label, AutoSize = true, Margin = Dpi.P(0, 6, 0, 3) };
            box.Dock = DockStyle.Fill;
            box.Margin = Dpi.P(0, 0, span == 2 ? 0 : 8, 6);
            var cell = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Fill, Margin = Dpi.P(0) };
            cell.Controls.Add(l);
            cell.Controls.Add(box);
            t.Controls.Add(cell);
            t.SetColumnSpan(cell, span);
        };
        field("API base URL", baseUrl, 2);
        field("API key", apiKey, 2);
        field("Model", model, 2);
        field("My language", mine, 1);
        field("Other language", theirs, 1);
        field("Prompt", prompt, 2);
        var hint = new Label { Text = "Use {to} for target language", AutoSize = true, Tag = "muted", Margin = Dpi.P(0, 0, 0, 10) };
        t.Controls.Add(hint);
        t.SetColumnSpan(hint, 2);
        foreach (var cb in new[] { autoPaste, autoCopy, backCheck, keepLog })
        {
            cb.Margin = Dpi.P(0, 2, 0, 2);
            t.Controls.Add(cb);
            t.SetColumnSpan(cb, 2);
        }

        var reset = new Button { Text = "Reset prompt", AutoSize = true };
        reset.Click += delegate { prompt.Text = Config.DefaultPrompt; };
        var log = new Button { Text = "Open log", AutoSize = true };
        log.Click += delegate { openLog(); };
        var save = new Button { Text = "Save", AutoSize = true };
        save.Click += delegate
        {
            var c = cfg.Clone();
            c.BaseUrl = baseUrl.Text.Trim().Length > 0 ? baseUrl.Text.Trim() : new Config().BaseUrl;
            c.ApiKey = apiKey.Text.Trim();
            c.Model = model.Text.Trim().Length > 0 ? model.Text.Trim() : new Config().Model;
            c.Mine = mine.Text.Trim().Length > 0 ? mine.Text.Trim() : "Korean";
            c.Theirs = theirs.Text.Trim().Length > 0 ? theirs.Text.Trim() : "Chinese";
            c.Prompt = prompt.Text.Contains("{to}") ? prompt.Text.Replace("\r\n", "\n").Trim() : Config.DefaultPrompt;
            c.AutoPaste = autoPaste.Checked;
            c.AutoCopy = autoCopy.Checked;
            c.BackCheck = backCheck.Checked;
            c.KeepLog = keepLog.Checked;
            onSave(c);
            cfg = c;
            prompt.Text = c.Prompt.Replace("\n", "\r\n");
            saved.Text = "Saved";
        };
        AcceptButton = save;
        var row = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = Dpi.P(0, 14, 0, 0), WrapContents = false };
        row.Controls.Add(reset);
        row.Controls.Add(log);
        var right = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Right, FlowDirection = FlowDirection.RightToLeft, Margin = Dpi.P(0, 14, 0, 0), WrapContents = false };
        right.Controls.Add(save);
        right.Controls.Add(saved);
        var bottom = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, Margin = Dpi.P(0) };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        bottom.Controls.Add(row);
        bottom.Controls.Add(right);
        t.Controls.Add(bottom);
        t.SetColumnSpan(bottom, 2);
        Controls.Add(t);

        foreach (Control c in new Control[] { baseUrl, apiKey, model, mine, theirs, prompt })
            c.TextChanged += delegate { saved.Text = ""; };
        foreach (var cb in new[] { autoPaste, autoCopy, backCheck, keepLog })
            cb.CheckedChanged += delegate { saved.Text = ""; };

        ApplyTheme(theme);
    }

    public void ApplyTheme(Theme theme)
    {
        theme.Paint(this);
        if (IsHandleCreated) theme.TitleBar(this);
        else HandleCreated += delegate { theme.TitleBar(this); };
    }
}

class LogForm : Form
{
    readonly Store store;
    readonly TextBox search = new TextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right };
    readonly Button clear = new Button { Text = "Clear log", AutoSize = true, Anchor = AnchorStyles.Right };
    readonly RichTextBox list = new RichTextBox { ReadOnly = true, BorderStyle = BorderStyle.None, Dock = DockStyle.Fill, DetectUrls = false };
    Theme theme;
    Font metaFont, textFont, backFont;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);

    public LogForm(Store store, Theme theme)
    {
        this.store = store;
        this.theme = theme;
        Text = "Translation log";
        Font = new Font("Segoe UI", 9.75f);
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(Dpi.S(640), Dpi.S(720));
        MinimumSize = new Size(Dpi.S(360), Dpi.S(300));
        Padding = Dpi.P(16, 12, 16, 12);
        Icon = Theme.AppIcon(Theme.SystemDark);
        metaFont = new Font("Segoe UI", 8.25f);
        textFont = new Font("Microsoft YaHei UI", 10f);
        backFont = new Font("Microsoft YaHei UI", 9f);

        var top = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Top, AutoSize = true, Margin = Dpi.P(0) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        search.Margin = Dpi.P(0, 0, 8, 0);
        top.Controls.Add(search);
        top.Controls.Add(clear);
        var spacer = new Panel { Dock = DockStyle.Top, Height = Dpi.S(10) };
        Controls.Add(list);
        Controls.Add(spacer);
        Controls.Add(top);

        search.HandleCreated += delegate { SendMessage(search.Handle, 0x1501, (IntPtr)1, "Search"); };
        search.TextChanged += delegate { Render(); };
        clear.Click += delegate
        {
            if (MessageBox.Show(this, "Delete every entry in the translation log?", "Clear log",
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK)
                store.ClearLog();
        };
        store.LogChanged += OnLogChanged;
        FormClosed += delegate { store.LogChanged -= OnLogChanged; };
        ApplyTheme(theme);
    }

    void OnLogChanged(object sender, EventArgs e)
    {
        if (IsHandleCreated) BeginInvoke((Action)Render);
    }

    public void ApplyTheme(Theme t)
    {
        theme = t;
        t.Paint(this);
        list.BackColor = t.Bg;
        if (IsHandleCreated) t.TitleBar(this);
        else HandleCreated += delegate { t.TitleBar(this); };
        Render();
    }

    void Add(string text, Font font, Color color, int indent = 0)
    {
        list.SelectionStart = list.TextLength;
        list.SelectionFont = font;
        list.SelectionColor = color;
        list.SelectionIndent = Dpi.S(indent);
        list.AppendText(text + "\n");
    }

    void Render()
    {
        var all = store.ReadLog();
        string q = search.Text.Trim();
        var shown = q.Length == 0 ? all : all.Where(e =>
            (e.Input + "\n" + e.Output + "\n" + e.Back).IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
        Text = all.Count > 0 ? "Translation log (" + all.Count + ")" : "Translation log";
        clear.Enabled = all.Count > 0;

        list.SuspendLayout();
        list.Clear();
        if (shown.Count == 0)
            Add(all.Count == 0 ? "No translations yet." : "Nothing matches.", textFont, theme.Muted);
        string timeFmt = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern;
        foreach (var e in shown)
        {
            var at = DateTimeOffset.FromUnixTimeMilliseconds(e.At).LocalDateTime;
            Add(at.ToString("MMM d, " + timeFmt) + (e.To.Length > 0 ? " · to " + e.To : ""), metaFont, theme.Muted);
            Add(e.Input, textFont, theme.Muted);
            Add(e.Output, textFont, theme.Text);
            if (e.Back.Length > 0) Add(e.Back, backFont, theme.Muted, 12);
            Add("", metaFont, theme.Muted);
        }
        list.SelectionStart = 0;
        list.ScrollToCaret();
        list.ResumeLayout();
    }
}
