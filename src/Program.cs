// Apex 設定チェンジャー
// videoconfig.txt / settings.cfg / profile.cfg の主要設定を1画面で編集する。
// 保存時: バックアップ → 読み取り専用を解除 → 書き込み → 読み取り専用を元に戻す（方針は選択可）
// C# 5 互換（Windows 標準の csc.exe でビルド可能）

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Apex 設定チェンジャー")]
[assembly: System.Reflection.AssemblyDescription("Apex Legends の設定ファイル（videoconfig.txt / settings.cfg / profile.cfg）を編集するツール")]
[assembly: System.Reflection.AssemblyProduct("Apex 設定チェンジャー")]
[assembly: System.Reflection.AssemblyCompany("ApexSettingChanger")]
[assembly: System.Reflection.AssemblyCopyright("Copyright (C) 2026")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.0.0.0")]
[assembly: System.Runtime.InteropServices.ComVisible(false)]

namespace ApexSettingChanger
{
    // ---------------------------------------------------------------
    // 設定ファイル（行単位で編集し、それ以外の行は一切変えない）
    // ---------------------------------------------------------------
    public enum FileKind { Vdf, Cfg }

    public class ConfigFile
    {
        public string Path;
        public FileKind Kind;
        public List<string> Lines = new List<string>();
        public bool HasBom;
        public string NewLine = "\r\n";
        public bool EndsWithNewLine = true;
        public bool Loaded;
        static readonly Encoding Utf8 = new UTF8Encoding(false, true), Raw = Encoding.GetEncoding(28591);
        Encoding enc = Utf8;
        Dictionary<string, string> index;    // キー → 値（行を変えたら作り直す）

        public ConfigFile(string path, FileKind kind) { Path = path; Kind = kind; }

        public void Load()
        {
            Loaded = false;
            Lines.Clear(); index = null;
            byte[] bytes = File.ReadAllBytes(Path);
            HasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            int skip = HasBom ? 3 : 0;
            string text;
            // UTF-8 として読めないファイルは、バイトをそのまま文字として扱う（触らない行の文字を壊さないため）
            try { enc = Utf8; text = enc.GetString(bytes, skip, bytes.Length - skip); }
            catch (DecoderFallbackException) { enc = Raw; text = enc.GetString(bytes, skip, bytes.Length - skip); }
            // 改行が混ざっているファイルは、\r を行の中に残して元の並びを保つ
            string unix = text.Replace("\r\n", "\n");
            int lf = 0;
            foreach (char c in text) if (c == '\n') lf++;
            bool crlf = lf == 0 || text.Length - unix.Length == lf;
            NewLine = crlf ? "\r\n" : "\n";
            EndsWithNewLine = text.EndsWith("\n");
            string[] parts = (crlf ? unix : text).Split('\n');
            int count = parts.Length;
            if (EndsWithNewLine) count--; // 末尾改行による空要素を除く
            for (int i = 0; i < count; i++) Lines.Add(parts[i]);
            Loaded = true;
        }

        public byte[] ToBytes()
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < Lines.Count; i++)
            {
                sb.Append(Lines[i]);
                if (i < Lines.Count - 1 || EndsWithNewLine) sb.Append(NewLine);
            }
            byte[] body = enc.GetBytes(sb.ToString());
            if (!HasBom) return body;
            byte[] result = new byte[body.Length + 3];
            result[0] = 0xEF; result[1] = 0xBB; result[2] = 0xBF;
            Buffer.BlockCopy(body, 0, result, 3, body.Length);
            return result;
        }

        Regex KeyRegex(string key)
        {
            string k = Regex.Escape(key);
            if (Kind == FileKind.Vdf)
                return new Regex("^(\\s*\"setting\\." + k + "\"\\s+\")([^\"]*)(\".*)$", RegexOptions.IgnoreCase);
            return new Regex("^(\\s*" + k + "\\s+\")([^\"]*)(\".*)$", RegexOptions.IgnoreCase);
        }

        // 値を取得。キーが無ければ null
        public string Get(string key)
        {
            if (index == null)
            {
                index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                Regex r = Kind == FileKind.Vdf ? VdfKey : CfgKey;
                foreach (string line in Lines)
                {
                    Match m = r.Match(line);
                    if (m.Success && !index.ContainsKey(m.Groups[1].Value)) index[m.Groups[1].Value] = m.Groups[2].Value;
                }
            }
            string v;
            return index.TryGetValue(key, out v) ? v : null;
        }
        static readonly Regex VdfKey = new Regex("^\\s*\"setting\\.([^\"]+)\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase);
        static readonly Regex CfgKey = new Regex("^\\s*([^\\s\"]+)\\s+\"([^\"]*)\"");

        static readonly Regex VdfAny = new Regex("^\\s*\"setting\\.([^\"]+)\"\\s+\"([^\"]*)\"");
        static readonly Regex CfgAny = new Regex("^\\s*([A-Za-z_][\\w\\.]*)\\s+\"([^\"]*)\"\\s*$");
        public static readonly Regex BindRe = new Regex("^(\\s*)(bind\\w*)\\s+\"([^\"]*)\"\\s+\"([^\"]*)\"(.*)$");

        // 全キーと値（ファイル内の順。重複は最初のもの）
        public List<string[]> ListKeys()
        {
            List<string[]> result = new List<string[]>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Regex r = Kind == FileKind.Vdf ? VdfAny : CfgAny;
            foreach (string line in Lines)
            {
                Match m = r.Match(line);
                if (m.Success && seen.Add(m.Groups[1].Value)) result.Add(new string[] { m.Groups[1].Value, m.Groups[2].Value });
            }
            return result;
        }

        // キー割り当ての行
        public List<string> BindLines()
        {
            List<string> result = new List<string>();
            foreach (string line in Lines) if (BindRe.IsMatch(line)) result.Add(line);
            return result;
        }

        public static string MakeBindLine(string original, string key, string cmd)
        {
            Match m = BindRe.Match(original);
            return m.Groups[1].Value + m.Groups[2].Value + " \"" + key.Replace("\"", "") + "\" \"" + cmd.Replace("\"", "") + "\"" + m.Groups[5].Value;
        }

        // 元の行と同じ内容の最初の行を置き換える
        public bool ReplaceLine(string original, string replacement)
        {
            int i = Lines.IndexOf(original);
            if (i < 0) return false;
            Lines[i] = replacement; index = null;
            return true;
        }

        // 値を設定。キーが無ければ追加
        public void Set(string key, string value)
        {
            value = value.Replace("\"", ""); index = null;
            Regex r = KeyRegex(key);
            bool found = false;
            for (int i = 0; i < Lines.Count; i++)
            {
                Match m = r.Match(Lines[i]);
                if (m.Success)
                {
                    Lines[i] = m.Groups[1].Value + value + m.Groups[3].Value;
                    found = true;
                }
            }
            if (found) return;

            if (Kind == FileKind.Vdf)
            {
                string newLine = "\t\"setting." + key + "\"\t\t\"" + value + "\"";
                int close = -1;
                for (int i = Lines.Count - 1; i >= 0; i--)
                    if (Lines[i].Trim() == "}") { close = i; break; }
                if (close >= 0) Lines.Insert(close, newLine); else Lines.Add(newLine);
            }
            else
            {
                Lines.Add(key + " \"" + value + "\"");
            }
        }
    }

    // ---------------------------------------------------------------
    // 見た目（Apple Human Interface Guidelines に沿った配色・文字・部品）
    //  - 色は役割で定義（label / secondaryLabel / separator / fill ...）し、
    //    システムのライト／ダーク設定・ハイコントラスト・アクセントカラーに追従
    //  - 文字は macOS の text style（Body 13 / Headline 13 bold / Title2 17 / Large Title 26 / Subheadline 11）
    //  - 文字のコントラストは 4.5:1 以上
    // ---------------------------------------------------------------
    public static class Theme
    {
        [DllImport("user32.dll", EntryPoint = "SendMessage")] static extern IntPtr SendRedraw(IntPtr h, int msg, IntPtr w, IntPtr l);
        // 多くの行をまとめて出し入れする間、描き直しを止める
        public static void Redraw(Control c, bool on)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT || !c.IsHandleCreated) return;
            SendRedraw(c.Handle, 0x000B, (IntPtr)(on ? 1 : 0), IntPtr.Zero);
            if (on) c.Refresh();
        }

        public static float Scale = 1f;
        public static int D(int px) { return (int)Math.Round(px * Scale); }

        public static bool Dark, HighContrast;
        public static Color Bg, Toolbar, Card, CardBorder, Separator, LabelColor, Secondary, Placeholder,
            Accent, AccentText, AccentFill, AccentPressed, AccentTint, Selection, Green, Red, Fill, FillHover, FillPressed, TrackOff, Alternate, Menu, MenuBorder;

        public static Font Body, BodyBold, Headline, Title2, LargeTitle, Subheadline;

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);

        static object Reg(string path, string name)
        {
            try { return Microsoft.Win32.Registry.GetValue("HKEY_CURRENT_USER\\" + path, name, null); }
            catch { return null; }
        }

        public static void Init()
        {
            HighContrast = false;
            try { HighContrast = SystemInformation.HighContrast; } catch { }
            object light = Reg("Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize", "AppsUseLightTheme");
            Dark = light is int && (int)light == 0;
            if (Environment.GetEnvironmentVariable("ASC_DARK") == "1") Dark = true; // 確認用

            // システムのアクセントカラー（macOS のアクセントカラーと同じ考え方）
            Color sys = Color.FromArgb(0, 122, 255);
            object acc = Reg("Software\\Microsoft\\Windows\\DWM", "AccentColor");
            if (acc is int)
            {
                int v = (int)acc; // 0xAABBGGRR
                sys = Color.FromArgb(v & 0xFF, (v >> 8) & 0xFF, (v >> 16) & 0xFF);
                if (Saturation(sys) < 0.15) sys = Color.FromArgb(0, 122, 255); // グレー系なら標準の青
            }

            if (Dark)
            {
                Bg = Color.FromArgb(30, 30, 30); Toolbar = Color.FromArgb(40, 40, 42);
                Card = Color.FromArgb(44, 44, 46); CardBorder = Color.FromArgb(58, 58, 60);
                Separator = Color.FromArgb(62, 62, 65);
                LabelColor = Color.FromArgb(235, 235, 240); Secondary = Color.FromArgb(160, 160, 166); Placeholder = Color.FromArgb(120, 120, 126);
                Fill = Color.FromArgb(58, 58, 61); FillHover = Color.FromArgb(68, 68, 71); FillPressed = Color.FromArgb(80, 80, 84);
                TrackOff = Color.FromArgb(72, 72, 75); Alternate = Color.FromArgb(49, 49, 51);
                Green = Color.FromArgb(48, 209, 88); Red = Color.FromArgb(255, 105, 97);
                Menu = Color.FromArgb(46, 46, 48); MenuBorder = Color.FromArgb(74, 74, 78);
            }
            else
            {
                Bg = Color.FromArgb(242, 242, 247); Toolbar = Color.FromArgb(250, 250, 252);
                Card = Color.White; CardBorder = Color.FromArgb(228, 228, 233);
                Separator = Color.FromArgb(229, 229, 234);
                LabelColor = Color.FromArgb(29, 29, 31); Secondary = Color.FromArgb(106, 106, 112); Placeholder = Color.FromArgb(142, 142, 147);
                Fill = Color.FromArgb(236, 236, 240); FillHover = Color.FromArgb(228, 228, 233); FillPressed = Color.FromArgb(216, 216, 222);
                TrackOff = Color.FromArgb(221, 221, 226); Alternate = Color.FromArgb(247, 247, 250);
                Green = Color.FromArgb(36, 138, 61); Red = Color.FromArgb(215, 0, 21);
                Menu = Color.FromArgb(250, 250, 250); MenuBorder = Color.FromArgb(208, 208, 212);
            }
            Accent = sys;
            AccentText = EnsureContrast(sys, Card, 4.5);              // 文字に使う青
            AccentFill = EnsureContrast(sys, Color.White, 3.0);       // 白い太字を載せる塗り（太字は 3:1 以上）
            AccentPressed = Mix(AccentFill, Color.Black, 0.15);
            AccentTint = Mix(Card, sys, Dark ? 0.22 : 0.10);
            Selection = Mix(Card, sys, Dark ? 0.35 : 0.20);

            if (HighContrast)
            {
                Bg = Toolbar = Card = Fill = FillHover = Alternate = Menu = SystemColors.Window;
                MenuBorder = SystemColors.WindowText;
                FillPressed = SystemColors.Control;
                LabelColor = Secondary = Placeholder = SystemColors.WindowText;
                CardBorder = Separator = TrackOff = SystemColors.WindowText;
                Accent = AccentText = AccentFill = AccentPressed = SystemColors.Highlight;
                AccentTint = Selection = SystemColors.Highlight;
            }

            // 文字は Noto Sans JP（exe と同じ場所の fonts フォルダから読み込む）
            LoadFonts();
            Perf.Mark("LoadFonts");
            FontFamily jp = Find("Noto Sans JP ASC");
            if (jp == null || !Usable(jp)) jp = SystemFamily();
            // macOS の text style（px）を Windows のポイントに換算（1px = 0.75pt）
            Body = new Font(jp, 13 * 0.75f);
            BodyBold = new Font(jp, 13 * 0.75f, FontStyle.Bold);
            Headline = new Font(jp, 13 * 0.75f, FontStyle.Bold);
            Title2 = new Font(jp, 17 * 0.75f, FontStyle.Bold);
            LargeTitle = new Font(jp, 26 * 0.75f, FontStyle.Bold);
            Subheadline = new Font(jp, 11 * 0.75f);
            Caption = new Font(jp, 10 * 0.75f);
        }

        // ---- フォントの読み込み（fonts フォルダから非公開で読み込む。インストール済みの一覧は取得が重いので、無いときだけ調べる）----
        static readonly System.Drawing.Text.PrivateFontCollection pfc = new System.Drawing.Text.PrivateFontCollection();
        public static Font Caption;

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        static extern int AddFontResourceEx(string name, uint fl, IntPtr res);

        static void LoadFonts()
        {
            try
            {
                string dir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.ExecutablePath), "fonts");
                if (!Directory.Exists(dir)) return;
                foreach (string f in Directory.GetFiles(dir, "NotoSansJPASC*.ttf"))
                {
                    try
                    {
                        pfc.AddFontFile(f);
                        // TextBox など GDI で描く部品でも使えるように、このプロセスだけに登録する
                        if (Environment.OSVersion.Platform == PlatformID.Win32NT) AddFontResourceEx(f, 0x10, IntPtr.Zero);
                    }
                    catch { }
                }
            }
            catch { }
        }

        // インストール済みフォントの一覧は取得が重いので1回だけ
        static FontFamily[] installedFamilies, privateFamilies;
        static FontFamily[] Installed
        {
            get
            {
                if (installedFamilies == null)
                    try { installedFamilies = FontFamily.Families; } catch { installedFamilies = new FontFamily[0]; }
                return installedFamilies;
            }
        }

        static FontFamily Find(string name)
        {
            try
            {
                if (privateFamilies == null) privateFamilies = pfc.Families;
                foreach (FontFamily ff in privateFamilies) if (ff.Name == name) return ff;
                foreach (FontFamily ff in Installed) if (ff.Name == name) return ff;
            }
            catch { }
            return null;
        }

        static bool Usable(FontFamily ff)
        {
            try { using (Font f = new Font(ff, 10f)) { f.GetHeight(); TextRenderer.MeasureText("あA", f); } return true; }
            catch { return false; }
        }

        static FontFamily SystemFamily()
        {
            foreach (string name in new string[] { "Yu Gothic UI", "Meiryo UI", "Segoe UI" })
            {
                FontFamily f = Find(name);
                if (f != null) return f;
            }
            return FontFamily.GenericSansSerif;
        }

        static bool IsLatin(char c)
        {
            return c < 0x2000 || c == '\u2013' || c == '\u2014' || c == '\u2018' || c == '\u2019' || c == '\u201C' || c == '\u201D'
                || c == '\u2022' || c == '\u2026' || (c >= '\u2190' && c <= '\u2193') || c == '\u25CF' || c == '\u25BE' || c == '\u2713' || c == '\u2715';
        }

        const TextFormatFlags MeasureFlags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

        static float Ascent(Font f)
        {
            FontFamily ff = f.FontFamily;
            return f.Size * f.FontFamily.GetCellAscent(f.Style) / ff.GetEmHeight(f.Style) * (f.Unit == GraphicsUnit.Point ? DpiY / 72f : 1f);
        }
        static float Descent(Font f)
        {
            FontFamily ff = f.FontFamily;
            return f.Size * f.FontFamily.GetCellDescent(f.Style) / ff.GetEmHeight(f.Style) * (f.Unit == GraphicsUnit.Point ? DpiY / 72f : 1f);
        }
        public static float DpiY = 96f;

        // 末尾の空白も幅に含める（TextRenderer は末尾の空白を測らないため）
        static readonly Dictionary<Font, Dictionary<string, int>> runCache = new Dictionary<Font, Dictionary<string, int>>();
        static int RunWidth(string text, Font f)
        {
            Dictionary<string, int> d;
            if (!runCache.TryGetValue(f, out d)) { d = new Dictionary<string, int>(); runCache[f] = d; }
            int w;
            if (d.TryGetValue(text, out w)) return w;
            w = RunWidthRaw(text, f);
            if (d.Count > 4000) d.Clear();
            d[text] = w;
            return w;
        }
        static int RunWidthRaw(string text, Font f)
        {
            // 末尾の空白を測るかどうかは環境で違うので、後ろに文字を足して測り、その分を引く
            if (text.Length > 0 && text[text.Length - 1] == ' ') return Measure(text + "|", f).Width - Measure("|", f).Width;
            return Measure(text, f).Width;
        }

        // Windows の TextRenderer.MeasureText は、Graphics を渡さないと NoPadding を無視して
        // 左右に約 0.6em の余白を足した幅を返す（文字が左に寄り、文字の間が空く原因になる）。必ずここを通して測る
        static Graphics measureG;
        static Size Measure(string text, Font f)
        {
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                bool plain = true;
                foreach (char c in text) if (c < ' ') { plain = false; break; }
                Size sz;
                if (plain && MeasureGdi(text, f, out sz)) return sz;
            }
            return MeasureSlow(text, f);
        }

        // TextRenderer は 1 回ごとにフォントを用意し直して遅いので、同じ GDI の関数を、フォントを選んだままの DC で直接呼ぶ（結果は同じ）
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateFont(int h, int w, int esc, int ori, int weight, uint italic, uint underline, uint strike, uint charset, uint outPrec, uint clip, uint quality, uint pitch, string face);
        [StructLayout(LayoutKind.Sequential)] struct Rect { public int L, T, R, B; }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int DrawText(IntPtr dc, string s, int n, ref Rect r, int flags);
        static readonly Dictionary<Font, IntPtr> gdiDc = new Dictionary<Font, IntPtr>();
        static bool MeasureGdi(string text, Font f, out Size size)
        {
            IntPtr dc;
            if (!gdiDc.TryGetValue(f, out dc))
            {
                dc = CreateCompatibleDC(IntPtr.Zero);
                if (dc != IntPtr.Zero) SelectObject(dc, CreateFont(-(int)Math.Ceiling(DpiY * f.SizeInPoints / 72), 0, 0, 0, f.Bold ? 700 : 400, 0, 0, 0, f.GdiCharSet, 4, 0, 0, 0, f.FontFamily.Name));
                gdiDc[f] = dc;
            }
            Rect r = new Rect(); r.R = r.B = int.MaxValue;
            bool ok = dc != IntPtr.Zero && DrawText(dc, text, text.Length, ref r, 0x400 | 0x20 | 0x800) != 0;   // CALCRECT, SINGLELINE, NOPREFIX
            size = new Size(r.R - r.L, r.B - r.T);
            return ok;
        }

        static Size MeasureSlow(string text, Font f)
        {
            if (measureG == null) measureG = Graphics.FromHwnd(IntPtr.Zero);
            return TextRenderer.MeasureText(measureG, text, f, new Size(int.MaxValue, int.MaxValue), MeasureFlags);
        }

        // 文字の大きさは何度も測るので覚えておく（起動を速くするため）
        static readonly Dictionary<Font, Dictionary<string, Size>> measureCache = new Dictionary<Font, Dictionary<string, Size>>();
        public static Size MeasureMixed(string text, Font jp)
        {
            Dictionary<string, Size> d;
            if (!measureCache.TryGetValue(jp, out d)) { d = new Dictionary<string, Size>(); measureCache[jp] = d; }
            string key = text ?? "";
            Size sz;
            if (d.TryGetValue(key, out sz)) return sz;
            sz = MeasureMixedRaw(key, jp);
            // 高さは環境で測り方が変わらないように、フォントの大きさから決めた値を下回らせない（文字の下が欠けないように）
            float em = jp.Size * (jp.Unit == GraphicsUnit.Point ? DpiY / 72f : 1f);
            sz.Height = Math.Max(sz.Height, (int)Math.Ceiling(em * 1.448f) + 1);
            if (d.Count > 4000) d.Clear();
            d[key] = sz;
            return sz;
        }
        static Size MeasureMixedRaw(string text, Font jp)
        {
            if (string.IsNullOrEmpty(text)) return new Size(0, Measure("A", jp).Height);
            if (text[text.Length - 1] == ' ') return new Size(RunWidth(text, jp), Measure(text, jp).Height);
            return Measure(text, jp);
        }

        // align: -1=左, 0=中央, 1=右（縦は中央、ベースラインをそろえる）
        public static void DrawMixed(Graphics g, string text, Font jp, Rectangle bounds, Color color, int align)
        {
            if (string.IsNullOrEmpty(text)) return;
            Size total = MeasureMixed(text, jp);
            int x = align < 0 ? bounds.X : align == 0 ? bounds.X + (bounds.Width - total.Width) / 2 : bounds.Right - total.Width;
            // 文字の見た目の中心で上下中央にそろえる（日本語の字面は 0.88em〜−0.12em。行の高さで中央にすると下に寄る）
            float em = jp.Size * (jp.Unit == GraphicsUnit.Point ? DpiY / 72f : 1f);
            float baseline = bounds.Y + bounds.Height / 2f + em * 0.38f;
            TextRenderer.DrawText(g, text, jp, new Point(x, (int)Math.Round(baseline - Ascent(jp))), color, MeasureFlags);
        }

        // タイトルバーをツールバーと同じ色に（Windows 11）、ダークモードではタイトルバーとスクロールバーをダークに
        public static void ApplyWindowTheme(Control c)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;
            try
            {
                if (c is Form || c is ToolStripDropDown)
                {
                    int round = 2; DwmSetWindowAttribute(c.Handle, 33, ref round, 4); // 角丸
                }
                if (c is Form)
                {
                    if (Dark) { int on = 1; DwmSetWindowAttribute(c.Handle, 20, ref on, 4); DwmSetWindowAttribute(c.Handle, 19, ref on, 4); }
                    if (!HighContrast)
                    {
                        int cap = ColorRef(Toolbar); DwmSetWindowAttribute(c.Handle, 35, ref cap, 4);
                        int txt = ColorRef(LabelColor); DwmSetWindowAttribute(c.Handle, 36, ref txt, 4);
                    }
                }
                else if (Dark && !(c is ToolStripDropDown)) SetWindowTheme(c.Handle, "DarkMode_Explorer", null);
            }
            catch { }
        }
        static int ColorRef(Color c) { return c.R | (c.G << 8) | (c.B << 16); }

        public static Color Mix(Color a, Color b, double t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }
        static double Saturation(Color c) { return c.GetSaturation() * (1 - Math.Abs(2 * c.GetBrightness() - 1)); }
        static double Lum(Color c)
        {
            Func<int, double> f = delegate(int v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); };
            return 0.2126 * f(c.R) + 0.7152 * f(c.G) + 0.0722 * f(c.B);
        }
        public static double Contrast(Color a, Color b)
        {
            double la = Lum(a), lb = Lum(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }
        // 背景とのコントラストが足りなければ明暗を調整
        public static Color EnsureContrast(Color c, Color bg, double ratio)
        {
            Color target = Lum(bg) > 0.4 ? Color.Black : Color.White;
            Color cur = c;
            for (int i = 0; i < 20 && Contrast(cur, bg) < ratio; i++) cur = Mix(cur, target, 0.08);
            return cur;
        }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // 折り返し（日本語は文字単位、英単語は単語単位。句読点や閉じかっこで行を始めない）
        public static List<string> Wrap(string text, Font f, int width)
        {
            List<string> lines = new List<string>();
            foreach (string para in text.Replace("\r", "").Split('\n'))
            {
                string cur = "";
                int i = 0;
                while (i < para.Length)
                {
                    int j = i + 1;
                    if (IsLatin(para[i]) && para[i] != ' ')
                    {
                        j = i;
                        while (j < para.Length && IsLatin(para[j]) && para[j] != ' ') j++;
                        if (j < para.Length && para[j] == ' ') j++;
                        if (MeasureMixed(para.Substring(i, j - i).TrimEnd(), f).Width > width) j = i + 1;
                    }
                    string tok = para.Substring(i, j - i);
                    if (cur.Length > 0 && MeasureMixed((cur + tok).TrimEnd(), f).Width > width
                        && !(tok.Length == 1 && "、。，．」）』！？・ー".IndexOf(tok[0]) >= 0))
                    {
                        // 開きかっこは行末に残さず、次の行へ送る
                        string carry = "";
                        while (cur.Length > 1 && "（「『(".IndexOf(cur[cur.Length - 1]) >= 0) { carry = cur[cur.Length - 1] + carry; cur = cur.Substring(0, cur.Length - 1); }
                        lines.Add(cur.TrimEnd()); cur = carry + tok.TrimStart();
                    }
                    else cur += tok;
                    i = j;
                }
                lines.Add(cur.TrimEnd());
            }
            return lines;
        }

        // アプリのアイコン（角丸の正方形にスライダー）
        public static void DrawAppIcon(Graphics g, Rectangle r)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF box = new RectangleF(r.X + r.Width * 0.06f, r.Y + r.Height * 0.06f, r.Width * 0.88f, r.Height * 0.88f);
            using (GraphicsPath p = Round(box, box.Width * 0.225f))
            {
                using (SolidBrush sh = new SolidBrush(Color.FromArgb(40, 0, 0, 0)))
                using (GraphicsPath ps = Round(new RectangleF(box.X, box.Y + r.Height * 0.02f, box.Width, box.Height), box.Width * 0.225f)) g.FillPath(sh, ps);
                using (LinearGradientBrush b = new LinearGradientBrush(box, Color.FromArgb(255, 112, 82), Color.FromArgb(214, 38, 48), 90f)) g.FillPath(b, p);
            }
            float[] ys = { 0.32f, 0.5f, 0.68f };
            float[] ks = { 0.62f, 0.36f, 0.54f };
            for (int i = 0; i < 3; i++)
            {
                float y = box.Y + box.Height * ys[i];
                using (Pen pen = new Pen(Color.FromArgb(150, 255, 255, 255), Math.Max(1f, box.Width * 0.05f)))
                {
                    pen.StartCap = pen.EndCap = LineCap.Round;
                    g.DrawLine(pen, box.X + box.Width * 0.22f, y, box.Right - box.Width * 0.22f, y);
                }
                float k = box.Width * 0.15f, x = box.X + box.Width * ks[i];
                using (SolidBrush b = new SolidBrush(Color.White)) g.FillEllipse(b, x - k / 2, y - k / 2, k, k);
            }
        }

        public static Icon MakeAppIcon()
        {
            try
            {
                using (Bitmap bmp = new Bitmap(64, 64))
                {
                    using (Graphics g = Graphics.FromImage(bmp)) { g.Clear(Color.Transparent); DrawAppIcon(g, new Rectangle(0, 0, 64, 64)); }
                    return Icon.FromHandle(bmp.GetHicon());
                }
            }
            catch { return null; }
        }

        public static Label MakeLabel(string text, Font font, Color color, Color back)
        {
            Label l = new MixLabel(); l.Text = text; l.Font = font; l.ForeColor = color; l.BackColor = back; l.AutoSize = true;
            l.UseMnemonic = false;
            return l;
        }

        // 「？」ボタン: 丸の中心に「?」の字形の外接矩形の中心を合わせて描く
        static GraphicsPath helpGlyph;   // 高さ 1、中心 (0,0) に正規化した「?」
        public static void DrawHelpMark(Graphics g, Rectangle r, Color c)
        {
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float pw = Math.Max(1f, D(1) * 1.1f);
            using (Pen pen = new Pen(c, pw)) g.DrawEllipse(pen, r.X + pw / 2f, r.Y + pw / 2f, r.Width - pw, r.Height - pw);
            if (helpGlyph == null)
            {
                try
                {
                    Font f = Body;
                    GraphicsPath gp = new GraphicsPath();
                    gp.AddString("?", f.FontFamily, (int)f.Style, 100f, PointF.Empty, StringFormat.GenericTypographic);
                    RectangleF b = gp.GetBounds();
                    using (Matrix m = new Matrix())
                    {
                        m.Scale(1f / b.Height, 1f / b.Height);
                        m.Translate(-(b.X + b.Width / 2f), -(b.Y + b.Height / 2f));
                        gp.Transform(m);
                    }
                    helpGlyph = gp;
                }
                catch { helpGlyph = new GraphicsPath(); }
            }
            using (GraphicsPath p = (GraphicsPath)helpGlyph.Clone())
            using (Matrix m = new Matrix())
            {
                float h = r.Height * 0.58f;
                m.Translate(r.X + r.Width / 2f, r.Y + r.Height / 2f);
                m.Scale(h, h);
                p.Transform(m);
                using (SolidBrush br = new SolidBrush(c)) g.FillPath(br, p);
            }
            g.SmoothingMode = old;
        }

        // 線の外側が部品の端で切れないように、線の太さの分だけ内側に描く
        public static void DrawRing(Graphics g, RectangleF r, float radius, Color c)
        {
            float w = D(2), d = (w - 1) / 2f;
            r.Inflate(-d, -d);
            using (GraphicsPath p = Round(r, Math.Max(1, radius - d)))
            using (Pen pen = new Pen(c, w)) g.DrawPath(pen, p);
        }
        public static void DrawFocusRing(Graphics g, RectangleF r, float radius) { DrawRing(g, r, radius, Color.FromArgb(HighContrast ? 255 : 190, Accent)); }

        // 長い文字は末尾を「…」にする
        public static string Fit(string s, Font f, int w)
        {
            if (s == null) return "";
            if (MeasureMixed(s, f).Width <= w) return s;
            int lo = 0, hi = s.Length;
            while (lo < hi) { int mid = (lo + hi + 1) / 2; if (MeasureMixed(s.Substring(0, mid) + "…", f).Width <= w) lo = mid; else hi = mid - 1; }
            return s.Substring(0, lo) + "…";
        }
    }

    // ---------------------------------------------------------------
    // レイアウト（TableLayoutPanel の自動サイズ計算は遅く、Windows と環境によって結果が変わるため、自前で計算する）
    // ---------------------------------------------------------------
    public interface IHeightFor { int HeightFor(int width); }

    public static class Lay
    {
        // 幅 w のときの高さ
        public static int H(Control c, int w)
        {
            IHeightFor hf = c as IHeightFor;
            if (hf != null) return hf.HeightFor(w);
            Label l = c as Label;
            if (l != null) return l.GetPreferredSize(Size.Empty).Height;
            return c.Height;
        }
        // 自然な幅
        public static int W(Control c)
        {
            Label l = c as Label;
            if (l != null) return l.MinimumSize.Width > 0 ? l.MinimumSize.Width : l.GetPreferredSize(Size.Empty).Width;
            return c.Width;
        }
    }

    // 縦に並べる（子は幅いっぱい）。自分の高さも中身に合わせる
    public class VStack : Panel, IHeightFor
    {
        readonly HashSet<Control> hidden = new HashSet<Control>();
        public VStack(Color back) { BackColor = back; }

        public void SetChildVisible(Control c, bool visible)
        {
            if (visible == !hidden.Contains(c)) return;
            if (visible) hidden.Remove(c); else hidden.Add(c);
            c.Visible = visible;
        }

        int Arrange(int w, bool apply)
        {
            int y = Padding.Top, inner = w - Padding.Horizontal;
            foreach (Control c in Controls)
            {
                if (hidden.Contains(c)) continue;
                int cw = Math.Max(1, inner - c.Margin.Horizontal);
                int ch = Lay.H(c, cw);
                if (apply) c.SetBounds(Padding.Left + c.Margin.Left, y + c.Margin.Top, cw, ch);
                y += c.Margin.Vertical + ch;
            }
            return y + Padding.Bottom;
        }
        public int HeightFor(int w) { return Arrange(w, false); }
        public override Size GetPreferredSize(Size proposed) { return new Size(Width, HeightFor(Width)); }
        protected override void OnLayout(LayoutEventArgs e)
        {
            if (Width <= 0) return;
            int h = Arrange(Width, true);
            if (Height != h) Height = h;
        }
    }

    // 横に並べる（Fill の子が残りの幅を使う。上下は中央）
    public class HBox : Panel, IHeightFor
    {
        public Control Fill;
        public HBox(Color back) { BackColor = back; }
        public int HeightFor(int w)
        {
            int h = 0;
            foreach (Control c in Controls) h = Math.Max(h, Lay.H(c, c == Fill ? w : Lay.W(c)) + c.Margin.Vertical);
            return h;
        }
        protected override void OnLayout(LayoutEventArgs e)
        {
            int fixedW = 0;
            foreach (Control c in Controls) fixedW += c.Margin.Horizontal + (c == Fill ? 0 : Lay.W(c));
            int x = 0;
            foreach (Control c in Controls)
            {
                int cw = c == Fill ? Math.Max(1, Width - fixedW) : Lay.W(c);
                int ch = Lay.H(c, cw);
                c.SetBounds(x + c.Margin.Left, (Height - ch) / 2, cw, ch);
                x += cw + c.Margin.Horizontal;
            }
        }
    }

    public enum RowMode { Right, Fill, Left }

    // フォームの1行（左に項目名と補足、右に値）
    public class FormRow : Panel, IHeightFor
    {
        public readonly Control Label, Note, Value;
        public RowMode Mode;
        public int LabelWidth;   // Fill / Left のときの項目名の列の幅

        public FormRow(Control label, Control note, Control value, RowMode mode)
        {
            BackColor = Theme.Card;
            Label = label; Note = note; Value = value; Mode = mode;
            Size = new Size(1, 1);
            SuspendLayout();
            foreach (Control c in new Control[] { label, note, value })
            {
                if (c == null) continue;
                Label l = c as Label;
                if (l != null) { l.AutoSize = false; l.Margin = new Padding(0); }
                Controls.Add(c);
            }
            ResumeLayout(false);
        }

        int Pad { get { return Theme.D(Note != null ? 7 : 10); } }
        int Gap { get { return Theme.D(Value is ToggleSwitch ? 2 : 8); } }   // スイッチは、押せる範囲が見た目より左に広い
        int LabelBlock()
        {
            int h = Lay.H(Label, 0);
            if (Note != null) h += Theme.D(1) + Lay.H(Note, 0);
            return h;
        }
        int ValueWidth(int w)
        {
            if (Value == null) return 0;
            return Mode == RowMode.Fill ? Math.Max(1, w - LabelWidth) : Lay.W(Value);
        }
        int ValueHeight(int w) { return Value == null ? 0 : Lay.H(Value, ValueWidth(w)); }

        // 列が狭くて項目名が切れるときは、入力欄を項目名の下に置く
        bool Stacked(int w)
        {
            if (Value == null || Mode != RowMode.Right) return false;
            int text = Math.Max(Lay.W(Label), Note != null ? Lay.W(Note) : 0);
            return text > w - ValueWidth(w) - Gap;
        }

        public int HeightFor(int w)
        {
            int vh = Value == null ? 0 : ValueHeight(w) + Value.Margin.Vertical;
            if (Stacked(w)) return LabelBlock() + Theme.D(4) + ValueHeight(w) + Pad * 2;
            return Math.Max(Theme.D(40), Math.Max(LabelBlock() + Pad * 2, vh));
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            int w = Width, h = Height;
            int vx = w, vw = 0;
            if (Stacked(w))
            {
                int lh0 = Lay.H(Label, 0), top = Pad;
                Label.SetBounds(0, top, Math.Min(w, Lay.W(Label)), lh0);
                if (Note != null) Note.SetBounds(0, top + lh0 + Theme.D(1), Math.Min(w, Lay.W(Note)), Lay.H(Note, 0));
                vw = ValueWidth(w);
                Value.SetBounds(w - vw, top + LabelBlock() + Theme.D(4), vw, ValueHeight(w));
                return;
            }
            if (Value != null)
            {
                vw = ValueWidth(w);
                int vh = ValueHeight(w);
                vx = Mode == RowMode.Right ? w - vw : LabelWidth;
                Value.SetBounds(vx, (h - vh) / 2, vw, vh);
            }
            int labelRight = Mode == RowMode.Right ? vx - Gap : (Mode == RowMode.Left || Mode == RowMode.Fill ? LabelWidth - Theme.D(12) : w);
            int lw = Math.Max(1, labelRight);
            int lb = LabelBlock();
            int y = (h - lb) / 2;
            int lh = Lay.H(Label, 0);
            Label.SetBounds(0, y, Math.Min(lw, Lay.W(Label)), lh);
            if (Note != null) Note.SetBounds(0, y + lh + Theme.D(1), Math.Min(lw, Lay.W(Note)), Lay.H(Note, 0));
        }

        // 項目名・補足の文字が変わったら、幅と高さを計算し直す
        public void Relayout()
        {
            Control p = Parent;
            PerformLayout();
            if (p != null) p.PerformLayout();
        }
    }

    // 角丸のグループ（フォームのセクション）。行の間に区切り線を描く
    public class Card : Panel, IHeightFor
    {
        public readonly List<Control> Rows = new List<Control>();
        readonly HashSet<Control> hidden = new HashSet<Control>();
        readonly List<int> lines = new List<int>();

        public Card()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            BackColor = Theme.Bg;
            Padding = new Padding(Theme.D(14), Theme.D(1), Theme.D(14), Theme.D(1));
            Margin = new Padding(0);
        }

        public void AddRow(Control row) { Rows.Add(row); Controls.Add(row); }

        public void SetRowVisible(Control row, bool visible)
        {
            if (visible) hidden.Remove(row); else hidden.Add(row);
            row.Visible = visible;
            PerformLayout();
            Invalidate();
            if (Parent != null) Parent.PerformLayout();
        }
        public bool IsRowVisible(Control row) { return !hidden.Contains(row); }
        public void SetRowVisibleQuiet(Control row, bool visible)
        {
            if (visible == !hidden.Contains(row)) return;
            if (visible) hidden.Remove(row); else hidden.Add(row);
            row.Visible = visible;
        }

        int Arrange(int w, bool apply)
        {
            int inner = w - Padding.Horizontal, y = Padding.Top;
            if (apply) lines.Clear();
            bool first = true;
            foreach (Control r in Rows)
            {
                if (hidden.Contains(r)) continue;
                if (!first) { if (apply) lines.Add(y); y += 1; } // 区切り線の 1px
                first = false;
                int h = Lay.H(r, inner);
                if (apply) r.SetBounds(Padding.Left, y, inner, h);
                y += h;
            }
            return y + Padding.Bottom;
        }
        public int HeightFor(int w) { return Arrange(w, false); }
        protected override void OnLayout(LayoutEventArgs e)
        {
            if (Width <= 0) return;
            int h = Arrange(Width, true);
            if (Height != h) Height = h;
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath p = Theme.Round(r, Theme.D(10)))
            {
                using (SolidBrush b = new SolidBrush(Theme.Card)) g.FillPath(b, p);
                using (Pen pen = new Pen(Theme.CardBorder)) g.DrawPath(pen, p);
            }
            g.SmoothingMode = SmoothingMode.None;
            using (Pen pen = new Pen(Theme.Separator))
                foreach (int y in lines) g.DrawLine(pen, Padding.Left, y, Width - 2, y);
        }
    }

    // 画面の外の行は、場所だけ空けておき、画面が出たあとで少しずつ作る（部品のウインドウを一度に数百作ると、開くのが遅くなるため）
    public class LateRows
    {
        readonly Queue<KeyValuePair<Card, Control>> rest = new Queue<KeyValuePair<Card, Control>>();
        readonly Timer timer = new Timer();
        public int Count { get { return rest.Count; } }

        public LateRows(Form f)
        {
            timer.Interval = 10;
            timer.Tick += delegate { Step(12); };
            f.VisibleChanged += delegate { if (f.Visible && rest.Count > 0) timer.Start(); else timer.Stop(); };
            f.Disposed += delegate { timer.Dispose(); };
        }
        public void Add(Card c, Control row)
        {
            if (!c.IsRowVisible(row)) return;
            row.Visible = false;    // Card の計算では「見えている行」のままなので、場所は空く
            rest.Enqueue(new KeyValuePair<Card, Control>(c, row));
        }
        public void Step(int ms)
        {
            Stopwatch w = Stopwatch.StartNew();
            while (rest.Count > 0 && w.ElapsedMilliseconds < ms)
            {
                KeyValuePair<Card, Control> r = rest.Dequeue();
                r.Value.Visible = r.Key.IsRowVisible(r.Value);    // 検索で隠れていれば、そのまま
            }
            if (rest.Count == 0) timer.Stop();
        }
    }

    // スイッチ（macOS のフォーム行用の小さいサイズ、オンはアクセントカラー）
    // 押せる範囲は見た目より上下と左に少し広い
    public class ToggleSwitch : CheckBox
    {
        readonly Press press;
        public ToggleSwitch()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AutoSize = false;
            Size = new Size(Theme.D(44), Theme.D(30));
            press = new Press(this);
            Text = "";
            BackColor = Theme.Card;
        }
        protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float th = Theme.D(18), tw = Theme.D(34);
            RectangleF track = new RectangleF(Width - tw - 1, (Height - th) / 2f, tw, th);
            Color tc = Checked ? (press.Down ? Theme.AccentPressed : Theme.AccentFill) : (press.Down ? Theme.Mix(Theme.TrackOff, Theme.LabelColor, 0.12) : Theme.TrackOff);
            if (!Enabled) tc = Theme.Mix(BackColor, tc, 0.45);
            using (GraphicsPath p = Theme.Round(track, track.Height / 2))
            {
                using (SolidBrush b = new SolidBrush(tc)) g.FillPath(b, p);
                if (Theme.HighContrast) using (Pen pen = new Pen(Theme.LabelColor)) g.DrawPath(pen, p);
            }
            if (Focused && ShowFocusCues)
                Theme.DrawFocusRing(g, new RectangleF(track.X - Theme.D(3), track.Y - Theme.D(3), track.Width + Theme.D(3) + 0.5f, track.Height + Theme.D(6)), track.Height / 2 + Theme.D(3));
            float k = track.Height - Theme.D(4);
            float x = Checked ? track.Right - k - Theme.D(2) : track.X + Theme.D(2);
            float y = track.Y + Theme.D(2);
            using (SolidBrush sh = new SolidBrush(Color.FromArgb(45, 0, 0, 0)))
                g.FillEllipse(sh, x, y + Theme.D(1) * 0.6f, k, k);
            using (SolidBrush kb = new SolidBrush(Enabled ? Color.White : Color.FromArgb(235, 235, 235)))
                g.FillEllipse(kb, x, y, k, k);
        }
    }

    // 左ボタンで押しているあいだだけ Down になる。押したまま外へずらすと戻り、中に戻すとまた押した見た目になる
    public class Press
    {
        readonly Control c;
        bool held, inside;
        public bool Down { get { return held && inside; } }
        public Press(Control control)
        {
            c = control;
            c.MouseDown += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) Set(true, true); };
            c.MouseMove += delegate(object s, MouseEventArgs e) { if (held) Set(true, c.ClientRectangle.Contains(e.Location)); };
            c.MouseUp += delegate { Set(false, false); };
            c.MouseCaptureChanged += delegate { if (!c.Capture) Set(false, false); };
            c.EnabledChanged += delegate { Set(false, false); };
        }
        void Set(bool h, bool i)
        {
            bool was = Down; held = h; inside = i;
            if (was != Down) c.Invalidate();
        }
    }

    public enum ButtonKind { Primary, Secondary }

    // カプセル型のボタン（Primary=アクセントカラーの塗り、Secondary=グレーの塗り）。押した状態あり
    public class AppleButton : Button
    {
        public ButtonKind Kind;
        public bool Destructive;   // 取り消せない操作（赤い文字）
        bool hover, keyDown, chevron, open;
        readonly Press press;
        // このボタンで開いたメニューが出ている間は、押した見た目のままにする
        public bool Pressed { get { return press.Down || keyDown || open; } }
        public bool Open { get { return open; } set { if (open == value) return; open = value; Invalidate(); } }
        // メニューを開くボタン（プルダウンボタン）は右に下向きのシェブロン
        public bool ShowChevron
        {
            get { return chevron; }
            set { if (chevron == value) return; chevron = value; Width += value ? Theme.D(12) : -Theme.D(12); Invalidate(); }
        }

        public AppleButton(string text, ButtonKind kind)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Kind = kind;
            Text = text;
            UseMnemonic = false;
            Font = kind == ButtonKind.Primary ? Theme.BodyBold : Theme.Body;
            Size s = Theme.MeasureMixed(text, Font);
            Size = new Size(Math.Max(s.Width + Theme.D(32), Theme.D(kind == ButtonKind.Primary ? 84 : 64)), Theme.D(30));
            Margin = new Padding(Theme.D(4), 0, Theme.D(4), 0);
            press = new Press(this);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space) { keyDown = true; Invalidate(); } base.OnKeyDown(e); }
        protected override void OnKeyUp(KeyEventArgs e) { keyDown = false; Invalidate(); base.OnKeyUp(e); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); keyDown = false; Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Color back = Parent != null ? Parent.BackColor : Theme.Bg;
            g.Clear(back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool down = Pressed;
            Color fill, fore;
            if (Kind == ButtonKind.Primary)
            {
                fill = down ? Theme.AccentPressed : (hover ? Theme.Mix(Theme.AccentFill, Color.White, 0.08) : Theme.AccentFill);
                fore = Color.White;
                if (Theme.HighContrast) fore = SystemColors.HighlightText;
            }
            else
            {
                fill = down ? Theme.FillPressed : (hover ? Theme.FillHover : Theme.Fill);
                fore = Destructive ? Theme.Red : Theme.LabelColor;
            }
            // 使えないときは（既定のボタンでも）グレーで薄く表示
            if (!Enabled) { fill = Theme.Mix(back, Theme.Fill, 0.7); fore = Theme.Mix(back, Theme.LabelColor, 0.35); }
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 2, Height - 2);
            float radius = r.Height / 2;
            using (GraphicsPath p = Theme.Round(r, radius))
            {
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
                if (Theme.HighContrast) using (Pen pen = new Pen(Theme.LabelColor)) g.DrawPath(pen, p);
            }
            if (Focused && ShowFocusCues) Theme.DrawFocusRing(g, r, radius);
            int cw = chevron ? Theme.D(12) : 0;
            Theme.DrawMixed(g, Text, Font, new Rectangle(0, 0, Width - cw, Height - 1), fore, 0);
            if (chevron)
            {
                Size ts = Theme.MeasureMixed(Text, Font);
                float cx = (Width - cw + ts.Width) / 2f + Theme.D(8), cy = Height / 2f, k = Theme.D(3);
                using (Pen pen = new Pen(fore, Theme.D(2) * 0.7f))
                {
                    pen.StartCap = pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                    g.DrawLines(pen, new PointF[] { new PointF(cx - k, cy - k / 2), new PointF(cx, cy + k / 2), new PointF(cx + k, cy - k / 2) });
                }
            }
        }
    }

    // 角丸の入力欄（枠なし TextBox を中に置く）。検索用（虫めがね・消去ボタン）と入力エラー表示あり
    public class FieldBox : Panel
    {
        public readonly TextBox Box = new TextBox();
        public bool Search;
        bool invalid;
        public bool Invalid { get { return invalid; } set { if (invalid != value) { invalid = value; Invalidate(); } } }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        public FieldBox(HorizontalAlignment align)
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            BackColor = Theme.Card;
            Box.BorderStyle = BorderStyle.None;
            Box.BackColor = Theme.Fill;
            Box.ForeColor = Theme.LabelColor;
            Box.Font = Theme.Body;
            Box.TextAlign = align;
            Controls.Add(Box);
            Height = Theme.D(28);
            Margin = new Padding(0, Theme.D(5), 0, Theme.D(5));
            Box.EnabledChanged += delegate { Box.BackColor = Theme.Fill; Invalidate(); };
            Box.HandleCreated += delegate { ApplyPlaceholder(); };
            Box.GotFocus += delegate { Invalidate(); };
            Box.LostFocus += delegate { Invalidate(); };
            Box.TextChanged += delegate { if (Search) { PerformLayout(); Invalidate(); } };
            // Enter と Esc で Windows の警告音が鳴らないように
            Box.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; if (!Search) Box.SelectAll(); } else if (e.KeyCode == Keys.Escape) e.SuppressKeyPress = true; };
            Cursor = Cursors.IBeam;
        }

        public void SetPlaceholder(string text)
        {
            placeholder = text;
            if (Box.IsHandleCreated) ApplyPlaceholder();
        }
        string placeholder;    // 入力欄が画面に出るとき（作り直されたときも）に付ける
        void ApplyPlaceholder()
        {
            try { if (placeholder != null && Environment.OSVersion.Platform == PlatformID.Win32NT) SendMessage(Box.Handle, 0x1501, (IntPtr)1, placeholder); } catch { }
        }

        // 消去ボタンは、見た目より広い範囲で押せる
        bool OnClear(Point p) { return Search && Box.Text.Length > 0 && Rectangle.Inflate(ClearRect, Theme.D(6), Theme.D(6)).Contains(p); }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Cursor want = OnClear(e.Location) ? Cursors.Default : Cursors.IBeam;
            if (Cursor != want) Cursor = want;
        }

        Rectangle ClearRect { get { int s = Theme.D(16); return new Rectangle(Width - s - Theme.D(7), (Height - s) / 2, s, s); } }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int left = Theme.D(Search ? 28 : 9);
            int right = Theme.D(Search && Box.Text.Length > 0 ? 28 : 9);
            Box.SetBounds(left, (Height - Box.Height) / 2, Math.Max(10, Width - left - right), Box.Height);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && OnClear(e.Location)) Box.Text = "";
            Box.Focus();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 2, Height - 2);
            float radius = Theme.D(Search ? 14 : 7);
            using (GraphicsPath p = Theme.Round(r, radius))
            {
                using (SolidBrush b = new SolidBrush(Theme.Fill)) g.FillPath(b, p);
                if (Theme.HighContrast) using (Pen pen = new Pen(Theme.LabelColor)) g.DrawPath(pen, p);
            }
            if (invalid)
                Theme.DrawRing(g, r, radius, Theme.Red);
            else if (Box.Focused) Theme.DrawFocusRing(g, r, radius);
            if (Search)
            {
                float s = Theme.D(9), cx = Theme.D(10), cy = (Height - s) / 2f - Theme.D(1);
                using (Pen pen = new Pen(Theme.Secondary, Theme.D(2) * 0.8f))
                {
                    g.DrawEllipse(pen, cx, cy, s, s);
                    g.DrawLine(pen, cx + s * 0.85f, cy + s * 0.85f, cx + s * 1.35f, cy + s * 1.35f);
                }
                if (Box.Text.Length > 0)
                {
                    Rectangle c = ClearRect;
                    using (SolidBrush b = new SolidBrush(Theme.Placeholder)) g.FillEllipse(b, c);
                    using (Pen pen = new Pen(Theme.Fill, Theme.D(2) * 0.75f))
                    {
                        float m = c.Width * 0.32f;
                        g.DrawLine(pen, c.X + m, c.Y + m, c.Right - m, c.Bottom - m);
                        g.DrawLine(pen, c.Right - m, c.Y + m, c.X + m, c.Bottom - m);
                    }
                }
            }
        }
    }

    // タブ（macOS のタブビューの見出し。セグメント型で、キーボードの左右キーでも切り替え）
    public class Segmented : Control
    {
        public string[] Items;
        int selected;
        public event EventHandler SelectedChanged;
        public int SelectedIndex
        {
            get { return selected; }
            set { selected = value; Invalidate(); if (SelectedChanged != null) SelectedChanged(this, EventArgs.Empty); }
        }
        public Segmented(params string[] items)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            Items = items;
            Font = Theme.Body;
            Height = Theme.D(28);
            AccessibleRole = AccessibleRole.PageTabList;
            int w = 0;
            foreach (string s in items) w = Math.Max(w, Theme.MeasureMixed(s, Theme.BodyBold).Width);
            Width = (w + Theme.D(28)) * items.Length + Theme.D(4); // 各セグメントは同じ幅
        }
        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Left && selected > 0) SelectedIndex = selected - 1;
            if (e.KeyCode == Keys.Right && selected < Items.Length - 1) SelectedIndex = selected + 1;
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            int i = Math.Max(0, Math.Min(Items.Length - 1, (int)((e.X - Theme.D(2)) / ((Width - Theme.D(4)) / (float)Items.Length))));
            if (e.Button == MouseButtons.Left && i != selected) SelectedIndex = i;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            // 下半分は、重なっている枠の色にする（四隅に四角い背景が見えないように）
            using (SolidBrush b = new SolidBrush(Theme.Card)) g.FillRectangle(b, 0, Height / 2, Width, Height);
            using (Pen pen = new Pen(Theme.CardBorder)) g.DrawLine(pen, 0, Height / 2, Width, Height / 2);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF all = new RectangleF(0.5f, 0.5f, Width - 2, Height - 2);
            using (GraphicsPath p = Theme.Round(all, all.Height / 2))
            {
                using (SolidBrush b = new SolidBrush(Theme.Fill)) g.FillPath(b, p);
                if (Theme.HighContrast) using (Pen pen = new Pen(Theme.LabelColor)) g.DrawPath(pen, p);
            }
            float w = (Width - Theme.D(4)) / (float)Items.Length;
            for (int i = 0; i < Items.Length; i++)
            {
                RectangleF r = new RectangleF(Theme.D(2) + w * i, Theme.D(2), w, Height - Theme.D(4) - 1);
                bool sel = i == selected;
                if (sel)
                {
                    using (GraphicsPath p = Theme.Round(r, r.Height / 2))
                    using (SolidBrush b = new SolidBrush(Theme.AccentFill)) g.FillPath(b, p);
                }
                else if (i > 0 && i != selected + 1)
                    using (Pen pen = new Pen(Theme.Separator))
                        g.DrawLine(pen, r.X, r.Y + Theme.D(6), r.X, r.Bottom - Theme.D(6));
                Color fore = sel ? (Theme.HighContrast ? SystemColors.HighlightText : Color.White) : Theme.LabelColor;
                Theme.DrawMixed(g, Items[i], sel ? Theme.BodyBold : Theme.Body, Rectangle.Round(r), fore, 0);
            }
            if (Focused && ShowFocusCues) Theme.DrawFocusRing(g, all, all.Height / 2);
        }
    }

    // 上下中央をそろえて描くラベル
    public class MixLabel : Label
    {
        bool dot;
        // 変更した項目の印（左にアクセントカラーの点）
        public bool Dot
        {
            get { return dot; }
            set { if (dot == value) return; dot = value; if (AutoSize) Size = GetPreferredSize(Size.Empty); else if (Parent is FormRow) Parent.PerformLayout(); Invalidate(); }
        }
        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            if (!AutoSize && Parent is FormRow) Parent.PerformLayout();
            Invalidate();
        }
        int DotSpace { get { return dot ? Theme.D(13) : 0; } }

        // 項目名の後ろの「？」。カーソルを乗せると説明を出す
        string helpText, helpTitle;
        bool helpHover;
        public void SetHelp(string title, string text)
        {
            helpTitle = title; helpText = text;
            AccessibleDescription = text;
            if (AutoSize) Size = GetPreferredSize(Size.Empty); else if (Parent is FormRow) Parent.PerformLayout();
            Invalidate();
        }
        public bool HasHelp { get { return helpText != null; } }
        int HelpSpace { get { return helpText == null ? 0 : Theme.D(21); } }
        Rectangle TextRect { get { return new Rectangle(Padding.Left + DotSpace + 2, Padding.Top, Width - Padding.Horizontal - DotSpace - 2 - HelpSpace, Height - Padding.Vertical); } }
        public Rectangle HelpRect
        {
            get
            {
                if (helpText == null) return Rectangle.Empty;
                Rectangle r = TextRect;
                int tw = Math.Min(Theme.MeasureMixed(Text, Font).Width, Math.Max(0, r.Width));
                int d = Theme.D(15);
                return new Rectangle(r.X + tw + Theme.D(5), r.Y + (r.Height - d) / 2, d, d);
            }
        }
        void UpdateHelpHover(Point p)
        {
            bool h = helpText != null && Rectangle.Inflate(HelpRect, Theme.D(3), Theme.D(3)).Contains(p);
            if (h == helpHover) return;
            helpHover = h;
            Invalidate();
            if (h) ShowHelp();
        }
        void ShowHelp() { HelpPopup.ShowFor(this, HelpRect, helpTitle, helpText, delegate { helpHover = false; Invalidate(); }); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); UpdateHelpHover(e.Location); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (helpHover) ShowHelp(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); UpdateHelpHover(new Point(-100, -100)); }

        public MixLabel()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
        }
        public override Size GetPreferredSize(Size proposed)
        {
            Size s = Theme.MeasureMixed(Text, Font);
            return new Size(s.Width + Padding.Horizontal + 3 + DotSpace + HelpSpace, s.Height + Padding.Vertical);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            Rectangle r = TextRect;
            if (helpText != null)
            {
                Theme.DrawHelpMark(e.Graphics, HelpRect, helpHover ? Theme.AccentText : Theme.Secondary);
            }
            if (dot)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                float d = Theme.D(7);
                using (SolidBrush b = new SolidBrush(Theme.AccentText))
                    e.Graphics.FillEllipse(b, Padding.Left, Padding.Top + (Height - Padding.Vertical - d) / 2f, d, d);
            }
            int align = TextAlign == ContentAlignment.MiddleCenter || TextAlign == ContentAlignment.TopCenter ? 0
                : (TextAlign == ContentAlignment.MiddleRight || TextAlign == ContentAlignment.TopRight ? 1 : -1);
            Color c = Enabled ? ForeColor : Theme.Mix(BackColor, ForeColor, 0.5);
            e.Graphics.SetClip(new Rectangle(r.X - 2, r.Y, r.Width + 2, r.Height));   // 左端の文字（A や 6）が欠けないように
            Theme.DrawMixed(e.Graphics, Theme.Fit(Text, Font, r.Width + 1), Font, r, c, align);
        }
    }

    // ---------------------------------------------------------------
    // 説明のポップオーバー（「？」にカーソルを乗せている間だけ出す。フォーカスは奪わない）
    // ---------------------------------------------------------------
    public class HelpPopup : Form
    {
        static HelpPopup inst;
        Control owner;
        Rectangle anchor;      // owner の中の「？」の位置
        Action closed;
        string title;
        List<string> lines = new List<string>();
        int lineH, titleH;
        readonly Timer watch = new Timer();

        HelpPopup()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            watch.Interval = 120;
            watch.Tick += delegate
            {
                // カーソルが「？」から離れたら、またはウインドウが隠れたら閉じる
                bool keep = owner != null && owner.Visible && owner.IsHandleCreated && owner.FindForm() != null && owner.FindForm().Visible
                    && Rectangle.Inflate(owner.RectangleToScreen(anchor), Theme.D(4), Theme.D(4)).Contains(Cursor.Position);
                if (!keep) HideNow();
            };
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x80 | 0x8;   // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST
                cp.ClassStyle |= 0x20000;                // CS_DROPSHADOW
                return cp;
            }
        }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.ApplyWindowTheme(this); }

        int PadX { get { return Theme.D(14); } }
        int PadY { get { return Theme.D(11); } }

        public static void ShowFor(Control owner, Rectangle anchor, string title, string text, Action closed)
        {
            if (inst == null || inst.IsDisposed) inst = new HelpPopup();
            if (inst.owner != null && (inst.owner != owner || inst.anchor != anchor) && inst.closed != null) inst.closed();
            inst.Open(owner, anchor, title, text, closed);
        }

        void Open(Control o, Rectangle anc, string t, string text, Action onClosed)
        {
            owner = o; anchor = anc; title = t; closed = onClosed;
            int maxW = Theme.D(330);
            lines = Theme.Wrap(text, Theme.Subheadline, maxW);
            lineH = (int)Math.Ceiling(Theme.Subheadline.GetHeight(Theme.DpiY) * 1.22f);
            titleH = string.IsNullOrEmpty(title) ? 0 : (int)Math.Ceiling(Theme.BodyBold.GetHeight(Theme.DpiY) * 1.3f);
            int w = string.IsNullOrEmpty(title) ? 0 : Theme.MeasureMixed(title, Theme.BodyBold).Width;
            foreach (string l in lines) w = Math.Max(w, Theme.MeasureMixed(l, Theme.Subheadline).Width);
            Size sz = new Size(Math.Min(maxW, w) + PadX * 2 + 2, titleH + lines.Count * lineH + PadY * 2);
            BackColor = Theme.Menu;

            Rectangle a = o.RectangleToScreen(anc);
            Rectangle wa = Screen.FromPoint(a.Location).WorkingArea;
            int x = a.X - Theme.D(14), y = a.Bottom + Theme.D(6);
            if (y + sz.Height > wa.Bottom) y = a.Top - Theme.D(6) - sz.Height;
            x = Math.Max(wa.Left + Theme.D(4), Math.Min(x, wa.Right - sz.Width - Theme.D(4)));
            Bounds = new Rectangle(x, y, sz.Width, sz.Height);
            Invalidate();
            if (!Visible) Show();
            watch.Start();
        }

        void HideNow()
        {
            watch.Stop();
            if (Visible) Hide();
            Action c = closed;
            owner = null; closed = null;
            if (c != null) c();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Menu);
            using (Pen p = new Pen(Theme.HighContrast ? Theme.LabelColor : Theme.MenuBorder)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            int y = PadY;
            if (titleH > 0)
            {
                Theme.DrawMixed(g, title, Theme.BodyBold, new Rectangle(PadX, y, Width - PadX * 2, titleH), Theme.LabelColor, -1);
                y += titleH;
            }
            bool meta = false;
            foreach (string l in lines)
            {
                if (l.StartsWith("キー: ") || l.StartsWith("コマンド: ")) meta = true;
                Theme.DrawMixed(g, l, Theme.Subheadline, new Rectangle(PadX, y, Width - PadX * 2, lineH), meta ? Theme.Secondary : Theme.LabelColor, -1);
                y += lineH;
            }
        }
    }

    // ---------------------------------------------------------------
    // ボタンの下に開くプルダウン（中に入力欄やスイッチを置ける）。外側をクリックするか Esc で閉じる
    // 中身を作り直さずに済むよう、閉じるときは隠すだけにする
    // ---------------------------------------------------------------
    public class Pulldown : Form
    {
        int hiddenAt;          // 閉じた時刻
        bool hiddenOnce;

        public Pulldown()
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false; KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            Font = Theme.Body; ForeColor = Theme.LabelColor;
            BackColor = Theme.HighContrast ? Theme.LabelColor : Theme.MenuBorder;   // 1px の縁
            Padding = new Padding(1);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80;          // WS_EX_TOOLWINDOW
                cp.ClassStyle |= 0x20000;    // CS_DROPSHADOW
                return cp;
            }
        }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.ApplyWindowTheme(this); }

        // ボタンの右端にそろえて、下に（入らなければ上に）開く
        public void ShowUnder(Control b, int width, int height)
        {
            Rectangle a = b.RectangleToScreen(b.ClientRectangle), wa = Screen.FromControl(b).WorkingArea;
            int gap = Theme.D(6), edge = Theme.D(8);
            int below = wa.Bottom - edge - (a.Bottom + gap), above = a.Top - gap - (wa.Top + edge);
            bool down = below >= Math.Min(height, Theme.D(320)) || below >= above;
            int h = Math.Min(height, down ? below : above), w = Math.Min(width, wa.Width - edge * 2);
            int x = Math.Max(wa.Left + edge, Math.Min(a.Right - w, wa.Right - edge - w));
            Bounds = new Rectangle(x, down ? a.Bottom + gap : a.Top - gap - h, w, h);
            Show(b.FindForm());
            Activate();
        }

        // ボタンを押した瞬間に呼ぶ。開いているか、この押下で閉じたばかりなら true（続けて届くクリックで開き直さない）
        public bool WasOpen { get { return Visible || (hiddenOnce && unchecked(Environment.TickCount - hiddenAt) < 300); } }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible) { hiddenAt = Environment.TickCount; hiddenOnce = true; }
        }

        public void Dismiss()
        {
            if (!Visible) return;
            Form f = Owner;
            if (f != null && ActiveForm == this) f.Activate();   // ここで OnDeactivate からも閉じる
            if (Visible) Hide();
        }

        // 中のポップアップボタンのメニューを操作している間は閉じない
        public void Watch(PopupButton p)
        {
            p.MenuClosed += delegate(object s, ToolStripDropDownClosedEventArgs e)
            {
                bool inside = e.CloseReason == ToolStripDropDownCloseReason.ItemClicked || e.CloseReason == ToolStripDropDownCloseReason.Keyboard || Bounds.Contains(Cursor.Position);
                if (!IsHandleCreated) return;
                BeginInvoke((MethodInvoker)delegate
                {
                    if (!Visible || ActiveForm == this || AppleMenu.Open != null) return;
                    if (inside) Activate(); else Hide();
                });
            };
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (AppleMenu.Open != null || !Visible) return;
            // 切り替わりの途中で隠すと、Windows がほかのアプリを前に出してしまうので、切り替わったあとで隠す
            BeginInvoke((MethodInvoker)delegate { if (Visible && ActiveForm != this && AppleMenu.Open == null) Hide(); });
        }
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Dismiss(); }
            base.OnFormClosing(e);
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys k)
        {
            if (k == Keys.Escape) { Dismiss(); return true; }
            return base.ProcessCmdKey(ref msg, k);
        }
    }

    // ---------------------------------------------------------------
    // macOS のオーバーレイ型スクロールバー
    // 細い角丸のつまみだけを描き、スクロール中・マウスを載せたときだけ表示して、止まると消える
    // ---------------------------------------------------------------
    public class OverlayScrollBar : Control
    {
        int max, view, val;
        float alpha;
        DateTime lastActive = DateTime.MinValue;
        bool hover, dragging;
        float dragOffset;
        public event EventHandler ValueChanged;      // ユーザーの操作で値が変わった
        public Func<int[]> Source;                   // {全体, 見えている量, 位置} を返す

        static readonly Timer timer = new Timer();
        static readonly List<OverlayScrollBar> all = new List<OverlayScrollBar>();
        static int quiet;
        static OverlayScrollBar()
        {
            timer.Interval = 30;
            timer.Tick += delegate
            {
                bool busy = false;
                foreach (OverlayScrollBar b in all.ToArray()) if (b.Tick()) busy = true;
                quiet = busy ? 0 : quiet + 1;
                if (quiet > 5) timer.Stop();
            };
        }
        // 大きさや位置が変わったかもしれないときに呼ぶ。落ち着くまでのあいだだけ読みに行く
        public void Poke() { quiet = 0; if (IsHandleCreated && !timer.Enabled) timer.Start(); }

        public OverlayScrollBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Width = Theme.D(12);
            AccessibleRole = AccessibleRole.ScrollBar;
            HandleCreated += delegate { if (!all.Contains(this)) all.Add(this); lastActive = DateTime.Now.AddMilliseconds(400); Poke(); };
            HandleDestroyed += delegate { all.Remove(this); };
        }

        public bool Scrollable { get { return view > 0 && max > view; } }
        public int Value { get { return val; } }

        // 表示されたとき・スクロールしたときに少しのあいだ表示する（スクロールできることが分かるように）
        public void Wake() { lastActive = DateTime.Now; Poke(); }

        // まだ動いている（続けて呼ぶ必要がある）なら true
        bool Tick()
        {
            if (Source != null)
            {
                int[] r = Source();
                if (r != null && (r[0] != max || r[1] != view || r[2] != val))
                {
                    bool moved = r[2] != val;
                    max = r[0]; view = r[1]; val = r[2];
                    if (moved) Wake();
                    Invalidate();
                }
            }
            bool recent = (DateTime.Now - lastActive).TotalMilliseconds < 900;
            bool show = Scrollable && (hover || dragging || recent);
            float target = show ? 1f : 0f;
            if (Math.Abs(alpha - target) < 0.02f) { if (alpha != target) { alpha = target; Invalidate(); } return recent; }
            alpha += (target - alpha) * (show ? 0.55f : 0.2f); // 現れるときは速く、消えるときはゆっくり
            Invalidate();
            return true;
        }

        float Pad { get { return Theme.D(3); } }

        RectangleF ThumbRect()
        {
            float track = Height - Pad * 2;
            float h = Math.Max(Theme.D(28), track * view / Math.Max(1f, max));
            float y = Pad + (track - h) * (max - view <= 0 ? 0 : val / (float)(max - view));
            float w = (hover || dragging) ? Theme.D(8) : Theme.D(6);
            return new RectangleF(Width - w - Theme.D(3), y, w, h);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            if (!Scrollable || alpha <= 0.02f) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF t = ThumbRect();
            if (hover || dragging)
            {
                RectangleF track = new RectangleF(t.X - Theme.D(1), Pad, t.Width + Theme.D(2), Height - Pad * 2);
                using (GraphicsPath p = Theme.Round(track, track.Width / 2))
                using (SolidBrush b = new SolidBrush(Color.FromArgb((int)(alpha * (Theme.Dark ? 28 : 18)), Theme.Dark ? Color.White : Color.Black)))
                    g.FillPath(b, p);
            }
            Color c = Theme.HighContrast ? Theme.LabelColor : (Theme.Dark ? Color.White : Color.Black);
            int a = Theme.HighContrast ? 255 : (hover || dragging ? (Theme.Dark ? 150 : 125) : (Theme.Dark ? 105 : 85));
            using (GraphicsPath p = Theme.Round(t, t.Width / 2))
            using (SolidBrush b = new SolidBrush(Color.FromArgb((int)(alpha * a), c)))
                g.FillPath(b, p);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Wake(); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Wake(); Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!Scrollable || e.Button != MouseButtons.Left) return;
            RectangleF t = ThumbRect();
            if (e.Y >= t.Y && e.Y <= t.Bottom) { dragging = true; dragOffset = e.Y - t.Y; Capture = true; }
            else SetValue(val + (e.Y < t.Y ? -1 : 1) * Math.Max(1, view * 9 / 10)); // つまみの外は1ページ分
            Invalidate();
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging) return;
            RectangleF t = ThumbRect();
            float track = Height - Pad * 2 - t.Height;
            if (track <= 0) return;
            SetValue((int)Math.Round((e.Y - dragOffset - Pad) / track * (max - view)));
        }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); dragging = false; Capture = false; Wake(); Invalidate(); }

        void SetValue(int v)
        {
            v = Math.Max(0, Math.Min(max - view, v));
            if (v == val) return;
            val = v; Wake(); Invalidate();
            if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
        }
    }

    // 中身をスクロールするパネル。Windows のスクロールバーは外にはみ出させて隠し、オーバーレイ型を重ねる
    public class ScrollHost : Panel
    {
        // 選んだ部品が隠れているときだけ動かす。一覧（KeyList）は自分で動かすので、クリックで先頭へ飛ばないようにする
        class View : Panel
        {
            Control last;
            protected override Point ScrollToControl(Control c)
            {
                bool same = c == last; last = c;
                return same || c is KeyList ? DisplayRectangle.Location : base.ScrollToControl(c);
            }
            protected override void OnLeave(EventArgs e) { base.OnLeave(e); last = null; }
        }
        public readonly Panel Inner = new View();
        public readonly OverlayScrollBar Bar = new OverlayScrollBar();

        public ScrollHost(Color back)
        {
            BackColor = back;
            Inner.AutoScroll = true; Inner.BackColor = back;
            Bar.BackColor = back;
            Controls.Add(Bar); Controls.Add(Inner);
            Bar.BringToFront();
            Bar.Source = delegate
            {
                if (Inner.VerticalScroll.Visible != lastVisible) PerformLayout();
                return new int[] { Inner.DisplayRectangle.Height, Inner.ClientSize.Height, -Inner.AutoScrollPosition.Y };
            };
            Bar.ValueChanged += delegate { Inner.AutoScrollPosition = new Point(0, Bar.Value); };
            Inner.Layout += delegate { if (Inner.VerticalScroll.Visible != lastVisible) BeginLayoutLater(); Bar.Poke(); };
            // 中身が動く・伸び縮みするのは、スクロールしたときと項目が増減したとき
            Inner.ControlAdded += delegate(object s, ControlEventArgs e)
            {
                e.Control.LocationChanged += delegate { Bar.Poke(); };
                e.Control.SizeChanged += delegate { Bar.Poke(); };
            };
            Inner.ClientSizeChanged += delegate { Bar.Poke(); };
        }

        bool lastVisible, pending;
        void BeginLayoutLater()
        {
            if (pending || !IsHandleCreated) return;
            pending = true;
            BeginInvoke((MethodInvoker)delegate { pending = false; PerformLayout(); });
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            lastVisible = Inner.VerticalScroll.Visible;
            int sbw = lastVisible ? SystemInformation.VerticalScrollBarWidth : 0;
            Inner.SetBounds(0, 0, Width + sbw, Height);
            Bar.SetBounds(Width - Bar.Width, 0, Bar.Width, Height);
        }
    }

    // 表（DataGridView）用。表の右端に細いスクロールバーを置き、Windows のスクロールバーは隠す
    public class GridHost : Panel
    {
        public readonly DataGridView Grid;
        public readonly OverlayScrollBar Bar = new OverlayScrollBar();

        public GridHost(DataGridView grid)
        {
            Grid = grid;
            grid.Dock = DockStyle.None;
            BackColor = Theme.Card; Bar.BackColor = Theme.Card;
            Controls.Add(Bar); Controls.Add(grid);
            Bar.BringToFront();
            Bar.Source = delegate
            {
                ScrollBar vb = VBar;
                if (vb == null || !vb.Visible) { if (lastVisible) PerformLayout(); return new int[] { 0, 0, 0 }; }
                if (!lastVisible) PerformLayout();
                return new int[] { vb.Maximum + 1, Math.Max(1, vb.LargeChange), vb.Value };
            };
            Bar.ValueChanged += delegate { ScrollTo(Bar.Value); };
            VisibleChanged += delegate { if (Visible) Bar.Wake(); };
            grid.RowStateChanged += delegate { Bar.Poke(); };
            grid.SizeChanged += delegate { Bar.Poke(); };
            ScrollBar v = VBar;
            if (v != null) { v.ValueChanged += delegate { Bar.Poke(); }; v.VisibleChanged += delegate { Bar.Poke(); }; }
        }

        ScrollBar VBar
        {
            get { foreach (Control c in Grid.Controls) if (c is VScrollBar) return (ScrollBar)c; return null; }
        }

        bool lastVisible;
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            ScrollBar vb = VBar;
            lastVisible = vb != null && vb.Visible;
            int bw = Bar.Width;
            Grid.SetBounds(0, 0, Width - bw + (lastVisible ? vb.Width : 0), Height);
            Bar.SetBounds(Width - bw, 0, bw, Height);
        }

        void ScrollTo(int offset)
        {
            int y = 0;
            foreach (DataGridViewRow r in Grid.Rows)
            {
                if (!r.Visible) continue;
                if (y + r.Height > offset) { try { Grid.FirstDisplayedScrollingRowIndex = r.Index; } catch { } return; }
                y += r.Height;
            }
        }
    }

    // ---------------------------------------------------------------
    // ポップアップボタン（macOS の NSPopUpButton）
    // 押すとメニューが開き、今の値に ✓ が付く。今の項目がボタンの位置に重なるように開く
    // ---------------------------------------------------------------
    public class PopupButton : Control
    {
        public readonly List<string[]> Items = new List<string[]>(); // {値, 表示名}。値は "1|0" のように複数キー、"*" は「変えない」
        public bool AllowCustom;           // 「その他の値…」で自由入力できる
        public string CustomTitle = "";
        string value = "";
        bool hover, down;
        public event EventHandler ValueChanged;
        public event ToolStripDropDownClosedEventHandler MenuClosed;

        public PopupButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            Font = Theme.Body;
            Height = Theme.D(26);
            Margin = new Padding(0, Theme.D(6), 0, Theme.D(6));
            AccessibleRole = AccessibleRole.ComboBox;
        }

        public void Add(string v, string label) { Items.Add(new string[] { v, label }); }

        public string Value
        {
            get { return value; }
            set { this.value = value ?? ""; AccessibleDescription = DisplayText; FitCustom(); Invalidate(); }
        }

        // 選択肢にない値（「0.35（その他の値）」など）が矢印に重ならないように、必要なときだけ幅を広げる
        int fitW;
        void FitCustom()
        {
            if (fitW == 0) return;
            int w = fitW;
            if (MatchIndex < 0) w = Math.Max(w, Theme.MeasureMixed(DisplayText, Font).Width + Theme.D(38));
            if (w == Width) return;
            Width = w;
            if (Parent != null) Parent.PerformLayout();
        }

        // 複数キーの値どうしを比べる（"*" はどれにも合う。数値は 1 と 1.0 を同じとみなす）
        public static bool Match(string pattern, string v)
        {
            string[] a = pattern.Split('|'), b = (v ?? "").Split('|');
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] == "*" || a[i] == b[i]) continue;
                double x, y;
                if (double.TryParse(a[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out x)
                    && double.TryParse(b[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out y)
                    && Math.Abs(x - y) < 1e-9) continue;
                return false;
            }
            return true;
        }

        // "*" の部分は今の値のまま
        string Resolve(string pattern)
        {
            if (pattern.IndexOf('*') < 0) return pattern;
            string[] a = pattern.Split('|'), b = value.Split('|');
            for (int i = 0; i < a.Length; i++) if (a[i] == "*") a[i] = i < b.Length ? b[i] : "";
            return string.Join("|", a);
        }

        public int MatchIndex
        {
            get { for (int i = 0; i < Items.Count; i++) if (Match(Items[i][0], value)) return i; return -1; }
        }

        public string DisplayText
        {
            get
            {
                int i = MatchIndex;
                if (i >= 0) return Items[i][1];
                if (value.Replace("|", "").Length == 0) return "未設定";
                return value.Replace("|", " / ") + "（その他の値）";
            }
        }

        public void FitWidth()
        {
            int w = Theme.D(64);
            foreach (string[] it in Items) w = Math.Max(w, Theme.MeasureMixed(it[1], Font).Width);
            Width = fitW = w + Theme.D(38);
            FitCustom();
        }

        void Choose(string pattern)
        {
            string v = Resolve(pattern);
            if (v == value) return;
            Value = v;
            if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
        }

        public void ShowMenu()
        {
            if (!Enabled || Items.Count == 0) return;
            ContextMenuStrip m = AppleMenu.Create();
            int cur = MatchIndex;
            for (int i = 0; i < Items.Count; i++)
            {
                string pat = Items[i][0];
                ToolStripMenuItem mi = new ToolStripMenuItem(Items[i][1]);
                mi.Checked = i == cur;
                mi.Click += delegate { Choose(pat); };
                m.Items.Add(mi); AppleMenu.Style(mi);
            }
            if (AllowCustom)
            {
                m.Items.Add(new ToolStripSeparator());
                ToolStripMenuItem other = new ToolStripMenuItem("その他の値…");
                other.Checked = cur < 0 && value.Length > 0;
                other.Click += delegate
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        string v = AppleAlert.AskNumber(FindForm(), CustomTitle, "ゲームの選択肢にない値も入力できます。", value);
                        if (v != null) Choose(v);
                    });
                };
                m.Items.Add(other); AppleMenu.Style(other);
            }
            m.MinimumSize = new Size(Width + Theme.D(16), 0);
            AppleMenu.Track(m, this);
            m.Closed += delegate(object s, ToolStripDropDownClosedEventArgs e)
            {
                down = false; Invalidate(); BeginInvoke((MethodInvoker)delegate { m.Dispose(); });
                if (MenuClosed != null) MenuClosed(this, e);
            };
            // 今の項目がボタンの文字の位置に重なるように開く（macOS と同じ）
            m.PerformLayout();
            int y = Height + Theme.D(2);
            int sel = cur >= 0 ? cur : (AllowCustom && value.Length > 0 ? m.Items.Count - 1 : -1);
            if (sel >= 0 && m.Items[sel].Bounds.Height > 0)
                y = -m.Items[sel].Bounds.Y + (Height - m.Items[sel].Bounds.Height) / 2;
            down = true; Invalidate();
            m.Show(this, new Point(-Theme.D(8) - m.Padding.Left, y));
        }

        protected override bool IsInputKey(Keys k) { return k == Keys.Up || k == Keys.Down || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Up || e.KeyCode == Keys.Down || (e.Alt && e.KeyCode == Keys.Down)) { e.Handled = true; ShowMenu(); }
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            if (!AppleMenu.PressCloses(this)) ShowMenu();
        }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Color back = Parent != null ? Parent.BackColor : Theme.Card;
            g.Clear(back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 2, Height - 2);
            float radius = Theme.D(6);
            // 本体: ライトは白＋細い枠と影、ダークは少し明るいグレー
            Color fill = Theme.Dark ? (down ? Theme.FillPressed : hover ? Theme.FillHover : Theme.Fill) : (down ? Theme.Fill : Color.White);
            if (!Theme.Dark)
                using (GraphicsPath sh = Theme.Round(new RectangleF(r.X, r.Y + Theme.D(1) * 0.7f, r.Width, r.Height), radius))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(22, 0, 0, 0))) g.FillPath(b, sh);
            using (GraphicsPath p = Theme.Round(r, radius))
            {
                using (SolidBrush b = new SolidBrush(Enabled ? fill : Theme.Mix(back, fill, 0.5))) g.FillPath(b, p);
                using (Pen pen = new Pen(Theme.HighContrast ? Theme.LabelColor : (Theme.Dark ? Theme.Mix(fill, Color.White, 0.08) : Theme.Mix(Theme.CardBorder, Color.Black, 0.04)))) g.DrawPath(pen, p);
            }
            // 右端: アクセントカラーの小さな角丸に上下のシェブロン
            float bw = Theme.D(16), m = Theme.D(3);
            RectangleF chip = new RectangleF(r.Right - bw - m, r.Y + m, bw, r.Height - m * 2);
            Color chipFill = Enabled ? (down ? Theme.AccentPressed : Theme.AccentFill) : Theme.Mix(back, Theme.Placeholder, 0.5);
            using (GraphicsPath p = Theme.Round(chip, Theme.D(4)))
            using (SolidBrush b = new SolidBrush(chipFill)) g.FillPath(b, p);
            float cx = chip.X + chip.Width / 2, cy = chip.Y + chip.Height / 2, s = Theme.D(3), gap = Theme.D(2);
            using (Pen pen = new Pen(Theme.HighContrast ? SystemColors.HighlightText : Color.White, Theme.D(2) * 0.72f))
            {
                pen.StartCap = pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                g.DrawLines(pen, new PointF[] { new PointF(cx - s, cy - gap), new PointF(cx, cy - gap - s), new PointF(cx + s, cy - gap) });
                g.DrawLines(pen, new PointF[] { new PointF(cx - s, cy + gap), new PointF(cx, cy + gap + s), new PointF(cx + s, cy + gap) });
            }
            Color fore = Enabled ? Theme.LabelColor : Theme.Mix(back, Theme.LabelColor, 0.45);
            Rectangle tr = new Rectangle(Theme.D(9), 0, (int)(chip.X - Theme.D(13)), Height - 1);
            g.SetClip(new Rectangle(tr.X - 2, tr.Y, tr.Width + 2, tr.Height));   // 左端の文字が欠けないように
            Theme.DrawMixed(g, DisplayText, Font, tr, fore, -1);
            g.ResetClip();
            if (Focused && ShowFocusCues) Theme.DrawFocusRing(g, r, radius);
        }
    }

    // ---------------------------------------------------------------
    // スライダー（macOS の NSSlider。音量など 0〜1 の値）
    // Text に値の文字列を持つので、入力欄と同じように扱える
    // ---------------------------------------------------------------
    public class AppleSlider : Control
    {
        public double Minimum = 0, Maximum = 1, Step = 0.01;
        double value;
        bool dragging;
        float grab;     // つまみの中心から、つかんだ位置までのずれ（つかんだだけで値が変わらないように）

        public AppleSlider()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            Size = new Size(Theme.D(150), Theme.D(26));
            Margin = new Padding(0, Theme.D(6), 0, Theme.D(6));
            AccessibleRole = AccessibleRole.Slider;
        }

        static double Parse(string t)
        {
            double d;
            return double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d) ? d : 0;
        }

        protected override void OnTextChanged(EventArgs e)
        {
            value = Math.Max(Minimum, Math.Min(Maximum, Parse(Text)));
            AccessibleValue = Math.Round(value * 100) + "%";
            Invalidate();
            base.OnTextChanged(e);
        }
        string accValue;
        string AccessibleValue { get { return accValue; } set { accValue = value; AccessibleDescription = value; } }

        void SetFromUser(double v)
        {
            v = Math.Max(Minimum, Math.Min(Maximum, Math.Round(v / Step) * Step));
            if (Math.Abs(v - value) < 1e-9 && Text.Length > 0) return;
            Text = v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        }

        float KnobD { get { return Theme.D(18); } }
        RectangleF Track { get { float k = KnobD; return new RectangleF(k / 2, Height / 2f - Theme.D(2), Width - k - 1, Theme.D(4)); } }
        float KnobX { get { return Track.X + Track.Width * (float)((value - Minimum) / (Maximum - Minimum)); } }
        double ValueAt(int x) { RectangleF t = Track; return Minimum + (Maximum - Minimum) * Math.Max(0, Math.Min(1, (x - t.X) / t.Width)); }

        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button != MouseButtons.Left) return; Focus(); dragging = true; Capture = true; float d = e.X - KnobX; grab = Math.Abs(d) <= KnobD / 2 ? d : 0; if (grab == 0) SetFromUser(ValueAt(e.X)); Invalidate(); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (dragging) SetFromUser(ValueAt((int)Math.Round(e.X - grab))); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); dragging = false; Capture = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            double big = (Maximum - Minimum) / 10;
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Down) SetFromUser(value - Step);
            else if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Up) SetFromUser(value + Step);
            else if (e.KeyCode == Keys.PageDown) SetFromUser(value - big);
            else if (e.KeyCode == Keys.PageUp) SetFromUser(value + big);
            else if (e.KeyCode == Keys.Home) SetFromUser(Minimum);
            else if (e.KeyCode == Keys.End) SetFromUser(Maximum);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Color back = Parent != null ? Parent.BackColor : Theme.Card;
            g.Clear(back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF t = Track;
            float frac = (float)((value - Minimum) / (Maximum - Minimum));
            using (GraphicsPath p = Theme.Round(t, t.Height / 2))
            using (SolidBrush b = new SolidBrush(Theme.TrackOff)) g.FillPath(b, p);
            RectangleF on = new RectangleF(t.X, t.Y, Math.Max(t.Height, t.Width * frac), t.Height);
            using (GraphicsPath p = Theme.Round(on, t.Height / 2))
            using (SolidBrush b = new SolidBrush(Enabled ? Theme.AccentFill : Theme.Mix(back, Theme.Placeholder, 0.5))) g.FillPath(b, p);
            float k = KnobD, x = t.X + t.Width * frac - k / 2, y = (Height - k) / 2f;
            using (SolidBrush sh = new SolidBrush(Color.FromArgb(Theme.Dark ? 90 : 50, 0, 0, 0))) g.FillEllipse(sh, x, y + Theme.D(1) * 0.6f, k, k);
            using (SolidBrush kb = new SolidBrush(dragging ? Color.FromArgb(240, 240, 240) : Color.White)) g.FillEllipse(kb, x, y, k, k);
            using (Pen pen = new Pen(Color.FromArgb(Theme.Dark ? 0 : 30, 0, 0, 0))) g.DrawEllipse(pen, x, y, k, k);
            if (Focused && ShowFocusCues) Theme.DrawFocusRing(g, new RectangleF(x - 1, y - 1, k + 2, k + 2), (k + 2) / 2);
        }
    }

    // ---------------------------------------------------------------
    // メニュー（角丸・選択中の項目はアクセントカラー・✓ 付き）
    // ---------------------------------------------------------------
    public static class AppleMenu
    {
        public static ContextMenuStrip Open;   // 今開いているメニュー
        static Control openFor, closedFor; static int closedAt; static bool closedByPress;
        // この押下がメニューを閉じるためのものなら true（同じ押下で開き直さない）。マウスを押した瞬間に呼ぶ
        // 閉じたときにこのボタンの上でマウスが押されていれば、続いて届く押下がそれ。描き直しに時間がかかっても見分けられるように、長めに待つ
        public static bool PressCloses(Control c)
        {
            // 開いてすぐの押下はダブルクリックとして届き、Windows Forms はそれではメニューを閉じない
            if (Open != null && openFor == c) { Open.Close(); return true; }
            bool r = closedFor == c && unchecked(Environment.TickCount - closedAt) < (closedByPress ? 3000 : 150);
            closedFor = null;
            return r;
        }
        public static void Track(ContextMenuStrip m, Control c)
        {
            openFor = c;
            m.Closed += delegate(object s, ToolStripDropDownClosedEventArgs e)
            {
                if (e.CloseReason != ToolStripDropDownCloseReason.AppClicked && e.CloseReason != ToolStripDropDownCloseReason.AppFocusChange) return;
                closedFor = c; closedAt = Environment.TickCount;
                closedByPress = Control.MouseButtons != MouseButtons.None && c.RectangleToScreen(c.ClientRectangle).Contains(Cursor.Position);
            };
        }

        public static ContextMenuStrip Create()
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.Renderer = new AppleMenuRenderer();
            m.Font = Theme.Body;
            m.BackColor = Theme.Menu; m.ForeColor = Theme.LabelColor;
            m.ShowImageMargin = false; m.ShowCheckMargin = true;
            m.Padding = new Padding(0, Theme.D(5), 0, Theme.D(5));
            m.DropShadowEnabled = true;
            m.HandleCreated += delegate { Theme.ApplyWindowTheme(m); };
            m.Opened += delegate { Open = m; };
            m.Closed += delegate { if (Open == m) Open = null; };
            m.ItemAdded += delegate(object s, ToolStripItemEventArgs e) { Style(e.Item); };
            return m;
        }
        public static void Style(ToolStripItem it)
        {
            it.ForeColor = Theme.LabelColor; it.BackColor = Theme.Menu;
            if (it is ToolStripMenuItem) { it.Padding = new Padding(0, Theme.D(2), Theme.D(14), Theme.D(2)); it.Font = Theme.Body; }
        }
    }

    public class AppleMenuRenderer : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using (SolidBrush b = new SolidBrush(Theme.Menu)) e.Graphics.FillRectangle(b, e.AffectedBounds);
        }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            Rectangle r = new Rectangle(0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
            using (Pen p = new Pen(Theme.HighContrast ? Theme.LabelColor : Theme.MenuBorder)) e.Graphics.DrawRectangle(p, r);
        }
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF r = new RectangleF(Theme.D(5), 0, e.Item.Width - Theme.D(10), e.Item.Height);
            using (GraphicsPath p = Theme.Round(r, Theme.D(4)))
            using (SolidBrush b = new SolidBrush(Theme.AccentFill)) g.FillPath(b, p);
        }
        static Color TextColor(ToolStripItem it)
        {
            if (!it.Enabled) return Theme.Placeholder;
            if (it.Selected) return Theme.HighContrast ? SystemColors.HighlightText : Color.White;
            return Theme.LabelColor;
        }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            Rectangle r = new Rectangle(e.TextRectangle.X, 0, e.Item.Width - e.TextRectangle.X, e.Item.Height);
            Theme.DrawMixed(e.Graphics, e.Text, e.TextFont ?? Theme.Body, r, TextColor(e.Item), -1);
        }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = e.ImageRectangle;
            float cx = r.X + r.Width / 2f + Theme.D(2), cy = e.Item.Height / 2f, s = Theme.D(4);
            using (Pen p = new Pen(TextColor(e.Item), Theme.D(2) * 0.8f))
            {
                p.StartCap = p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
                g.DrawLines(p, new PointF[] { new PointF(cx - s, cy), new PointF(cx - s * 0.3f, cy + s * 0.75f), new PointF(cx + s, cy - s * 0.9f) });
            }
        }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (Pen p = new Pen(Theme.Separator)) e.Graphics.DrawLine(p, Theme.D(12), y, e.Item.Width - Theme.D(12), y);
        }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { }
    }

    // ---------------------------------------------------------------
    // ツールチップ（テーマに合わせた色）
    // ---------------------------------------------------------------
    public class ThemedTip : ToolTip
    {
        public ThemedTip()
        {
            OwnerDraw = true;
            InitialDelay = 800; ReshowDelay = 100; AutoPopDelay = 12000;
            Popup += delegate(object s, PopupEventArgs e)
            {
                string t = GetToolTip(e.AssociatedControl);
                Size sz = Theme.MeasureMixed(t, Theme.Subheadline);
                e.ToolTipSize = new Size(sz.Width + Theme.D(14), sz.Height + Theme.D(8));
            };
            Draw += delegate(object s, DrawToolTipEventArgs e)
            {
                Color back = Theme.Dark ? Color.FromArgb(52, 52, 54) : Color.FromArgb(252, 252, 252);
                using (SolidBrush b = new SolidBrush(back)) e.Graphics.FillRectangle(b, e.Bounds);
                using (Pen p = new Pen(Theme.HighContrast ? Theme.LabelColor : Theme.MenuBorder))
                    e.Graphics.DrawRectangle(p, new Rectangle(0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1));
                Theme.DrawMixed(e.Graphics, e.ToolTipText, Theme.Subheadline, e.Bounds, Theme.LabelColor, 0);
            };
        }
    }

    // ---------------------------------------------------------------
    // 開閉ボタン（macOS のディスクロージャー。シェブロン＋ラベル）
    // ---------------------------------------------------------------
    public class DisclosureButton : Control
    {
        bool expanded, hover;
        readonly Press press;
        public event EventHandler Toggled;
        public DisclosureButton(string text)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            Text = text;
            Font = Theme.Body;
            AccessibleRole = AccessibleRole.PushButton;
            Size s = Theme.MeasureMixed(text, Font);
            Size = new Size(s.Width + Theme.D(26), Theme.D(26));
            press = new Press(this);
        }
        public bool Expanded { get { return expanded; } set { expanded = value; AccessibleDescription = value ? "開いています" : "閉じています"; Invalidate(); } }
        void Toggle() { Expanded = !expanded; if (Toggled != null) Toggled(this, EventArgs.Empty); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) Focus(); }
        protected override void OnMouseUp(MouseEventArgs e) { bool hit = press.Down && e.Button == MouseButtons.Left; base.OnMouseUp(e); if (hit) Toggle(); }   // ほかのボタンと同じく、離したときに動かす
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { e.Handled = true; Toggle(); } }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color c = hover || press.Down ? Theme.LabelColor : Theme.Secondary;
            if (press.Down)
                using (GraphicsPath p = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 2, Height - 2), Theme.D(6)))
                using (SolidBrush b = new SolidBrush(Theme.Fill)) g.FillPath(b, p);
            float cx = Theme.D(8), cy = Height / 2f, s = Theme.D(4) * 0.9f;
            using (Pen p = new Pen(c, Theme.D(2) * 0.8f))
            {
                p.StartCap = p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
                if (expanded) g.DrawLines(p, new PointF[] { new PointF(cx - s, cy - s / 2), new PointF(cx, cy + s / 2), new PointF(cx + s, cy - s / 2) });
                else g.DrawLines(p, new PointF[] { new PointF(cx - s / 2, cy - s), new PointF(cx + s / 2, cy), new PointF(cx - s / 2, cy + s) });
            }
            Theme.DrawMixed(g, Text, Font, new Rectangle(Theme.D(18), 0, Width - Theme.D(18), Height - 1), c, -1);
            if (Focused && ShowFocusCues) Theme.DrawFocusRing(g, new RectangleF(1, 1, Width - 3, Height - 3), Theme.D(5));
        }
    }

    // 折り返して描く文章（日本語は文字単位、英単語は単語単位で折り返す）
    public class WrapLabel : Control, IHeightFor
    {
        public int Align = -1; // -1=左, 0=中央
        List<string> lines = new List<string>();
        int lineH;
        public WrapLabel(string text, Font font, Color color)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            Text = text; Font = font; ForeColor = color;
        }
        string wrapText; int wrapW = -1;
        public int HeightFor(int width)
        {
            if (width == wrapW && Text == wrapText) return lines.Count * lineH;
            wrapW = width; wrapText = Text;
            lines = Theme.Wrap(Text ?? "", Font, width);
            lineH = (int)Math.Ceiling(Font.GetHeight(Theme.DpiY) * 1.12f);
            return lines.Count * lineH;
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); HeightFor(Width); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent != null ? Parent.BackColor : BackColor);
            for (int i = 0; i < lines.Count; i++)
                Theme.DrawMixed(e.Graphics, lines[i], Font, new Rectangle(Align < 0 ? 2 : 0, i * lineH, Width, lineH), ForeColor, Align);
        }
    }

    // ---------------------------------------------------------------
    // アラート（macOS 11 以降の中央寄せのアラート。アイコン・太字のタイトル・説明・具体的な動詞のボタン）
    // ---------------------------------------------------------------
    public enum AlertIcon { App, Caution }

    public class AppleAlert : Form
    {
        public int Result = -1;
        int cancelIndex = -1;
        readonly AlertIcon icon;
        FieldBox input;
        Func<string, string> validate;
        WrapLabel errorLabel;
        public string InputText { get { return input != null ? input.Box.Text.Trim() : null; } }

        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; } // 影
        }

        // buttons: 左から右（2つまで横並び）または上から下（3つ以上は縦に積む）。既定のボタンはアクセントカラー
        public AppleAlert(AlertIcon icon, string title, string message, string[] buttons, int defaultIndex, int cancelIndex, int destructiveIndex, string inputInitial)
        {
            this.icon = icon;
            this.cancelIndex = cancelIndex;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            KeyPreview = true;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Dark ? Color.FromArgb(50, 50, 52) : Color.FromArgb(246, 246, 246);
            Font = Theme.Body;
            Text = title;
            int W = Theme.D(276), pad = Theme.D(18);
            int y = Theme.D(20);
            int iconSize = Theme.D(56);
            Panel iconBox = new Panel(); iconBox.SetBounds((W - iconSize) / 2, y, iconSize, iconSize); iconBox.BackColor = BackColor;
            iconBox.Paint += delegate(object s, PaintEventArgs e) { DrawIcon(e.Graphics, new Rectangle(0, 0, iconSize, iconSize)); };
            Controls.Add(iconBox);
            y += iconSize + Theme.D(12);
            WrapLabel t = new WrapLabel(title, Theme.Headline, Theme.LabelColor); t.Align = 0; t.BackColor = BackColor;
            int th = t.HeightFor(W - pad * 2); t.SetBounds(pad, y, W - pad * 2, th); Controls.Add(t);
            y += th + Theme.D(6);
            if (!string.IsNullOrEmpty(message))
            {
                WrapLabel m = new WrapLabel(message, Theme.Subheadline, Theme.LabelColor); m.Align = message.StartsWith("1. ") ? -1 : 0;   // 手順は左にそろえる
                 m.BackColor = BackColor;
                int mh = m.HeightFor(W - pad * 2); m.SetBounds(pad, y, W - pad * 2, mh); Controls.Add(m);
                y += mh + Theme.D(6);
            }
            if (inputInitial != null)
            {
                y += Theme.D(6);
                input = new FieldBox(HorizontalAlignment.Left); input.BackColor = BackColor;
                input.Box.Font = Theme.Body;
                input.Box.Text = inputInitial;
                input.Box.AccessibleName = title;
                input.SetBounds(pad, y, W - pad * 2, Theme.D(28)); Controls.Add(input);
                y += Theme.D(28) + Theme.D(4);
                errorLabel = new WrapLabel("", Theme.Subheadline, Theme.Red); errorLabel.BackColor = BackColor; errorLabel.Align = 0;
                errorLabel.SetBounds(pad, y, W - pad * 2, 0); Controls.Add(errorLabel);
                input.Box.TextChanged += delegate { input.Invalid = false; SetError(""); };
            }
            y += Theme.D(12);
            int bh = Theme.D(28), gap = Theme.D(8);
            bool stacked = buttons.Length > 2;
            int bw = stacked ? W - pad * 2 : (W - pad * 2 - gap * (buttons.Length - 1)) / buttons.Length;
            for (int i = 0; i < buttons.Length; i++)
            {
                AppleButton b = new AppleButton(buttons[i], i == defaultIndex ? ButtonKind.Primary : ButtonKind.Secondary);
                if (i == destructiveIndex && i != defaultIndex) b.Destructive = true;
                int bx = stacked ? pad : pad + i * (bw + gap);
                int by = stacked ? y + i * (bh + gap) : y;
                b.SetBounds(bx, by, bw, bh);
                int idx = i;
                b.Click += delegate { Finish(idx); };
                Controls.Add(b);
                if (i == defaultIndex) { AcceptButton = b; if (input == null) ActiveControl = b; }   // Enter で青いボタンが押されるように
                b.TabIndex = 10 + i;
            }
            y += stacked ? buttons.Length * (bh + gap) - gap : bh;
            y += Theme.D(16);
            ClientSize = new Size(W, y);
            if (input != null) { input.TabIndex = 0; Shown += delegate { input.Box.Focus(); input.Box.SelectAll(); }; }
            HandleCreated += delegate { Theme.ApplyWindowTheme(this); };
            MouseDown += delegate(object s, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left || Environment.OSVersion.Platform != PlatformID.Win32NT) return;
                ReleaseCapture(); SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); // 背景をドラッグして動かせる
            };
            KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape && this.cancelIndex >= 0) { e.Handled = true; Finish(this.cancelIndex); }
            };
        }

        void SetError(string msg)
        {
            if (errorLabel == null) return;
            int h = msg.Length == 0 ? 0 : errorLabel.Font.Height + Theme.D(4);
            errorLabel.Text = msg;
            int diff = h - errorLabel.Height;
            if (diff == 0) { errorLabel.Invalidate(); return; }
            errorLabel.Height = h; errorLabel.HeightFor(errorLabel.Width); errorLabel.Invalidate();
            foreach (Control c in Controls) if (c is AppleButton) c.Top += diff;
            ClientSize = new Size(ClientSize.Width, ClientSize.Height + diff);
        }

        void Finish(int i)
        {
            if (input != null && i != cancelIndex && validate != null)
            {
                string err = validate(InputText);
                if (err != null) { input.Invalid = true; SetError(err); input.Box.Focus(); return; }
            }
            Result = i;
            DialogResult = DialogResult.OK;
            Close();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Pen p = new Pen(Theme.HighContrast ? Theme.LabelColor : (Theme.Dark ? Color.FromArgb(78, 78, 82) : Color.FromArgb(200, 200, 204))))
                e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }

        void DrawIcon(Graphics g, Rectangle r)
        {
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (icon == AlertIcon.Caution)
            {
                // 注意の三角形（黄色）＋右下に小さなアプリアイコン
                float m = r.Width * 0.06f;
                PointF[] tri = { new PointF(r.X + r.Width / 2f, r.Y + m), new PointF(r.Right - m, r.Bottom - m * 1.6f), new PointF(r.X + m, r.Bottom - m * 1.6f) };
                using (GraphicsPath p = new GraphicsPath())
                {
                    p.AddPolygon(tri);
                    using (Pen pen = new Pen(Color.FromArgb(255, 204, 0), r.Width * 0.09f)) { pen.LineJoin = LineJoin.Round; g.DrawPath(pen, p); }
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(255, 204, 0))) g.FillPath(b, p);
                }
                float cx = r.X + r.Width / 2f;
                using (Pen pen = new Pen(Color.FromArgb(40, 40, 40), r.Width * 0.085f))
                {
                    pen.StartCap = pen.EndCap = LineCap.Round;
                    g.DrawLine(pen, cx, r.Y + r.Height * 0.36f, cx, r.Y + r.Height * 0.6f);
                }
                using (SolidBrush b = new SolidBrush(Color.FromArgb(40, 40, 40)))
                    g.FillEllipse(b, cx - r.Width * 0.05f, r.Y + r.Height * 0.68f, r.Width * 0.1f, r.Width * 0.1f);
                int bs = (int)(r.Width * 0.42f);
                Theme.DrawAppIcon(g, new Rectangle(r.Right - bs, r.Bottom - bs, bs, bs));
            }
            else Theme.DrawAppIcon(g, r);
        }

        public static int Show(IWin32Window owner, AlertIcon icon, string title, string message, string[] buttons, int defaultIndex, int cancelIndex, int destructiveIndex)
        {
            using (AppleAlert a = new AppleAlert(icon, title, message, buttons, defaultIndex, cancelIndex, destructiveIndex, null))
            {
                a.ShowDialog(owner);
                return a.Result < 0 ? cancelIndex : a.Result;
            }
        }

        // 情報だけを伝えるアラート（ボタンは「OK」だけ）
        public static void Inform(IWin32Window owner, AlertIcon icon, string title, string message)
        {
            Show(owner, icon, title, message, new string[] { "OK" }, 0, 0, -1);
        }

        // 数値を入力してもらう（キャンセルなら null）
        public static string AskNumber(IWin32Window owner, string title, string message, string initial)
        {
            using (AppleAlert a = new AppleAlert(AlertIcon.App, title, message, new string[] { "キャンセル", "設定" }, 1, 0, -1, initial ?? ""))
            {
                a.validate = delegate(string v)
                {
                    double d;
                    if (v.Length == 0) return "値を入力してください。";
                    if (!double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d)) return "数値を入力してください。";
                    return null;
                };
                a.ShowDialog(owner);
                return a.Result == 1 ? a.InputText : null;
            }
        }
    }

    // ---------------------------------------------------------------
    // キーと値の一覧（角丸のグループの中に行を並べる）
    // 行は自分で描き、編集するときだけ入力欄を1つ重ねる（数百行あっても軽い）
    // ---------------------------------------------------------------
    public class KeyItem
    {
        public string Label;     // 左に出す名前（キー名やコマンド）
        public string Sub;       // 名前の後ろに小さく出す補足
        public string Value;     // 今の値
        public string Original;  // 読み込んだときの値
        public object Tag;
        public string Help;      // 「？」に出す説明
        public bool Changed { get { return Value != Original; } }
    }

    public class KeyList : Control, IHeightFor
    {
        public readonly List<KeyItem> Items = new List<KeyItem>();
        readonly List<KeyItem> shown = new List<KeyItem>();
        public event Action<KeyItem> ItemChanged;
        public int ValueWidth = Theme.D(130);
        public bool AlignValueLeft;
        string filter = "";
        int selected = -1;
        TextBox editor;
        KeyItem editing;
        string before;           // 編集を始める前の値（Esc で戻す）
        readonly Font latin;

        public KeyList()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            BackColor = Theme.Bg;
            Padding = new Padding(Theme.D(14), Theme.D(1), Theme.D(14), Theme.D(1));
            Margin = new Padding(0);
            latin = Theme.Body;
            AccessibleRole = AccessibleRole.List;
        }

        int RowH { get { return Theme.D(40); } }   // フォームの行（FormRow）と同じ高さ
        public int VisibleCount { get { return shown.Count; } }

        public void SetItems(IEnumerable<KeyItem> items)
        {
            editing = null; HideEditor();   // 読み込み直したので、編集中の値は捨てる
            Items.Clear(); Items.AddRange(items);
            ApplyFilter();
        }

        public void SetFilter(string q)
        {
            filter = (q ?? "").Trim();
            ApplyFilter();
        }

        void ApplyFilter()
        {
            EndEdit(true);
            shown.Clear();
            foreach (KeyItem it in Items)
                if (filter.Length == 0 || Has(it.Label, filter) || Has(it.Sub, filter) || Has(it.Value, filter)) shown.Add(it);
            selected = -1;
            if (Parent != null) Parent.PerformLayout();
            Invalidate();
        }
        static bool Has(string s, string q) { return s != null && s.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0; }

        public int HeightFor(int w) { return shown.Count == 0 ? 0 : Padding.Vertical + shown.Count * RowH + (shown.Count - 1); }

        Rectangle RowRect(int i) { return new Rectangle(Padding.Left, Padding.Top + i * (RowH + 1), Width - Padding.Horizontal, RowH); }
        Rectangle ValueRect(int i)
        {
            Rectangle r = RowRect(i);
            int h = Theme.D(26);
            return new Rectangle(r.Right - ValueWidth, r.Y + (r.Height - h) / 2, ValueWidth, h);
        }
        int RowAt(int y) { int i = (y - Padding.Top) / (RowH + 1); return y < Padding.Top || i < 0 || i >= shown.Count ? -1 : i; }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            if (shown.Count == 0) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF box = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath p = Theme.Round(box, Theme.D(10)))
            {
                using (SolidBrush b = new SolidBrush(Theme.Card)) g.FillPath(b, p);
                using (Pen pen = new Pen(Theme.CardBorder)) g.DrawPath(pen, p);
            }
            int first = Math.Max(0, RowAt(Math.Max(e.ClipRectangle.Top, Padding.Top)));
            for (int i = first; i < shown.Count; i++)
            {
                Rectangle r = RowRect(i);
                if (r.Top > e.ClipRectangle.Bottom) break;
                KeyItem it = shown[i];
                if (i > 0)
                {
                    g.SmoothingMode = SmoothingMode.None;
                    using (Pen pen = new Pen(Theme.Separator)) g.DrawLine(pen, Padding.Left, r.Top - 1, Width - 2, r.Top - 1);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                }
                if (i == selected && Focused)
                    using (GraphicsPath p = Theme.Round(new RectangleF(r.X - Theme.D(6), r.Y + 1, r.Width + Theme.D(8), r.Height - 2), Theme.D(6)))
                    using (SolidBrush b = new SolidBrush(Theme.Selection)) g.FillPath(b, p);
                Rectangle vr = ValueRect(i);
                if (it.Changed)
                {
                    float d = Theme.D(7);
                    using (SolidBrush b = new SolidBrush(Theme.AccentText)) g.FillEllipse(b, r.X, r.Y + (r.Height - d) / 2f, d, d);
                }
                RowParts rp = PartsOf(i);
                Theme.DrawMixed(g, rp.Label, Theme.Body, rp.LabelRect, Theme.LabelColor, -1);
                if (it.Help != null) Theme.DrawHelpMark(g, rp.Help, i == helpRow ? Theme.AccentText : Theme.Secondary);
                if (rp.Sub != null) Theme.DrawMixed(g, rp.Sub, Theme.Subheadline, rp.SubRect, Theme.Secondary, -1);
                RectangleF vf = new RectangleF(vr.X + 0.5f, vr.Y + 0.5f, vr.Width - 1, vr.Height - 1);
                using (GraphicsPath p = Theme.Round(vf, Theme.D(7)))
                {
                    using (SolidBrush b = new SolidBrush(Theme.Fill)) g.FillPath(b, p);
                    if (Theme.HighContrast) using (Pen pen = new Pen(Theme.LabelColor)) g.DrawPath(pen, p);
                }
                if (editing == it) { Theme.DrawFocusRing(g, vf, Theme.D(7)); continue; }   // 文字は重ねた入力欄が出す
                Rectangle tr = new Rectangle(vr.X + Theme.D(9), vr.Y, vr.Width - Theme.D(18), vr.Height);
                g.SetClip(tr);
                string v = it.Value ?? "";
                Theme.DrawMixed(g, Theme.Fit(v, Theme.Body, tr.Width), Theme.Body, tr, v.Length == 0 ? Theme.Placeholder : Theme.LabelColor, AlignValueLeft ? -1 : 1);
                g.ResetClip();
            }
        }

        // 行の中の配置（項目名・「？」・補足）。描画とマウスの判定で同じものを使う
        struct RowParts { public string Label, Sub; public Rectangle LabelRect, Help, SubRect; }
        RowParts PartsOf(int i)
        {
            RowParts p = new RowParts();
            KeyItem it = shown[i];
            Rectangle r = RowRect(i), vr = ValueRect(i);
            int x = r.X + 2 + (it.Changed ? Theme.D(13) : 0);   // MixLabel と同じ 2px の内側から
            int avail = vr.X - Theme.D(12) - x;
            int hd = Theme.D(15), helpW = it.Help != null ? Theme.D(5) + hd : 0;
            int subW = 0;
            if (!string.IsNullOrEmpty(it.Sub)) subW = Math.Min(avail / 3, Theme.MeasureMixed(it.Sub, Theme.Subheadline).Width + Theme.D(6));
            p.Label = Theme.Fit(it.Label, Theme.Body, Math.Max(0, avail - helpW - subW));
            int lw = Theme.MeasureMixed(p.Label, Theme.Body).Width;
            p.LabelRect = new Rectangle(x, r.Y, lw + 2, r.Height);
            int hx = x + lw;
            if (it.Help != null) { p.Help = new Rectangle(hx + Theme.D(5), r.Y + (r.Height - hd) / 2, hd, hd); hx = p.Help.Right; }
            if (subW > 0)
            {
                p.Sub = Theme.Fit(it.Sub, Theme.Subheadline, subW - Theme.D(6));
                p.SubRect = new Rectangle(hx + Theme.D(6), r.Y, subW, r.Height);
            }
            return p;
        }

        // ---- 「？」の説明 ----
        int helpRow = -1;
        int HelpRowAt(Point pt)
        {
            int i = RowAt(pt.Y);
            if (i < 0 || shown[i].Help == null) return -1;
            return Rectangle.Inflate(PartsOf(i).Help, Theme.D(3), Theme.D(3)).Contains(pt) ? i : -1;
        }
        void ShowHelp(int i)
        {
            helpRow = i; Invalidate();
            KeyItem it = shown[i];
            HelpPopup.ShowFor(this, PartsOf(i).Help, it.Label, it.Help, delegate { helpRow = -1; Invalidate(); });
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = HelpRowAt(e.Location);
            if (h >= 0 && h != helpRow) ShowHelp(h);
            int r = RowAt(e.Y);
            Cursor want = r >= 0 && ValueRect(r).Contains(e.Location) ? Cursors.IBeam : Cursors.Default;
            if (Cursor != want) Cursor = want;
        }

        // ---- 編集 ----
        public void BeginEdit(int i)
        {
            if (i < 0 || i >= shown.Count || !Enabled) return;
            EndEdit(true);
            selected = i;
            KeyItem item = shown[i];
            if (editor == null)
            {
                editor = new TextBox();
                editor.BorderStyle = BorderStyle.None;
                editor.BackColor = Theme.Fill; editor.ForeColor = Theme.LabelColor;
                editor.Font = latin;
                // Tab はふつうフォームが先に使ってしまうので、この欄で受け取る
                editor.PreviewKeyDown += delegate(object s, PreviewKeyDownEventArgs e) { if (e.KeyCode == Keys.Tab && !e.Control && !e.Alt) e.IsInputKey = true; };
                editor.KeyDown += delegate(object s, KeyEventArgs e)
                {
                    if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; int n = selected; EndEdit(true); Focus(); selected = n; Invalidate(); }
                    else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; EndEdit(false); Focus(); }
                    else if (e.KeyCode == Keys.Tab) { e.SuppressKeyPress = true; int n = selected + (e.Shift ? -1 : 1); EndEdit(true); if (n >= 0 && n < shown.Count) BeginEdit(n); else Focus(); }
                };
                editor.TextChanged += delegate { if (editing != null) SetValue(editing, editor.Text.Trim()); };
                editor.LostFocus += delegate { if (IsHandleCreated && !IsDisposed) BeginInvoke((MethodInvoker)delegate { if (!editor.Focused) EndEdit(true); }); };
                Controls.Add(editor);
            }
            editor.TextAlign = AlignValueLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            Rectangle vr = ValueRect(i);
            editor.Text = item.Value ?? "";
            before = item.Value; editing = item;
            editor.AccessibleName = item.Label;
            editor.SetBounds(vr.X + Theme.D(9), vr.Y + (vr.Height - editor.Height) / 2, vr.Width - Theme.D(18), editor.Height);
            ScrollToSelected();
            editor.Visible = true;
            editor.Focus();
            editor.SelectAll();
            Invalidate();
        }

        void EndEdit(bool commit)
        {
            if (editing == null) return;
            KeyItem it = editing;
            editing = null;
            HideEditor();
            if (!commit) SetValue(it, before);
            Invalidate();
        }
        // 入力中のまま隠すと、次の部品にフォーカスが移って画面が動くので、先に一覧へ戻す
        void HideEditor()
        {
            if (editor == null || !editor.Visible) return;
            if (editor.Focused) Focus();
            editor.Visible = false;
        }
        void SetValue(KeyItem it, string v)
        {
            if ((v ?? "") == (it.Value ?? "")) return;
            it.Value = v; Invalidate();
            if (ItemChanged != null) ItemChanged(it);
        }


        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int i = RowAt(e.Y);
            if (i < 0 || e.Button != MouseButtons.Left) return;
            EndEdit(true);
            selected = i;     // フォーカスを移すと、選んだ行が見えるところまで動くので、先に決める
            Focus();
            if (HelpRowAt(e.Location) == i) { ShowHelp(i); Invalidate(); return; }
            if (ValueRect(i).Contains(e.Location) || e.Clicks >= 2) BeginEdit(i);
            else Invalidate();
        }
        protected override bool IsInputKey(Keys k) { return k == Keys.Up || k == Keys.Down || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (shown.Count == 0) return;
            if (e.KeyCode == Keys.Down) { selected = Math.Min(shown.Count - 1, selected + 1); Invalidate(); ScrollToSelected(); e.Handled = true; }
            else if (e.KeyCode == Keys.Up) { selected = Math.Max(0, selected - 1); Invalidate(); ScrollToSelected(); e.Handled = true; }
            else if ((e.KeyCode == Keys.Enter || e.KeyCode == Keys.F2) && selected >= 0) { BeginEdit(selected); e.Handled = true; }
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); if (selected < 0 && shown.Count > 0) selected = 0; Invalidate(); ScrollToSelected(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        // 選んだ行が見えるように、親のスクロールを動かす
        void ScrollToSelected()
        {
            if (selected < 0) return;
            ScrollableControl sc = null;
            for (Control p = Parent; p != null; p = p.Parent) { sc = p as ScrollableControl; if (sc != null && sc.AutoScroll) break; sc = null; }
            if (sc == null) return;
            Rectangle r = RowRect(selected);
            Point top = sc.PointToClient(PointToScreen(r.Location));
            if (top.Y < 0) sc.AutoScrollPosition = new Point(0, -sc.AutoScrollPosition.Y + top.Y - Theme.D(8));
            else if (top.Y + r.Height > sc.ClientSize.Height) sc.AutoScrollPosition = new Point(0, -sc.AutoScrollPosition.Y + top.Y + r.Height - sc.ClientSize.Height + Theme.D(8));
        }
    }

    // ---------------------------------------------------------------
    // 「？」の説明（その他の項目・キー割り当て）
    // ---------------------------------------------------------------
    public static class KeyHelp
    {
        static readonly string[] Scopes = { "アイアンサイト・1 倍", "2 倍", "3 倍", "4 倍", "6 倍", "8 倍", "10 倍", "予備" };
        static readonly Dictionary<string, string> Keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "cl_gib_allow", "倒したときに肉片が飛び散る表現を許可するか。Apex ではほとんど使われていません。（名前からの推測です）" },
            { "cl_ragdoll_self_collision", "ラグドール（倒れたものの物理演算）が自分の体どうしでぶつかる計算をするか。0 にすると少し負荷が下がります。" },
            { "particle_cpu_level", "CPU で計算するエフェクト（パーティクル）の細かさ。0 が最も軽い設定です。" },
            { "r_createmodeldecals", "キャラクターや物のモデルにも弾痕などを付けるか。0 にすると少し軽くなります。" },
            { "shadow_depth_dimen_min", "スポット影の影の解像度の最小値。ゲーム内の影の詳細の設定で変わる値の一つです。" },
            { "shadow_depth_upres_factor_max", "スポット影の解像度をどこまで上げるかの上限。ゲーム内の影の詳細の設定で変わる値の一つです。" },
            { "dvs_gpuframetime_min", "適応解像度（DVS）が目標にする GPU の処理時間の下限（マイクロ秒）。ゲーム内の「適応解像度 FPS ターゲット」から決まります。" },
            { "dvs_gpuframetime_max", "適応解像度（DVS）が目標にする GPU の処理時間の上限（マイクロ秒）。これより重くなると解像度を下げます。" },
            { "volumetric_fog", "霧やもやの立体的な表現。無効にすると見通しが良くなり、負荷も下がります。" },
            { "fadeDistScale", "遠くの小物を消す距離の倍率。1.0 が標準で、小さくするほど近くで消えて軽くなります。（名前からの推測です）" },
            { "new_shadow_settings", "影の設定方式のバージョンを示す値です。ゲームが内部で使う値です。普段は変える必要はありません。" },
            { "dynamic_streaming_budget", "テクスチャを読み込む量を、空いているビデオメモリに合わせて自動で調整するか。（名前からの推測です）" },
            { "configversion", "この設定ファイルの形式のバージョンです。変えないでください。" },
            { "map_detail_level", "マップの描画の細かさに関する値です。（名前からの推測です）" },
            { "last_display_width", "前回の画面の幅。解像度を保存するとアプリが自動で合わせます。" },
            { "last_display_height", "前回の画面の高さ。解像度を保存するとアプリが自動で合わせます。" },
            { "cc_linger_time", "字幕を音のあとも表示し続ける時間（秒）。" },
            { "cc_predisplay_time", "音が鳴る前に字幕を先に出す時間（秒）。" },
            { "chroma_enable", "Razer Chroma 対応のキーボードなどのライティングをゲームに合わせて光らせます。" },
            { "func_break_max_pieces", "物が壊れたときの破片の最大数。少ないほど軽くなります。" },
            { "hdr_screenshot_directory", "HDR のスクリーンショットの保存先フォルダ。空なら既定の場所に保存します。（名前からの推測です）" },
            { "lookspring", "Source エンジンから引き継いだ古い機能で、視点を自動で水平に戻します。0 のままにしてください。" },
            { "lookstrafe", "Source エンジンから引き継いだ古い機能で、マウスの左右の動きで横に歩きます。0 のままにしてください。" },
            { "m_clamp_to_window", "マウスカーソルをゲームのウインドウの中に閉じ込めるか。（名前からの推測です）" },
            { "miles_channels", "音を出すチャンネル数（2 = ステレオ）。Miles はゲームが使っているサウンドエンジンの名前です。" },
            { "miles_dumpuploadtime", "サウンドエンジンの診断用の値です。ゲームが内部で使う値です。普段は変える必要はありません。" },
            { "miles_output_device", "音を出すデバイスの ID。ゲーム内で出力デバイスを選ぶと変わります。" },
            { "name", "プレイヤー名を保存しておく欄です。実際に表示される名前は EA アカウントの名前です。" },
            { "sound_num_speakers", "スピーカーの構成。2 がステレオ（ヘッドホンも 2）です。" },
            { "sv_specaccelerate", "観戦モードでカメラを自由に動かすときの加速。Source エンジン由来の値です。" },
            { "sv_specnoclip", "観戦モードの自由カメラで壁を通り抜けられるか。Source エンジン由来の値です。" },
            { "sv_specspeed", "観戦モードの自由カメラの速さ。Source エンジン由来の値です。" },
            { "sv_voiceenable", "ボイスチャットを使うか。0 にすると無効になります。" },
            { "ui_layout_mode", "メニュー画面の配置の種類（キーボード向けかコントローラー向けかなど）。（名前からの推測です）" },
            { "voice_input_device", "ボイスチャットに使うマイクの ID。空なら Windows の既定のマイクを使います。" },
            { "voice_modenable", "ボイスチャットの機能を使えるようにするか。" },
            { "voice_scale", "ボイスチャットで聞こえる声の音量の倍率。（名前からの推測です）" },
            { "voice_vox", "話すと自動で送信する（オープンマイク）か。0 にするとキーを押している間だけ送信します。" },
            { "VoiceChatMode", "ボイスチャットの送信の方式に関する値です。（名前からの推測です）" },
            { "cc_text_size", "字幕の文字の大きさ。" },
            { "cl_anim_always_play_nonlobby_sfx", "アニメーションの効果音をロビー以外でも常に鳴らすか。（名前からの推測です）" },
            { "cl_comms_filter", "チャットやボイスを、だれから受け取るか（-1 = 制限なし）。（名前からの推測です）" },
            { "cl_deathhints_enabled", "倒されたときにヒントを表示します。" },
            { "cl_safearea", "画面の端に余白を取り、HUD を内側に寄せます（テレビ向け）。0 で余白なし。" },
            { "closecaption", "字幕を表示します。" },
            { "communicationBlock_time_to_unblock", "チャットなどが制限されたときの解除時刻の記録です。ゲームが内部で使う値です。普段は変える必要はありません。" },
            { "CrossPlay_user_optin", "クロスプレイ（ほかの機種のプレイヤーとのマッチング）を有効にします。" },
            { "damage_indicator_style_pilot", "被弾した方向を示す表示のスタイル。" },
            { "dialogue_cat_host_flavor", "試合の実況（ホスト）の、雰囲気づくりのセリフを流すか。" },
            { "dialogue_cat_host_important", "試合の実況（ホスト）の、リングの収縮などの重要なアナウンスを流すか。" },
            { "dialogue_cat_legend_flavor", "レジェンドの雑談的なセリフを流すか。" },
            { "dialogue_cat_legend_important", "レジェンドの、敵の発見などの重要なセリフを流すか。" },
            { "dialogue_cat_ping_flavor", "ピンを出したときの、補足的なセリフを流すか。" },
            { "dialogue_cat_ping_important", "ピンを出したときの、重要なセリフを流すか。" },
            { "dialogue_cat_weapon_flavor", "武器に関する雑談的なセリフを流すか。" },
            { "eula_version_accepted", "同意した利用規約のバージョンの記録です。ゲームが内部で使う値です。普段は変える必要はありません。" },
            { "first_time_player_state", "初めてプレイしたときの案内の進み具合の記録です。ゲームが内部で使う値です。普段は変える必要はありません。" },
            { "gameCursor_Velocity", "コントローラーでメニューのカーソルを動かす速さ。" },
            { "gamepad_aim_assist_ads_high_power_scopes", "コントローラーで、高倍率サイトの ADS 中にエイムアシストを使うか。" },
            { "gamepad_aim_assist_ads_low_power_scopes", "コントローラーで、低倍率サイトの ADS 中にエイムアシストを使うか。" },
            { "gamepad_aim_assist_hip_high_power_scopes", "コントローラーで、高倍率サイトを付けた武器の腰だめ中にエイムアシストを使うか。（名前からの推測です）" },
            { "gamepad_aim_assist_hip_low_power_scopes", "コントローラーで、低倍率サイトを付けた武器の腰だめ中にエイムアシストを使うか。（名前からの推測です）" },
            { "gamepad_aim_assist_melee", "コントローラーで、近接攻撃のエイムアシストを使うか。" },
            { "gamepad_aim_speed", "コントローラーの視点移動の速さ（腰だめ）。ゲーム内の「視点感度」です。" },
            { "gamepad_button_layout", "コントローラーのボタン配置のプリセット。" },
            { "gamepad_buttons_are_southpaw", "コントローラーのボタン配置を左右入れ替えます（サウスポー）。" },
            { "gamepad_comboInputBufferTime", "コントローラーで同時押しを受け付ける時間（秒）。（名前からの推測です）" },
            { "gamepad_custom_ads_pitch", "上級者向け視点操作: ADS 中の縦の回転速度（度/秒）。" },
            { "gamepad_custom_ads_yaw", "上級者向け視点操作: ADS 中の横の回転速度（度/秒）。" },
            { "gamepad_custom_ads_turn_pitch", "上級者向け視点操作: ADS 中にスティックを倒しきったとき足される縦の速度。" },
            { "gamepad_custom_ads_turn_yaw", "上級者向け視点操作: ADS 中にスティックを倒しきったとき足される横の速度。" },
            { "gamepad_custom_ads_turn_time", "上級者向け視点操作: ADS 中の追加速度が最大になるまでの時間（秒）。" },
            { "gamepad_custom_ads_turn_delay", "上級者向け視点操作: ADS 中に追加速度がかかり始めるまでの待ち時間（秒）。" },
            { "gamepad_custom_hip_pitch", "上級者向け視点操作: 腰だめの縦の回転速度（度/秒）。" },
            { "gamepad_custom_hip_yaw", "上級者向け視点操作: 腰だめの横の回転速度（度/秒）。" },
            { "gamepad_custom_hip_turn_pitch", "上級者向け視点操作: 腰だめでスティックを倒しきったとき足される縦の速度。" },
            { "gamepad_custom_hip_turn_yaw", "上級者向け視点操作: 腰だめでスティックを倒しきったとき足される横の速度。" },
            { "gamepad_custom_hip_turn_time", "上級者向け視点操作: 腰だめの追加速度が最大になるまでの時間（秒）。" },
            { "gamepad_custom_hip_turn_delay", "上級者向け視点操作: 腰だめで追加速度がかかり始めるまでの待ち時間（秒）。" },
            { "gamepad_custom_assist_on", "上級者向け視点操作でもエイムアシストを使うか。" },
            { "gamepad_custom_assist_style", "上級者向け視点操作でのエイムアシストの方式。（名前からの推測です）" },
            { "gamepad_custom_curve", "上級者向け視点操作の反応曲線（スティックの倒し方と速さの関係）。" },
            { "gamepad_custom_deadzone_in", "上級者向け視点操作: スティックの中央の反応しない範囲。" },
            { "gamepad_custom_deadzone_out", "上級者向け視点操作: スティックの外側の、最大速度として扱う範囲。" },
            { "gamepad_custom_enabled", "コントローラーの上級者向け視点操作（ゲーム内の「詳細な視点操作」）を使います。" },
            { "gamepad_custom_pilot", "コントローラーのボタン割り当ての並び（ゲーム内でボタンを割り当てると変わります）。" },
            { "gamepad_custom_titan", "Titanfall から引き継いだ、使われていない割り当てです。ゲームが内部で使う値です。普段は変える必要はありません。" },
            { "gamepad_deadzone_index_look", "コントローラーの視点スティックのデッドゾーン（反応しない範囲）の大きさ。" },
            { "gamepad_deadzone_index_move", "コントローラーの移動スティックのデッドゾーン（反応しない範囲）の大きさ。" },
            { "gamepad_look_curve", "コントローラーの視点スティックの反応曲線のプリセット。" },
            { "gamepad_stick_layout", "コントローラーのスティックの配置（標準・サウスポーなど）。" },
            { "gamepad_toggle_ads", "コントローラーで、ADS を押している間ではなく、押すたびに切り替えます。" },
            { "gamepad_toggle_survivalSlot_to_weaponInspect", "コントローラーのサバイバルアイテムのボタンを、武器を調べる操作に切り替えるか。（名前からの推測です）" },
            { "gamepad_togglecrouch_hold", "コントローラーのしゃがみボタンの動き（押している間か、切り替えか）。" },
            { "gamepad_trigger_threshold", "コントローラーのトリガーが反応する深さ。（名前からの推測です）" },
            { "gamepad_use_per_scope_ads_settings", "コントローラーで、ADS の視点速度をサイトごとに決めるか。" },
            { "gamepad_use_per_scope_sensitivity_scalars", "コントローラーで、ADS 感度の倍率をサイトごとに決めるか。" },
            { "gamepad_use_type", "最後に使った入力機器の種類の記録です。（名前からの推測です）" },
            { "gamma_adjusted", "明るさの初期調整を済ませたかの記録です。ゲームが内部で使う値です。普段は変える必要はありません。" },
            { "hud_setting_accessibleChat", "チャットを見やすく・読み上げやすくするアクセシビリティの設定。（名前からの推測です）" },
            { "hud_setting_accolades_hudState", "試合中の称賛（アコレード）の表示のしかた。（名前からの推測です）" },
            { "hud_setting_accolades_tier_filter", "表示する称賛（アコレード）のランクの絞り込み。（名前からの推測です）" },
            { "hud_setting_aind", "HUD の表示に関する値です。（名前からの推測です）" },
            { "hud_setting_anonymousMode", "匿名モード。ほかの部隊に自分の名前を隠し、ほかのプレイヤーの名前も伏せて表示します。" },
            { "hud_setting_chainHeal", "回復アイテムを使い終わったとき、続けて同じアイテムを使います。（名前からの推測です）" },
            { "hud_setting_compactOverHeadNames", "頭上に出るプレイヤー名を小さく表示します。" },
            { "hud_setting_damageIndicatorStyle", "被弾した方向を示す表示のスタイル。" },
            { "hud_setting_damageTextStyle", "与えたダメージの数字の表示スタイル（数字を重ねる・まとめるなど）。" },
            { "hud_setting_energyAmmoDisplay", "エネルギー弾の残りの表示方法。（名前からの推測です）" },
            { "hud_setting_observerFullmapAutoZoom", "観戦中に全体マップを自動でズームします。（名前からの推測です）" },
            { "hud_setting_pingAlpha", "ピンの表示の不透明度（1.0 = 不透明）。" },
            { "hud_setting_pingDoubleTapEnemy", "ピンのボタンを素早く 2 回押すと、敵のピンを出します。" },
            { "hud_setting_showCallsigns", "プレイヤーのコールサイン（名前の横の称号など）を表示します。（名前からの推測です）" },
            { "hud_setting_showEnemyHealthBar", "敵の体力・シールドのバーを表示します。（名前からの推測です）" },
            { "hud_setting_showEnemyHighlight", "敵の輪郭のハイライトを表示します。（名前からの推測です）" },
            { "hud_setting_showHopUpPopUp", "ホップアップを拾ったときの説明を表示します。" },
            { "hud_setting_showLevelUp", "レベルアップの通知を表示します。" },
            { "hud_setting_showMedals", "メダル（試合中の実績）の通知を表示します。" },
            { "hud_setting_showMeter", "ピンや目標までの距離（メートル）を表示します。（名前からの推測です）" },
            { "hud_setting_showObituary", "キルログ（だれがだれを倒したか）を表示します。" },
            { "hud_setting_showOffscreenPortrait", "画面の外にいる味方の顔アイコンを表示します。（名前からの推測です）" },
            { "hud_setting_showTeamNamesOnMap", "マップに部隊の名前を表示します。（名前からの推測です）" },
            { "hud_setting_showTips", "ヒントを表示します。" },
            { "hud_setting_showWeaponFlyouts", "落ちている武器やアイテムの詳しい説明を表示します。（名前からの推測です）" },
            { "hud_setting_streamerMode", "ストリーマーモード。配信に映るほかのプレイヤーの名前などを隠します。" },
            { "hudchat_play_text_to_speech", "テキストチャットを音声で読み上げます。" },
            { "hudchat_visibility", "テキストチャットを表示します。" },
            { "intro_viewed", "オープニング映像を見たかの記録です。ゲームが内部で使う値です。普段は変える必要はありません。" },
            { "joy_inverty", "コントローラーの視点の上下を反転します。" },
            { "joy_rumble", "コントローラーを振動させます。" },
            { "laserSightColor", "レーザーサイトの色。赤・緑・青を 1 つの数字にまとめた値です（8421504 = 灰色 128 128 128）。" },
            { "laserSightColorCustomized", "レーザーサイトの色を変更したかの記録です。" },
            { "localClientPlayerCachedLevel", "アカウントレベルの記録です。ゲームが内部で使う値です。普段は変える必要はありません。" },
            { "mantle_boost_input_setting", "よじ登り中にジャンプして加速する操作（マントルブースト）の入力のしかた。（名前からの推測です）" },
            { "mantle_boost_ui_setting", "マントルブーストの表示のしかた。（名前からの推測です）" },
            { "menu_was_multiplayer_played_last", "前回メニューで選んでいたモードの記録です。ゲームが内部で使う値です。普段は変える必要はありません。" },
            { "miles_mix", "サウンドエンジンの音のミックスの種類。（名前からの推測です）" },
            { "mp_player_level", "プレイヤーレベルの記録です。ゲームが内部で使う値です。普段は変える必要はありません。" },
            { "noise_filter_scale", "マイクの雑音を抑える強さ。（名前からの推測です）" },
            { "party_color_enabled", "パーティーのメンバーを色分けして表示します。（名前からの推測です）" },
            { "pin_opt_in", "利用状況のデータ送信（テレメトリ）に同意しているか。" },
            { "pin_telemetry_report_date", "利用状況のデータを送った日時の記録です。ゲームが内部で使う値です。普段は変える必要はありません。" },
            { "player_setting_arsenals_maphudidentifiers", "マップ上に武器や物資の目印を出すか。（名前からの推測です）" },
            { "player_setting_damage_closes_deathbox_menu", "デスボックスを漁っているときに撃たれたら、画面を閉じます。" },
            { "player_setting_gamestateawareness_callouts", "残り部隊数などの試合の状況を音声で知らせる設定。（名前からの推測です）" },
            { "player_setting_lowammo_setting", "弾が少ないときの警告の出し方。（名前からの推測です）" },
            { "player_setting_stickysprintforward", "前に進み続けている間、スプリントを続けます。（名前からの推測です）" },
            { "player_setting_tutorialization", "チュートリアルの案内を出すか。" },
            { "player_use_prompt_enabled", "「拾う」「開ける」などの操作の案内を表示します。" },
            { "ps5_force_enable_adth", "PS5 コントローラー（DualSense）のアダプティブトリガーに関する値です。（名前からの推測です）" },
            { "ps5_trig_enable", "PS5 コントローラー（DualSense）のアダプティブトリガーを使います。" },
            { "rankedplay_display_enabled", "ランクマッチの表示に関する値です。（名前からの推測です）" },
            { "rankedplay_voice_enabled", "ランクマッチの音声に関する値です。（名前からの推測です）" },
            { "sound_musicReduced", "試合中の音楽を減らします（大事な場面だけ流す）。（名前からの推測です）" },
            { "sound_volume_sfx_observer", "観戦中の効果音の音量。" },
            { "speechtotext_disable_time", "音声のテキスト化に関する記録です。ゲームが内部で使う値です。普段は変える必要はありません。" },
            { "speechtotext_enabled", "ボイスチャットの声を文字にして表示します。" },
            { "toggle_on_jump_to_deactivate", "ジャンプしたときに、切り替え式の操作（しゃがみなど）を解除します。（名前からの推測です）" },
            { "toggle_on_jump_to_deactivate_changed", "上の設定を変更したかの記録です。ゲームが内部で使う値です。普段は変える必要はありません。" },
            { "voice_enabled", "ボイスチャットを使います。" },
            { "voice_quiet_threshold", "オープンマイクで「話している」と判断する声の大きさのしきい値。（名前からの推測です）" },
            { "weapon_setting_autocycle_on_empty", "弾が切れたら、自動でもう一方の武器に持ち替えます。" },
            { "xlog_tls_allow_vip_upload", "診断データの送信に関する値です。ゲームが内部で使う値です。普段は変える必要はありません。" },
            { "ziprail_roll_strength", "ジップラインに乗っているときに画面が傾く強さ。（名前からの推測です）" },
        };
        static readonly string[][] KeyPrefix =
        {
            new[] { "gamepad_ads_advanced_sensitivity_scalar_", "コントローラーで、サイトごとの ADS 感度の倍率（{scope}）。「サイトごとに決める」が有効のときだけ使われます。" },
            new[] { "gamepad_aim_speed_ads_", "コントローラーで、サイトごとの ADS 中の視点移動の速さ（{scope}）。-1 は腰だめと同じ速さです。" },
            new[] { "mouse_zoomed_sensitivity_scalar_", "マウスで、サイトごとの ADS 感度の倍率（{scope}）。" },
            new[] { "gamepad_custom_", "コントローラーの上級者向け視点操作の値です。" },
            new[] { "gamepad_", "コントローラーの操作に関する値です。" },
            new[] { "joy_", "コントローラーの操作に関する値です。" },
            new[] { "hud_setting_", "HUD（画面の表示）の設定です。" },
            new[] { "hudchat_", "テキストチャットの設定です。" },
            new[] { "dialogue_cat_", "流すセリフの種類の設定です。" },
            new[] { "sound_volume_", "音量の設定です（0〜1）。" },
            new[] { "sound_", "音に関する設定です。" },
            new[] { "miles_", "サウンドエンジン（Miles）の設定です。" },
            new[] { "voice", "ボイスチャットの設定です。" },
            new[] { "player_setting_", "操作や表示のゲーム内の設定です。" },
            new[] { "cl_", "表示や演出に関する設定です。" },
            new[] { "r_", "描画に関する設定です。" },
            new[] { "mat_", "描画（画質）に関する設定です。" },
            new[] { "shadow_", "影の描画に関する設定です。" },
            new[] { "csm_", "太陽の影の描画に関する設定です。" },
            new[] { "dvs_", "適応解像度（DVS）に関する設定です。" },
            new[] { "m_", "マウスに関する設定です。" },
            new[] { "mouse_", "マウスに関する設定です。" },
            new[] { "net_", "通信や性能表示に関する設定です。" },
            new[] { "cc_", "字幕に関する設定です。" },
            new[] { "ps5_", "PS5 コントローラーに関する設定です。" },
        };
        static readonly Dictionary<string, string> Binds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "weaponSelectPrimary0", "1 つ目の武器に持ち替えます。" },
            { "weaponSelectPrimary1", "2 つ目の武器に持ち替えます。" },
            { "weaponSelectPrimary2", "武器をしまいます（素手になります）。" },
            { "weaponSelectOrdnance", "グレネードを持ちます。" },
            { "use_consumable SHIELD_SMALL", "シールドセルを使います。" },
            { "use_consumable SHIELD_LARGE", "シールドバッテリーを使います。" },
            { "use_consumable PHOENIX_KIT", "フェニックスキットを使います。" },
            { "use_consumable HEALTH_SMALL", "注射器を使います。" },
            { "use_consumable HEALTH_LARGE", "医療キットを使います。" },
            { "toggleconsole", "開発者コンソールを開きます（通常は起動オプションを付けないと開けません）。" },
            { "toggle_map", "マップを開きます。" },
            { "toggle_inventory", "インベントリ（持ち物）を開きます。" },
            { "ping_specific_type ENEMY", "敵のピンを出します。" },
            { "chat_wheel", "クイックチャットのホイールを開きます。（名前からの推測です）" },
            { "say_team", "チームのテキストチャットを入力します。" },
            { "ingamemenu_activate", "ゲームのメニューを開きます。" },
            { "miles_insert_bug_marker", "開発用: サウンドの不具合の目印を記録します。" },
            { "screenshotDevNet", "開発用のスクリーンショットを撮ります。" },
            { "screenshotDevNet_noRPROF", "開発用のスクリーンショットを撮ります（計測情報なし）。" },
            { "+attack", "撃ちます。" },
            { "+toggle_zoom", "ADS（サイトをのぞく）を押すたびに切り替えます。" },
            { "+zoom", "押している間 ADS（サイトをのぞく）します。" },
            { "+toggle_duck", "しゃがみを押すたびに切り替えます。" },
            { "+duck", "押している間しゃがみます。" },
            { "+speed", "スプリント（走る）。" },
            { "+jump", "ジャンプします。" },
            { "+reload", "リロードします。" },
            { "+melee", "近接攻撃をします。" },
            { "+forward", "前に進みます。" },
            { "+backward", "後ろに下がります。" },
            { "+moveleft", "左に移動します。" },
            { "+moveright", "右に移動します。" },
            { "+ping", "ピンを出します（見ている場所や物を味方に知らせます）。" },
            { "+offhand1", "戦術アビリティを使います。" },
            { "+offhand4", "アルティメットアビリティを使います。" },
            { "+use", "拾う・開ける・使う。" },
            { "+use; +use_long", "拾う・開ける・使う（長押しで別の動作）。" },
            { "+use_alt", "使用の代わりの動作をします。（名前からの推測です）" },
            { "+weaponcycle", "もう一方の武器に持ち替えます。" },
            { "+pushtotalk", "押している間、ボイスチャットで話します。" },
            { "+strafe", "Source エンジンから引き継いだ古い機能で、押している間マウスの左右の動きで横に歩きます。" },
            { "+scriptCommand3", "射撃モードを切り替えます。（名前からの推測です）" },
            { "+scriptCommand6", "フリールック（移動方向を変えずに周りを見る）。（名前からの推測です）" },
            { "+scriptCommand2", "ゲームの操作の 1 つ（番号 2）。何の操作かは公開されておらず、ゲーム内のキー設定で割り当てたものが入ります。" },
            { "+scriptCommand4", "ゲームの操作の 1 つ（番号 4）。何の操作かは公開されておらず、ゲーム内のキー設定で割り当てたものが入ります。" },
            { "+scriptCommand5", "ゲームの操作の 1 つ（番号 5）。何の操作かは公開されておらず、ゲーム内のキー設定で割り当てたものが入ります。" },
            { "+scriptCommand7", "ゲームの操作の 1 つ（番号 7）。何の操作かは公開されておらず、ゲーム内のキー設定で割り当てたものが入ります。" },
            { "toggle_obs_auto_mapcam", "観戦（オブザーバー）用: マップカメラの自動切り替え。" },
            { "toggle_obs_player_tags", "観戦（オブザーバー）用: プレイヤー名の表示の切り替え。" },
            { "toggle_obs_highlight", "観戦（オブザーバー）用: ハイライトの切り替え。" },
            { "toggle_obs_ring_survey", "観戦（オブザーバー）用: リングの表示の切り替え。" },
            { "in_spec_teamplayer1", "観戦用: 部隊の 1 人目を見ます。" },
            { "in_spec_teamplayer2", "観戦用: 部隊の 2 人目を見ます。" },
            { "in_spec_teamplayer3", "観戦用: 部隊の 3 人目を見ます。" },
            { "in_spec_altitude_lock", "観戦用: カメラの高さを固定します。" },
            { "in_spec_toggle_smoothcam", "観戦用: カメラの動きを滑らかにします。" },
            { "in_spec_insert_annotation", "観戦用: 目印（注釈）を入れます。" },
            { "in_spec_toggle_map_teamnames", "観戦用: マップの部隊名の表示を切り替えます。" },
            { "in_spec_kill_leader", "観戦用: キルリーダーを見ます。" },
            { "in_spec_prev", "観戦用: 前のプレイヤーを見ます。" },
            { "in_spec_next", "観戦用: 次のプレイヤーを見ます。" },
            { "in_spec_prev_team", "観戦用: 前の部隊を見ます。" },
            { "in_spec_next_team", "観戦用: 次の部隊を見ます。" },
            { "in_spec_closest_enemy", "観戦用: いちばん近い敵を見ます。" },
            { "in_spec_closest_player", "観戦用: いちばん近いプレイヤーを見ます。" },
            { "in_spec_mode", "観戦用: カメラの種類を切り替えます。" },
            { "in_spec_last_attacker", "観戦用: 最後に攻撃したプレイヤーを見ます。" },
            { "in_spec_chasecam_zoom_out", "観戦用: 追跡カメラを引きます。" },
            { "in_spec_chasecam_zoom_in", "観戦用: 追跡カメラを寄せます。" },
            { "in_spec_toggle_ui", "観戦用: 画面の表示を切り替えます。" },
            { "in_spec_toggle_chasecam_lock", "観戦用: 追跡カメラの固定を切り替えます。" },
            { "in_spec_toggle_obituary", "観戦用: キルログの表示を切り替えます。" },
        };
        static readonly string[][] BindPrefix =
        {
            new[] { "+ability_held ", "コントローラーのボタンを長押ししたときの操作（{n} 番）。中身はゲーム内のコントローラーのボタン設定で決まります。" },
            new[] { "+ability ", "コントローラーのボタンを押したときの操作（{n} 番）。中身はゲーム内のコントローラーのボタン設定で決まります。" },
            new[] { "+scriptCommand", "ゲームの操作の 1 つです。何の操作かは公開されておらず、ゲーム内のキー設定で割り当てたものが入ります。" },
            new[] { "in_spec_", "観戦（オブザーバー）用の操作です。" },
            new[] { "toggle_obs_", "観戦（オブザーバー）用の操作です。" },
            new[] { "use_consumable ", "回復アイテムなどを使います。" },
        };

        // キーの説明（必ず何かを返す）
        public static string ForKey(string key)
        {
            string h;
            if (!Keys.TryGetValue(key, out h))
            {
                foreach (string[] p in KeyPrefix)
                    if (key.StartsWith(p[0], StringComparison.OrdinalIgnoreCase))
                    {
                        h = p[1];
                        int n;
                        if (h.Contains("{scope}") && int.TryParse(key.Substring(p[0].Length), out n)) h = h.Replace("{scope}", n >= 0 && n < Scopes.Length ? Scopes[n] : n.ToString());
                        else if (h.Contains("{scope}")) h = h.Replace("（{scope}）", "");
                        if (!Keys.ContainsKey(key) && h == p[1] && !p[1].Contains("{")) h += "（名前から分類した説明です）";
                        break;
                    }
                if (h == null) h = "ゲームが内部で使う値です。用途は公開されていないため、分からない場合は変えないでください。";
            }
            return h + "\nキー: " + key;
        }

        // キー割り当ての説明（必ず何かを返す）
        public static string ForBind(string cmd, bool held)
        {
            string c = cmd.Trim(), h;
            if (!Binds.TryGetValue(c, out h))
            {
                foreach (string[] p in BindPrefix)
                    if (c.StartsWith(p[0], StringComparison.OrdinalIgnoreCase)) { h = p[1].Replace("{n}", c.Substring(p[0].Length).Trim()); break; }
                if (h == null)
                {
                    string first = c.Split(' ', ';')[0];
                    if (!Binds.TryGetValue(first, out h)) h = "ゲームのコマンドです。内容は公開されていないため、分からない場合は変えないでください。";
                }
            }
            string kind = held ? "長押しで実行します。" : "";
            return h + kind + "\n右の欄に割り当てるキーを入れます。\nコマンド: " + c;
        }
    }

    // ---------------------------------------------------------------
    // Steam の起動オプション（userdata\<アカウント>\config\localconfig.vdf の LaunchOptions）
    // ファイルにはほかのゲームの記録なども入っているので、起動オプションの文字だけを差し替え、残りは 1 バイトも変えない
    // ---------------------------------------------------------------
    public class SteamAccount
    {
        public const string ApexAppId = "1172470";
        static readonly Encoding Raw = Encoding.GetEncoding(28591);   // バイトをそのまま文字として扱う
        static readonly string[] AppsPath = { "UserLocalConfigStore", "Software", "Valve", "Steam", "apps", ApexAppId };

        public string SteamDir, ConfigFile, AccountId, Name;
        public string Value = "";      // 今の起動オプション

        class Node { public string Key; public bool Block; public int Start, End; }   // 値なら引用符の中、ブロックなら { } の中

        // ---- VDF を読む（位置を覚えておく） ----
        static bool Token(string t, ref int p, out char kind, out int s, out int e)
        {
            kind = '\0'; s = e = 0;
            while (p < t.Length)
            {
                char c = t[p];
                if (c <= ' ') { p++; continue; }
                if (c == '/' && p + 1 < t.Length && t[p + 1] == '/') { while (p < t.Length && t[p] != '\n') p++; continue; }
                if (c == '[') { while (p < t.Length && t[p] != ']') p++; p++; continue; }
                if (c == '{' || c == '}') { kind = c; s = p; e = ++p; return true; }
                if (c == '"')
                {
                    s = ++p;
                    while (p < t.Length && t[p] != '"') p += t[p] == '\\' ? 2 : 1;
                    if (p >= t.Length) return false;
                    e = p++; kind = 's'; return true;
                }
                s = p;
                while (p < t.Length && t[p] > ' ' && t[p] != '{' && t[p] != '}' && t[p] != '"') p++;
                e = p; kind = 's'; return true;
            }
            return false;
        }

        static List<Node> Children(string t, int p)
        {
            List<Node> list = new List<Node>();
            char k; int s, e;
            while (Token(t, ref p, out k, out s, out e) && k == 's')
            {
                Node n = new Node(); n.Key = t.Substring(s, e - s);
                if (!Token(t, ref p, out k, out s, out e) || k == '}') break;
                n.Start = s; n.End = e;
                if (k == '{')
                {
                    n.Block = true; n.Start = e;
                    int depth = 1;
                    while (depth > 0)
                    {
                        if (!Token(t, ref p, out k, out s, out e)) throw new InvalidDataException(Broken);
                        if (k == '{') depth++; else if (k == '}') depth--;
                    }
                    n.End = s;
                }
                list.Add(n);
            }
            return list;
        }

        // ブロックの中の 1 つを探す。見つかったら、その先は読まない（localconfig.vdf は数 MB になることがある）。ブロックの End は入れない
        static Node Child(string t, Node parent, string key)
        {
            int p = parent == null ? 0 : parent.Start;
            char k; int s, e;
            while (Token(t, ref p, out k, out s, out e) && k == 's')
            {
                bool hit = e - s == key.Length && string.Compare(t, s, key, 0, key.Length, StringComparison.OrdinalIgnoreCase) == 0;
                if (!Token(t, ref p, out k, out s, out e) || k == '}') break;
                if (hit) { Node n = new Node(); n.Key = key; n.Block = k == '{'; n.Start = n.Block ? e : s; n.End = n.Block ? -1 : e; return n; }
                for (int depth = k == '{' ? 1 : 0; depth > 0; )
                {
                    if (!Token(t, ref p, out k, out s, out e)) throw new InvalidDataException(Broken);
                    if (k == '{') depth++; else if (k == '}') depth--;
                }
            }
            return null;
        }
        const string Broken = "Steam の設定ファイルが途中で切れています";

        static Node FindApp(string t)
        {
            Node n = null;
            foreach (string k in AppsPath) { n = Child(t, n, k); if (n == null || !n.Block) return null; }
            return n;
        }

        static string Unescape(string raw)
        {
            StringBuilder b = new StringBuilder();
            for (int i = 0; i < raw.Length; i++)
            {
                if (raw[i] == '\\' && i + 1 < raw.Length) { char c = raw[++i]; b.Append(c == 'n' ? '\n' : c == 't' ? '\t' : c); }
                else b.Append(raw[i]);
            }
            return Encoding.UTF8.GetString(Raw.GetBytes(b.ToString()));
        }
        static string Escape(string v) { return Raw.GetString(Encoding.UTF8.GetBytes(v.Replace("\\", "\\\\").Replace("\"", "\\\""))); }

        // Apex の項目が無ければ null、起動オプションが未設定なら ""
        static string Get(string t)
        {
            Node app = FindApp(t);
            if (app == null) return null;
            Node v = Child(t, app, "LaunchOptions");
            return v == null || v.Block ? "" : Unescape(t.Substring(v.Start, v.End - v.Start));
        }

        static string Set(string t, string value)
        {
            Children(t, 0);   // 途中で切れたファイルには書かない
            Node app = FindApp(t);
            if (app == null) throw new InvalidDataException("Steam の設定ファイルに Apex の項目がありません");
            Node v = Child(t, app, "LaunchOptions");
            if (v != null && !v.Block) return t.Substring(0, v.Start) + Escape(value) + t.Substring(v.End);
            // まだ無いときは、ブロックの先頭に、次の行と同じ字下げで足す
            int nl = t.IndexOf('\n', app.Start);
            string eol = nl > 0 && t[nl - 1] == '\r' ? "\r\n" : "\n", indent = "";
            if (nl >= 0) for (int i = nl + 1; i < t.Length && (t[i] == '\t' || t[i] == ' '); i++) indent += t[i];
            return t.Substring(0, app.Start) + eol + indent + "\"LaunchOptions\"\t\t\"" + Escape(value) + "\"" + t.Substring(app.Start);
        }

        static string Read(string path)
        {
            using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (MemoryStream m = new MemoryStream()) { f.CopyTo(m); return Raw.GetString(m.ToArray()); }
        }

        // ---- Steam とアカウントを探す ----
        static string FindSteamDir()
        {
            List<string> dirs = new List<string>();
            foreach (string[] k in new[] {
                new[] { "HKEY_CURRENT_USER\\Software\\Valve\\Steam", "SteamPath" },
                new[] { "HKEY_LOCAL_MACHINE\\SOFTWARE\\WOW6432Node\\Valve\\Steam", "InstallPath" },
                new[] { "HKEY_LOCAL_MACHINE\\SOFTWARE\\Valve\\Steam", "InstallPath" } })
                try { dirs.Add(Microsoft.Win32.Registry.GetValue(k[0], k[1], null) as string); } catch { }
            dirs.Add("C:\\Program Files (x86)\\Steam");
            foreach (string d in dirs)
                try { if (!string.IsNullOrEmpty(d) && Directory.Exists(Path.Combine(d, "userdata"))) return Path.GetFullPath(d); } catch { }
            return null;
        }

        // Apex の項目があるアカウント（今ログインしている、または最後に使ったものが先頭）
        public static List<SteamAccount> FindAll()
        {
            List<SteamAccount> list = new List<SteamAccount>();
            string dir = FindSteamDir();
            if (dir == null) return list;
            Dictionary<string, string> names = new Dictionary<string, string>();
            string recent = null;
            try
            {
                string t = Read(Path.Combine(dir, "config", "loginusers.vdf"));
                foreach (Node u in Children(t, Child(t, null, "users").Start))
                {
                    ulong id;
                    if (!u.Block || !ulong.TryParse(u.Key, out id) || id < 76561197960265728UL) continue;
                    string acc = (id - 76561197960265728UL).ToString();
                    Node nm = Child(t, u, "PersonaName"), mr = Child(t, u, "MostRecent");
                    if (nm != null) names[acc] = Unescape(t.Substring(nm.Start, nm.End - nm.Start));
                    if (mr != null && t.Substring(mr.Start, mr.End - mr.Start) == "1") recent = acc;
                }
            }
            catch { }
            try
            {
                object a = Microsoft.Win32.Registry.GetValue("HKEY_CURRENT_USER\\Software\\Valve\\Steam\\ActiveProcess", "ActiveUser", null);
                if (a is int && (int)a != 0) recent = ((uint)(int)a).ToString();
            }
            catch { }
            foreach (string d in Directory.GetDirectories(Path.Combine(dir, "userdata")))
            {
                try
                {
                    SteamAccount s = new SteamAccount();
                    s.SteamDir = dir; s.AccountId = Path.GetFileName(d);
                    s.ConfigFile = Path.Combine(d, "config", "localconfig.vdf");
                    if (!File.Exists(s.ConfigFile)) continue;
                    string v = Get(Read(s.ConfigFile));
                    if (v == null) continue;
                    s.Value = v;
                    if (!names.TryGetValue(s.AccountId, out s.Name)) s.Name = s.AccountId;
                    if (s.AccountId == recent) list.Insert(0, s); else list.Add(s);
                }
                catch { }
            }
            return list;
        }

        // ---- 書き込み（Steam が終了しているときだけ呼ぶ） ----
        public void Save(string value, string backupDir)
        {
            string t = Read(ConfigFile);
            string old = Get(t) ?? "", next = Set(t, value);
            if (Get(next) != value) throw new InvalidDataException("起動オプションを正しく書き換えられませんでした");
            Directory.CreateDirectory(backupDir);
            File.Copy(ConfigFile, Path.Combine(backupDir, "localconfig.vdf"), true);
            File.WriteAllText(Path.Combine(backupDir, BackupName), old, new UTF8Encoding(false));
            string err = MainForm.WriteFile(ConfigFile, Raw.GetBytes(next), 0);
            if (err != null) throw new IOException(err);
            if (Get(Read(ConfigFile)) != value) throw new IOException("書き込んだ内容を確認できませんでした");
            Value = value;
        }
        public const string BackupName = "steam_launch_options.txt";

        public static bool Running { get { Process[] p = Process.GetProcessesByName("steam"); foreach (Process x in p) x.Dispose(); return p.Length > 0; } }
        string Exe { get { return Path.Combine(SteamDir, "steam.exe"); } }
        public void RequestShutdown() { Process.Start(new ProcessStartInfo(Exe, "-shutdown") { UseShellExecute = false }); }
        public void Launch() { Process.Start(new ProcessStartInfo(Exe, "-silent") { UseShellExecute = false, WorkingDirectory = SteamDir }); }

        // ---- 起動オプションの文字列の中の 1 つを調べる・足す・消す ----
        static List<string> Split(string s)
        {
            List<string> r = new List<string>();
            foreach (Match m in Regex.Matches(s ?? "", "(?:\"[^\"]*(?:\"|$)|[^\\s\"])+")) r.Add(m.Value);
            return r;
        }
        static bool IsName(string t) { double d; return (t.StartsWith("-") || t.StartsWith("+") || t.StartsWith("%")) && !double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d); }

        // Steam が受け付ける長さ。Valve の説明はなく、Windows で 260 文字目から切れるという利用者の報告による
        public const int MaxLength = 259;

        // {名前, 値} の一覧
        public static List<string[]> ListOptions(string options)
        {
            List<string[]> r = new List<string[]>();
            List<string> t = Split(options);
            for (int i = 0; i < t.Count; i++)
            {
                bool arg = i + 1 < t.Count && !IsName(t[i + 1]) && IsName(t[i]);
                r.Add(new[] { t[i], arg ? t[i + 1] : "" });
                if (arg) i++;
            }
            return r;
        }

        // 無ければ null、値なしなら ""
        public static string GetOption(string options, string name)
        {
            List<string> t = Split(options);
            int i = t.FindIndex(delegate(string x) { return string.Equals(x, name, StringComparison.OrdinalIgnoreCase); });
            return i < 0 ? null : i + 1 < t.Count && !IsName(t[i + 1]) ? t[i + 1] : "";
        }
        // arg: null=消す, ""=値なし
        public static string SetOption(string options, string name, string arg)
        {
            List<string> t = Split(options);
            int at = -1;
            for (int i = 0; i < t.Count; i++)
            {
                if (!string.Equals(t[i], name, StringComparison.OrdinalIgnoreCase)) continue;
                if (at < 0) at = i;
                t.RemoveAt(i);
                if (i < t.Count && !IsName(t[i])) t.RemoveAt(i);
                i--;
            }
            if (arg != null)
            {
                if (at < 0) at = t.Count;
                t.Insert(at, name);
                if (arg.Length > 0) t.Insert(at + 1, arg);
            }
            return string.Join(" ", t.ToArray());
        }

        public static bool SelfTest()
        {
            string t = "\"UserLocalConfigStore\"\n{\n\t\"friends\"\n\t{\n\t\t\"n\"\t\t\"a \\\"{\\\" \u00e3\u0081\u0082\"\n\t}\n\t\"Software\"\n\t{\n\t\t\"Valve\"\n\t\t{\n\t\t\t\"Steam\"\n\t\t\t{\n\t\t\t\t\"apps\"\n\t\t\t\t{\n\t\t\t\t\t\"730\"\n\t\t\t\t\t{\n\t\t\t\t\t\t\"LaunchOptions\"\t\t\"-x\"\n\t\t\t\t\t}\n\t\t\t\t\t\"1172470\"\n\t\t\t\t\t{\n\t\t\t\t\t\t\"LastPlayed\"\t\t\"1\"\n\t\t\t\t\t}\n\t\t\t\t}\n\t\t\t}\n\t\t}\n\t}\n}\n";
            string v = "-a \"C:\\x y\\\" +fps_max 0 あ";
            string a = Set(t, v), b = Set(a, "-novid"), c = Set(b, "");
            return Get(t) == "" && Get(a) == v && Get(b) == "-novid" && Get(c) == ""
                && a.Contains("\n\t\t\t\t\t\t\"LaunchOptions\"\t\t\"-a ") && a.Contains("\"730\"\n\t\t\t\t\t{\n\t\t\t\t\t\t\"LaunchOptions\"\t\t\"-x\"")
                && b.Replace("\n\t\t\t\t\t\t\"LaunchOptions\"\t\t\"-novid\"", "") == t
                && Get("\"UserLocalConfigStore\" { \"Software\" { } }") == null
                && SetOption("-novid +fps_max 144 -high", "+fps_max", "0") == "-novid +fps_max 0 -high"
                && SetOption("-novid +fps_max -1 -high", "+FPS_MAX", null) == "-novid -high"
                && SetOption("", "-novid", "") == "-novid" && GetOption("-a +fps_max 190", "+fps_max") == "190" && GetOption("-a -b", "-a") == "" && GetOption("-ab", "-a") == null
                && SetOption("-a \"b c", "-n", "") == "-a \"b c -n" && SetOption("-a \"b c\" -d", "-d", null) == "-a \"b c\"";
        }
    }

    // ---------------------------------------------------------------
    // Steam の起動オプションの一覧
    // ---------------------------------------------------------------
    public enum LaunchLevel { Official, InGame, Setting, LiveApi, Doubtful }

    public class LaunchOption
    {
        public LaunchLevel Level;
        public string Name, Label, Note, Help;
        public string Value = "";          // 付けるときの値（空なら値なし）
        public bool Editable;              // 値を自分で決められるもの
        public string[] Choices;           // "値 : 表示"
        public string[] Alias = new string[0];
        public string Group;               // 同じグループのものは同時に付けない

        static LaunchOption Add(LaunchLevel lv, string name, string value, string label, string note, string help)
        {
            LaunchOption o = new LaunchOption();
            o.Level = lv; o.Name = name; o.Value = value; o.Label = label; o.Note = note; o.Help = help;
            All.Add(o);
            return o;
        }
        LaunchOption Edit(params string[] choices) { Editable = true; Choices = choices.Length > 0 ? choices : null; return this; }
        LaunchOption Only(string group) { Group = group; return this; }
        LaunchOption Also(params string[] alias) { Alias = alias; return this; }

        public static readonly List<LaunchOption> All = new List<LaunchOption>();
        // 一覧に出さないもの（名前 → 理由）。今の起動オプションに入っているときだけ、理由を見せる
        public static readonly Dictionary<string, string> Avoid = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static LaunchOption()
        {
            LaunchLevel L = LaunchLevel.Official;
            Add(L, "+fps_max", "0", "fps の上限", "この数より多くの fps を出さない", "例: 190 にすると 190 fps までになります。0 は上限なしとされていますが、EA が案内しているのは数字で上限を決める使い方だけです。").Edit();
            Add(L, "+lobby_max_fps", "0", "ロビーの fps の上限", "ロビーとメニューだけの上限。0 で上限なし", "何も指定しないとロビーは 60 fps までです。数字で上限を決めるか、0 で上限をなくします。").Edit();
            Add(L, "-no_render_on_input_thread", "", "描画と入力の処理を分ける", "入力の遅れを減らす。6 コア以上の CPU 向け", "描画の処理が、マウスやキーの入力と同じ CPU コアを使わないようにします。コアの少ない CPU では重くなることがあります。8 コア以上の CPU では最初から有効とされています。").Only("render");
            Add(L, "-render_on_input_thread", "", "描画と入力の処理を分けない", "上の設定が自動で有効になる CPU で、無効に戻す", "8 コア以上の CPU で自動的に有効になる「描画と入力の処理を分ける」を無効に戻します。").Only("render");
            Add(L, "+mat_no_stretching", "1", "画面を引き伸ばさない", "余った部分は黒帯にする", "ゲームの解像度とモニターの比率が違うときに、引き伸ばさず黒帯を付けて表示します。比率によっては画面の表示が崩れることがあります。").Only("stretch");
            Add(L, "+mat_wide_pillarbox", "0", "ウルトラワイドで引き伸ばす", "横長のモニターで左右の黒帯をなくす", "ウルトラワイドのモニターで、左右の黒帯の代わりに画面を引き伸ばします。").Only("stretch");
            Add(L, "+clip_mouse_to_letterbox", "0", "カーソルを黒帯にも動かせるようにする", "カーソルをゲームの表示範囲に閉じ込めない", "黒帯があるときに、マウスカーソルがゲームの表示範囲の中だけに制限されるのをやめます。");

            L = LaunchLevel.InGame;
            Add(L, "-novid", "", "起動時の動画を飛ばす", "", "最初に流れるロゴなどの動画を飛ばします。効かないという報告もあり、そのときは「起動時の動画を飛ばす（別の方法）」の -dev を試します。").Also("-novideo");
            Add(L, "-nomenuvid", "", "メニューの背景動画を止める", "", "メニューの背景で流れる動画を止めます。");
            Add(L, "-fullscreen", "", "フルスクリーンで起動する", "", "ゲーム内の設定にかかわらず、フルスクリーンで起動します。画面の「ディスプレイモード」でも変えられます。").Only("window").Also("-full");
            Add(L, "-windowed", "", "ウィンドウで起動する", "", "ゲーム内の設定にかかわらず、ウィンドウで起動します。「枠をなくす」と一緒に使うとボーダーレスになります。").Only("window").Also("-window", "-sw", "-startwindowed");
            Add(L, "-noborder", "", "ウィンドウの枠をなくす", "「ウィンドウで起動する」と一緒に使う", "ウィンドウの枠とタイトルバーをなくします。").Only("border");
            Add(L, "-forceborder", "", "ウィンドウの枠を必ず付ける", "", "ウィンドウの枠とタイトルバーを必ず表示します。").Only("border");
            Add(L, "-width", "1920", "起動時の解像度 幅", "「高さ」と一緒に使う", "起動するときの画面の幅。画面の「解像度 幅」でも変えられます。").Edit();
            Add(L, "-height", "1080", "起動時の解像度 高さ", "「幅」と一緒に使う", "起動するときの画面の高さ。画面の「解像度 高さ」でも変えられます。").Edit();
            Add(L, "-resizing", "", "ウィンドウを小さくできるようにする", "", "ふだんより小さいウィンドウサイズを使えるようにします。");
            Add(L, "-adapter", "0", "使うグラフィックボードの番号", "2 枚以上あるとき。0 が 1 枚目", "グラフィックボードが 2 つ以上あるとき、どれを使うかを番号で選びます。").Edit();
            Add(L, "-mat_vsync", "0", "垂直同期", "", "垂直同期を番号で指定します。番号の意味は公開されていないため、設定ファイルと同じ並びだと推測しています。画面の「垂直同期」でも変えられます。").Edit("0 : 無効", "1 : ダブルバッファ", "2 : トリプルバッファ", "3 : アダプティブ", "4 : アダプティブ (1/2 レート)");
            Add(L, "-mat_antialias_mode", "0", "アンチエイリアス", "", "輪郭のギザギザを減らす処理。値は設定ファイルと同じ並びだと推測しています。画面の「アンチエイリアス」でも変えられます。").Edit("0 : なし", "12 : TSAA");
            Add(L, "-handheld", "", "携帯ゲーム機向けの設定にする", "", "ROG Ally のような携帯型の PC 向けの設定を使います。");
            Add(L, "-nojoy", "", "コントローラーを使わない", "マウスとキーボードだけで遊ぶ人向け", "コントローラーを探す処理を止めます。コントローラーは使えなくなります。");
            Add(L, "-gamepad_ignore_local", "", "つながっているコントローラーを無視する", "", "PC につながっているコントローラーの入力を無視します。");
            Add(L, "-nodiscord", "", "Discord との連携を切る", "", "Discord にゲームの状況を出す連携を止めます。");
            Add(L, "-nosound", "", "ゲームの音を出さない", "すべての音が消えます", "ゲームの音をすべて止めます。録画や確認のとき向けです。");
            Add(L, "-channels", "2", "音声のチャンネル数", "ヘッドホンやステレオは 2", "音を出すチャンネルの数を決めます。ふつうは自動で決まるので不要です。").Edit("2 : 2（ステレオ）", "4 : 4", "6 : 6（5.1ch）", "8 : 8（7.1ch）");
            Add(L, "-numworkerthreads", "4", "処理に使うスレッドの数", "ふつうは自動でよい。遅くなることがある", "ゲームが同時に進める処理の数を固定します。合わない数にすると fps が下がります。").Edit();
            Add(L, "-numreservedcores", "1", "ゲームが使わない CPU コアの数", "ふつうは自動でよい", "配信ソフトなど、ほかのアプリのために CPU コアを残します。増やしすぎると fps が下がります。").Edit();
            Add(L, "-disableECores", "", "E コアを使わない", "Intel の第 12 世代以降向け", "省電力の E コアをゲームで使わないようにします。良くなるかは PC によって違います。");
            Add(L, "-numPSOThreads", "4", "シェーダーを準備するスレッドの数", "ふつうは自動でよい", "起動したあとのシェーダーの準備を、同時にいくつ進めるかを決めます。").Edit();
            Add(L, "-new_pso_cache", "", "新しいシェーダーキャッシュを使う", "ふつうは不要", "シェーダーを保存しておく仕組みを新しい方式にします。今は最初から使われているという情報もあります。");
            Add(L, "-gpubuffer_capacity_mb", "256", "GPU バッファの大きさ (MB)", "ふつうは自動でよい", "GPU に渡すデータを置く場所の大きさ。目安になる値は公開されていません。").Edit();

            Add(L, "-dev", "", "起動時の動画を飛ばす（別の方法）", "", "ロゴの動画を飛ばすために広く使われています。NVIDIA の環境で、画面の表示がちらついたりメニューが遅くなったりするという報告があります。");
            Add(L, "-high", "", "CPU の優先度を高くする", "動作が不安定になるという報告あり", "ほかのアプリより優先して CPU を使います。効果は小さく、配信ソフトや音が不安定になるという報告があります。").Only("priority");
            Add(L, "+mat_letterbox_aspect_min", "1.0", "引き伸ばしたときの黒帯をなくす", "4:3 や 5:4 で使う人向け", "4:3 や 16:10 などで、上下に出る黒帯をなくして画面いっぱいに引き伸ばします。").Only("stretch");
            Add(L, "+mat_minimize_on_alt_tab", "1", "Alt+Tab で最小化する", "", "フルスクリーンで Alt+Tab を押したときに、ゲームを最小化します。");
            Add(L, "+cl_showpos", "1", "座標と移動速度を表示する", "移動の練習向け", "自分の位置と速さを画面の左上に表示します。");
            Add(L, "+miles_language", "english", "音声の言語", "文字は日本語のまま", "キャラクターの声の言語を変えます。その言語の音声データが必要です。").Edit("english : 英語", "japanese : 日本語");
            Add(L, "+miles_channels", "2", "音声をステレオに固定する", "ふつうは不要", "音の出力を 2 チャンネルに固定します。");
            Add(L, "+reticle_color", "128 128 128", "レティクルの色 (R G B)", "0〜255 の数字を 3 つ", "照準の色を赤・緑・青の強さで決めます。画面の「レティクルの色」でも変えられます。").Edit();
            Add(L, "+cl_is_softened_locale", "0", "血の表現を海外版と同じにする", "", "日本向けに控えめになっている血の表現を、海外版と同じにするとされています。");
            Add(L, "+exec", "autoexec", "autoexec.cfg を読み込む", "使えるコマンドは大きく制限されています", "ゲームのフォルダの cfg\\autoexec.cfg を起動時に読み込みます。2024 年 2 月から、試合中に cfg を続けて読み込むことはできません。").Edit();

            Add(L, "-nomouse", "", "マウスを使わない", "コントローラーで遊ぶ人向け", "マウスの入力を使わないようにします。（名前からの推測です）");
            Add(L, "-low", "", "CPU の優先度を低くする", "ゲームが重くなることがあります", "ほかのアプリを優先し、ゲームの CPU の優先度を下げます。（名前からの推測です）").Only("priority");
            Add(L, "-forceallmips", "", "テクスチャを最初から細かく読み込む", "ビデオメモリを多く使います", "テクスチャを段階的に読み込まず、最初から細かいものを使うようにします。（名前からの推測です）");
            Add(L, "-nocrashdialog", "", "落ちたときの画面を出さない", "", "ゲームが落ちたときに、エラーの画面を出さないようにします。（名前からの推測です）");

            // 設定として使える印が付いた変数（profile.cfg に保存されるものは、起動時に上書きされるため除く）
            L = LaunchLevel.Setting;
            Add(L, "+showfps_enabled", "1", "fps を表示する（別の方法）", "", "画面に fps を表示します。（名前からの推測です）");
            Add(L, "+shownet_enabled", "1", "通信の情報を表示する", "", "通信の状態を画面に表示します。（名前からの推測です）");
            Add(L, "+showinput_enabled", "1", "入力の情報を表示する", "", "マウスやキーの入力の情報を画面に表示します。（名前からの推測です）");
            Add(L, "+cl_showtime", "1", "時刻を表示する", "", "ゲーム内の時刻を画面に表示します。（名前からの推測です）");
            Add(L, "+not_focus_sleep", "0", "裏にあるときも止めない", "ほかの画面を見ている間の動き", "ほかのウィンドウを使っている間、1 フレームごとに休む時間（ミリ秒）。元の値は 50 です。0 にすると裏でもなめらかに動きますが、負荷が増えます。（名前からの推測です）").Edit();
            Add(L, "+viewportscale", "1.0", "描画の解像度の倍率", "下げると軽くなり、ぼやけます", "ゲームを描く解像度の倍率。元の値は 1.0 です。（名前からの推測です）").Edit();
            Add(L, "+dvs_enable", "0", "適応解像度 (DVS)", "", "重いときに解像度を自動で下げる機能です。画面の「適応解像度 (DVS)」でも変えられます。").Edit("0 : オフ", "1 : オン");
            Add(L, "+mat_picmip", "0", "テクスチャ解像度", "", "テクスチャの細かさ。画面の「テクスチャ解像度」でも変えられます。").Edit("0 : 高", "1 : 中", "2 : 低");
            Add(L, "+stream_memory", "3000000", "テクスチャの割り当て", "", "テクスチャに使うビデオメモリの量。画面の「テクスチャストリーミング割り当て」でも変えられます。").Edit("0 : なし", "160000 : 2GB", "300000 : 2〜3GB", "600000 : 3GB", "1000000 : 4GB", "2000000 : 6GB", "3000000 : 8GB");
            Add(L, "+stream_texture_bandwidth", "1024", "テクスチャを読み込む速さ", "", "一度に読み込むテクスチャの量の上限。元の値は 1024 です。（名前からの推測です）").Edit();
            Add(L, "+mat_forceaniso", "2", "異方性フィルタリング", "", "斜めから見た床や壁の、テクスチャのくっきり具合。画面の「テクスチャフィルタリング」でも変えられます。").Edit("1 : なし", "2 : 2X", "4 : 4X", "8 : 8X", "16 : 16X");
            Add(L, "+mat_mip_linear", "1", "トリリニアフィルタリング", "", "テクスチャの細かさが切り替わる境目をなめらかにします。画面の「テクスチャフィルタリング」でも変えられます。").Edit("0 : オフ", "1 : オン");
            Add(L, "+r_lod_switch_scale", "1.0", "モデル詳細 (LOD)", "", "遠くのモデルを簡略版に切り替える距離。画面の「モデル詳細 (LOD)」でも変えられます。").Edit("0.6 : 最小", "0.8 : 低", "1.0 : 中", "2.0 : 高");
            Add(L, "+load_base_lods_synchronously", "1", "モデルを読み込み終わるまで待つ", "", "モデルの基本の形を、読み込みが終わるのを待ってから出します。元の値は 0 です。（名前からの推測です）");
            Add(L, "+shader_lods_enable", "1", "遠くの物の質感を簡単にする", "", "遠くの物を、簡単な計算で描くようにします。元の値は 0 です。（名前からの推測です）");
            Add(L, "+mat_set_dress_level", "2", "マップの飾りの量", "", "マップに置く飾りの細かさ。元の値は 2 です。（名前からの推測です）").Edit("0 : 0", "1 : 1", "2 : 2");
            Add(L, "+cl_particle_fallback_base", "3", "エフェクトを簡略化する量", "", "大きいほどエフェクトが簡単になります。画面の「エフェクト詳細」でも変えられます。").Edit("0 : 高・中", "3 : 低");
            Add(L, "+cl_particle_fallback_multiplier", "2", "エフェクトを簡略化する倍率", "上の「簡略化する量」と組で使います", "大きいほどエフェクトが簡単になります。画面の「エフェクト詳細」でも変えられます。").Edit("1 : 高", "1.75 : 中", "2 : 低");
            Add(L, "+particle_cpu_level", "0", "CPU で計算するエフェクトの細かさ", "", "0 がいちばん軽い設定です。元の値も 0 です。").Edit();
            Add(L, "+r_particle_low_res_predraw", "1", "エフェクトを低い解像度で描く", "", "煙などのエフェクトを、低い解像度で先に描きます。元の値は 0 です。（名前からの推測です）");
            Add(L, "+r_decals", "0", "着弾痕の数", "", "壁などに残る弾の跡の数。元の値は 256 です。画面の「着弾痕」でも変えられます。").Edit("0 : なし", "64 : 64", "128 : 128", "256 : 256");
            Add(L, "+r_createmodeldecals", "0", "キャラクターに弾の跡を付けない", "", "キャラクターや物のモデルに、弾の跡などを付けないようにします。少し軽くなります。");
            Add(L, "+cl_ragdoll_maxcount", "0", "ラグドールの数", "", "倒れたあとの体の動きを同時に計算する数。画面の「ラグドール」でも変えられます。").Edit("0 : 低", "4 : 中", "8 : 高");
            Add(L, "+cl_gib_allow", "0", "体の破片を出さない", "", "倒したときの破片の表現を出さないようにします。（名前からの推測です）");
            Add(L, "+shadow_enable", "0", "スポット影をなくす", "", "照明による影を描かないようにします。画面の「スポット影」でも変えられます。");
            Add(L, "+shadow_maxdynamic", "0", "動的スポット影", "", "動くものが照明で落とす影。画面の「動的スポット影」でも変えられます。").Edit("0 : 無効", "4 : 有効");
            Add(L, "+shadow_max_dynamic_lobby", "0", "ロビーの動的スポット影", "", "ロビーで、動くものが照明で落とす影の数。元の値は 10 です。（名前からの推測です）").Edit("0 : 無効", "4 : 4", "10 : 10");
            Add(L, "+shadow_depth_dimen_min", "192", "スポット影の細かさの下限", "", "スポット影の解像度の最小値。元の値は 192 です。ゲーム内の影の詳細で変わる値の一つです。").Edit();
            Add(L, "+shadow_depth_upres_factor_max", "2", "スポット影の細かさの上限", "", "スポット影の解像度をどこまで上げるか。元の値は 2 です。ゲーム内の影の詳細で変わる値の一つです。").Edit();
            Add(L, "+shadow_lobby_depth_dimen_min", "0", "ロビーの影の細かさの下限", "", "ロビーの影の解像度の最小値。元の値は 0 です。（名前からの推測です）").Edit();
            Add(L, "+ssao_enabled", "0", "アンビエントオクルージョンをなくす", "", "物の隅やすき間にできる柔らかい影を描かないようにします。（名前からの推測です）");
            Add(L, "+ssao_quality", "0", "アンビエントオクルージョン品質", "", "物の隅やすき間にできる柔らかい影の細かさ。画面の「アンビエントオクルージョン品質」でも変えられます。").Edit("0 : 無効", "1 : 低", "2 : 高");
            Add(L, "+ssao_downsample_scale", "1", "アンビエントオクルージョンの解像度", "", "柔らかい影を計算する解像度の倍率。元の値は 1 です。（名前からの推測です）").Edit();
            Add(L, "+mod_irradiance_volume_quality", "0", "間接光の細かさ", "", "光の照り返しの細かさ。元の値は 0 です。（名前からの推測です）").Edit();
            Add(L, "+r_dynamic", "0", "動く光をなくす", "", "銃の光など、その場で生まれる光を描かないようにします。（名前からの推測です）");
            Add(L, "+mat_bloom_global_baseline", "0", "光のにじみの強さ", "", "明るいところのまわりの、光のにじみの強さ。元の値は 0.1 です。（名前からの推測です）").Edit();
            Add(L, "+mat_wide_bloom_global_baseline", "0", "広い光のにじみの強さ", "", "広い範囲にかかる光のにじみの強さ。元の値は 0.4 です。（名前からの推測です）").Edit();
            Add(L, "+rhi.dx12.SelectHigherPerfGpu", "1", "速いほうのグラフィックボードを使う", "最初から有効です", "グラフィックボードが 2 つ以上あるとき、速いほうを選びます。元の値は 1 です。（名前からの推測です）").Edit("0 : オフ", "1 : オン");
            Add(L, "+rhi.dx12.EnableGPUUploadHeaps", "0", "ビデオメモリへの直接の書き込みをやめる", "不具合の原因を調べるとき向け", "CPU からビデオメモリに直接書き込む仕組みを使わないようにします。元の値は 1 です。（名前からの推測です）");
            Add(L, "+m_clamp_to_window", "1", "カーソルをウィンドウに閉じ込める", "", "マウスカーソルがゲームのウィンドウの外に出ないようにします。（名前からの推測です）");
            Add(L, "+joy_movement_stick", "1", "左右のスティックを入れ替える", "コントローラー用", "移動に使うスティックを反対側にします。（名前からの推測です）");
            Add(L, "+joy_legacy", "1", "スティックの配置を昔の形にする", "コントローラー用", "移動と視点の操作を、昔のゲームのように両方のスティックに分けます。（名前からの推測です）");
            Add(L, "+chroma_enable", "0", "Razer Chroma の連携を切る", "", "ゲームに合わせてキーボードなどを光らせる機能を止めます。");
            Add(L, "+sound_volume", "1.0", "マスター音量", "", "0 から 1 で決めます（0.5 = 50%）。画面の「マスター音量」でも変えられます。").Edit();
            Add(L, "+sound_num_speakers", "2", "スピーカーの構成", "", "2 がステレオです。ヘッドホンも 2 にします。").Edit();
            Add(L, "+voice_modenable", "0", "ボイスチャットを使わない", "", "ボイスチャットの機能を止めます。");
            // ゲームのフォルダの LiveAPI\readme.txt にあるもの
            L = LaunchLevel.LiveApi;
            Add(L, "+cl_liveapi_enabled", "1", "LiveAPI を使う", "ほかの LiveAPI の項目は、これと一緒に使います", "試合の出来事を、配信や大会、分析のツールに送る機能です。つないだサーバーが許可している試合でしか動きません。");
            Add(L, "+cl_liveapi_ws_servers", "ws://127.0.0.1:7777", "送り先のアドレス", "受け取るツールの説明に書いてあるもの", "出来事を受け取るツールのアドレス。2 つ以上のときはカンマで区切ります。").Edit();
            Add(L, "+cl_liveapi_allow_requests", "0", "ツールからの操作を受け付けない", "", "ツールからゲームへの操作の依頼を受け付けないようにします。元の値は 1（受け付ける）です。");
            Add(L, "+cl_liveapi_use_protobuf", "0", "JSON の形で送る", "ツールの説明に従って選びます", "protobuf の代わりに JSON で送ります。元の値は 1（protobuf）です。");
            Add(L, "+cl_liveapi_pretty_print_log", "1", "JSON を読みやすくする", "", "JSON を、人が読みやすい形にします。");
            Add(L, "+cl_liveapi_session_name", "apex", "この PC の名前", "", "ツールの側で、どの PC からつながったかを見分けるための名前です。").Edit();
            Add(L, "+cl_liveapi_ws_event_delay", "60", "送るのを遅らせる（秒）", "配信向け", "出来事を送るのを、決めた秒数だけ遅らせます。").Edit();
            Add(L, "+cl_liveapi_ws_retry_count", "5", "つなぎ直す回数", "", "つながらないときに、あきらめるまでに試す回数。元の値は 5 です。").Edit();
            Add(L, "+cl_liveapi_ws_retry_time", "30", "つなぎ直す間隔", "", "つなぎ直すまでの時間。元の値は 30 です。").Edit();
            Add(L, "+cl_liveapi_ws_keepalive", "30", "接続を保つ合図の間隔", "", "つながっていることを知らせる合図の間隔。元の値は 30 です。").Edit();
            Add(L, "+cl_liveapi_ws_timeout", "300", "接続を切るまでの時間（秒）", "", "応答がないときに接続を切るまでの秒数。元の値は 300 です。").Edit();
            Add(L, "+cl_liveapi_ws_lax_ssl", "0", "証明書を確かめる", "wss でつなぐ人向け", "暗号化した接続（wss）で、相手の証明書を確かめます。元の値は 1（確かめない）です。");

            L = LaunchLevel.Doubtful;
            Add(L, "+cl_showfps", "4", "fps を表示する", "ゲーム内の「パフォーマンスの表示」が確実です", "画面に fps を表示します。番号で表示の形式が変わります。ゲーム本体では開発者向けの印が付いているため、出ないことがあります。").Edit("1 : 形式 1", "2 : 形式 2", "3 : 形式 3", "4 : 形式 4");

            string gone = "今の Apex では効かない、または機能がなくなったという情報があります";
            foreach (string n in new[] { "-preload", "-console", "-threads", "-dxlevel", "-d3d11", "+r_dx11", "-nomansky", "+r_drawparticles", "+r_shadowrendertotexture", "+cl_fovScale", "+building_cubemaps", "+twitch_prime_linked", "-nop4", "-useforcedmparms", "-noforcemaccel", "-noforcemspd", "+CrossPlay_user_optin" }) Avoid[n] = gone;
            string absent = "今のゲーム本体に名前がないため、効きません";
            foreach (string n in new[] { "-forcenovsync", "-refresh", "-freq", "+cl_ragdoll_collide" }) Avoid[n] = absent;
            string testing = "開発者が性能を調べるためのもので、重くなるおそれがあります";
            foreach (string n in new[] { "-singlethreaded", "-swapcores", "-forcedAffinity", "-stablePowerState" }) Avoid[n] = testing;
            string unneeded = "今は最初から有効か自動で決まるため、不要という情報があります";
            foreach (string n in new[] { "+m_rawinput", "+mat_compressedtextures", "+gfx_nvnUseLowLatency", "-anticheat_settings=SettingsDX12.json" }) Avoid[n] = unneeded;
            Avoid["-anticheat_settings=SettingsDX11.json"] = Avoid["-eac_launcher_settings"] = "DirectX 11 / 12 の切り替えはなくなりました";
            Avoid["+mat_queue_mode"] = Avoid["+cl_forcepreload"] = "今の Apex では、落ちる原因になるという報告があります";
            Avoid["-no_pso_caching"] = "カクつきの原因になるという情報があります";
            Avoid["+lobby_fps_max"] = "正しい名前は +lobby_max_fps です";
            Avoid["-insecure"] = Avoid["-EOS_FORCE_ANTICHEATCLIENTNULL"] = "チート対策に関わるものです。外すことをおすすめします";
            Avoid["%command%"] = "Steam がゲーム本体の起動に置き換える部分です";
        }

        public bool Is(string name)
        {
            if (string.Equals(name, Name, StringComparison.OrdinalIgnoreCase)) return true;
            foreach (string a in Alias) if (string.Equals(name, a, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // 今の値。付いていなければ null
        public string In(string options)
        {
            foreach (string[] kv in SteamAccount.ListOptions(options)) if (Is(kv[0]) && Fits(kv[1])) return Unquote(kv[1]);
            return null;
        }
        // 値を決められないもの（+name 1 など）は、値まで同じときだけ「付いている」とみなす
        bool Fits(string v) { return Editable || Name[0] == '-' || Unquote(v) == Value; }

        public string Set(string options, string value)
        {
            foreach (string a in Alias) options = SteamAccount.SetOption(options, a, null);
            if (value != null)
            {
                if (Group != null) foreach (LaunchOption o in All) if (o != this && o.Group == Group) options = o.Set(options, null);
                value = value.Replace("\"", "").Trim();
                if (value.IndexOf(' ') >= 0) value = "\"" + value + "\"";
            }
            return SteamAccount.SetOption(options, Name, value);
        }

        static string Unquote(string v) { return v.Trim('"'); }

        // 一覧の行に出す、実際に書かれる文字
        public string Text(string value) { string v = Unquote(value ?? Value); return v.Length == 0 ? Name : Name + " " + (v.IndexOf(' ') >= 0 ? "\"" + v + "\"" : v); }

        // 一覧にない（または値が一覧と違う）もの
        public static List<string[]> Unknown(string options)
        {
            return SteamAccount.ListOptions(options).FindAll(delegate(string[] kv) { return !All.Exists(delegate(LaunchOption o) { return o.Is(kv[0]) && o.Fits(kv[1]); }); });
        }

        public static bool SelfTest()
        {
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (LaunchOption o in All)
            {
                if (!names.Add(o.Name) || Avoid.ContainsKey(o.Name)) return false;
                foreach (string a in o.Alias) if (!names.Add(a)) return false;
                string on = o.Set("-x 1", o.Value);   // 付けて外すと元に戻る
                if (o.In(on) != o.Value || o.In("-x 1") != null || o.Set(on, null) != "-x 1") return false;
            }
            Func<string, LaunchOption> f = delegate(string n) { return All.Find(delegate(LaunchOption o) { return o.Name == n; }); };
            foreach (LaunchOption o in All)
            {
                if (All.FindAll(delegate(LaunchOption x) { return x.Name == o.Name; }).Count != 1 || Avoid.ContainsKey(o.Name)) { Console.WriteLine("FAIL option " + o.Name); return false; }
                if (o.In(o.Set("-a", o.Value)) != o.Value || o.Set(o.Set("-a", o.Value), null) != "-a") { Console.WriteLine("FAIL option " + o.Name); return false; }
            }
            return f("-windowed").Set("-novid 1 -full", "") == "-novid 1 -windowed" && f("-novid").In("-novid 1") == "1" && f("-novid").Set("-a -novid 1 -b", null) == "-a -b"
                && f("+reticle_color").Set("", "1 2 3") == "+reticle_color \"1 2 3\"" && f("+reticle_color").In("+reticle_color \"1 2 3\" -b") == "1 2 3"
                && Unknown("-novid +abc 5 +mat_wide_pillarbox 1 +fps_max 0").Count == 2;
        }
    }

    // ---------------------------------------------------------------
    // 更新（GitHub Releases の最新版を調べ、ダウンロードして入れ替える）
    //   1. latest.txt で版と zip の SHA-256 を調べる
    //   2. zip を %APPDATA%\ApexSettingChanger\update に展開し、アプリを閉じる
    //   3. 展開した側の exe が、閉じるのを待ってから元のフォルダへ入れ替え、起動し直す
    // ---------------------------------------------------------------
    public class UpdateInfo
    {
        public Version Version;
        public string Sha256 = "", Notes = "";

        // "version=1.0.1" "sha256=…" "note=…"（note は何行でも）
        public static UpdateInfo Parse(string text)
        {
            UpdateInfo u = new UpdateInfo();
            List<string> notes = new List<string>();
            foreach (string raw in text.Replace("\r", "").Split('\n'))
            {
                string line = raw.Trim().TrimStart('\uFEFF');
                int p = line.IndexOf('=');
                if (p < 0) continue;
                string k = line.Substring(0, p), v = line.Substring(p + 1).Trim();
                if (k == "version" && Regex.IsMatch(v, "^\\d+\\.\\d+\\.\\d+$")) u.Version = new Version(v);
                else if (k == "sha256" && Regex.IsMatch(v, "^[0-9a-fA-F]{64}$")) u.Sha256 = v.ToLowerInvariant();
                else if (k == "note" && v.Length > 0) notes.Add("・" + v);
            }
            u.Notes = string.Join("\n", notes.ToArray());
            return u.Version == null || u.Sha256 == "" ? null : u;
        }
    }

    public static class Updater
    {
        const string Repo = "grozaapex-141/ApexSettingChanger";
        const string ExeName = "ApexSettingChanger.exe";
        public static string ReleasesPage { get { return "https://github.com/" + Repo + "/releases/latest"; } }

        public static Version Current
        {
            get { Version v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version; return new Version(v.Major, v.Minor, v.Build); }
        }

        static string BaseUrl(string tail)
        {
            return "https://github.com/" + Repo + "/releases/" + tail;
        }

        static System.Net.HttpWebResponse Open(string url)
        {
            // .NET Framework 4 の既定は古い TLS なので、GitHub が求める TLS 1.2 を足す
            System.Net.ServicePointManager.SecurityProtocol |= (System.Net.SecurityProtocolType)3072;
            System.Net.HttpWebRequest q = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(url);
            q.UserAgent = "ApexSettingChanger";
            q.Timeout = q.ReadWriteTimeout = 15000;
            return (System.Net.HttpWebResponse)q.GetResponse();
        }

        // 今より新しい版があればその情報、無ければ null
        public static UpdateInfo Check()
        {
            string url = BaseUrl("latest/download/latest.txt");
            if (url == null) return null;
            string text;
            using (System.Net.HttpWebResponse r = Open(url))
            using (StreamReader sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8)) text = sr.ReadToEnd();
            UpdateInfo u = UpdateInfo.Parse(text);
            return u != null && u.Version > Current ? u : null;
        }

        // ダウンロードして展開し、展開した exe の場所を返す
        public static string Download(UpdateInfo u, string updateDir, Action<int> progress)
        {
            byte[] zip;
            using (System.Net.HttpWebResponse r = Open(BaseUrl("download/v" + u.Version + "/ApexSettingChanger.zip")))
            using (Stream s = r.GetResponseStream())
            using (MemoryStream m = new MemoryStream())
            {
                byte[] buf = new byte[65536];
                int n, last = -1;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    m.Write(buf, 0, n);
                    int pct = r.ContentLength > 0 ? (int)(m.Length * 100 / r.ContentLength) : 0;
                    if (pct != last) { last = pct; progress(pct); }
                }
                zip = m.ToArray();
            }
            if (Hash(zip) != u.Sha256) throw new InvalidDataException("ダウンロードしたファイルが壊れています。時間をおいて、もう一度試してください。");
            string dir = Path.Combine(updateDir, u.Version.ToString());
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Extract(zip, dir);
            string exe = Path.Combine(dir, ExeName);
            if (!File.Exists(exe)) throw new InvalidDataException("ダウンロードしたファイルにアプリが入っていません。");
            return exe;
        }

        // zip の一番上のフォルダ（ApexSettingChanger）は除いて展開する
        static void Extract(byte[] zip, string dir)
        {
            string root = Path.GetFullPath(dir) + Path.DirectorySeparatorChar;
            using (System.IO.Compression.ZipArchive z = new System.IO.Compression.ZipArchive(new MemoryStream(zip), System.IO.Compression.ZipArchiveMode.Read))
                foreach (System.IO.Compression.ZipArchiveEntry e in z.Entries)
                {
                    string name = e.FullName.Replace('\\', '/');
                    int p = name.IndexOf('/');
                    if (p >= 0) name = name.Substring(p + 1);
                    if (name.Length == 0 || name.EndsWith("/")) continue;
                    string dst = Path.GetFullPath(Path.Combine(dir, name.Replace('/', Path.DirectorySeparatorChar)));
                    if (!dst.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("ダウンロードしたファイルの中身が正しくありません。");
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    using (Stream s = e.Open()) using (FileStream f = File.Create(dst)) s.CopyTo(f);
                }
        }

        static string Hash(byte[] b)
        {
            using (System.Security.Cryptography.SHA256 h = System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(b)).Replace("-", "").ToLowerInvariant();
        }

        public static bool CanWrite(string dir)
        {
            string t = Path.Combine(dir, "~asc_write_test.tmp");
            try { File.WriteAllText(t, ""); File.Delete(t); return true; } catch { return false; }
        }

        // 展開した側の exe を「入れ替え役」として起動する（このあとすぐアプリを閉じる）
        public static void StartApply(string stagedExe)
        {
            ProcessStartInfo i = new ProcessStartInfo(stagedExe, "--apply-update \"" + Application.ExecutablePath + "\" " + Process.GetCurrentProcess().Id);
            i.UseShellExecute = false;
            i.WorkingDirectory = Path.GetDirectoryName(stagedExe);
            Process.Start(i).Dispose();
        }

        // 入れ替え役: 元のアプリが閉じるのを待ち、入れ替えて起動し直す。失敗したら元に戻して、元の版を起動する
        public static int Apply(string targetExe, int pid, bool launch)
        {
            try { using (Process p = Process.GetProcessById(pid)) p.WaitForExit(30000); } catch { }
            string err = null;
            for (int i = 0; i < 20; i++)   // ウイルス対策ソフトなどが一時的にファイルをつかんでいることがある
            {
                try { Install(Path.GetDirectoryName(Application.ExecutablePath), targetExe); err = null; break; }
                catch (Exception ex) { err = ex.Message; System.Threading.Thread.Sleep(500); }
            }
            if (launch)
            {
                if (err != null)
                {
                    Theme.Init();
                    AppleAlert.Inform(null, AlertIcon.Caution, "更新できませんでした", "今までの版をそのまま使えます。\n" + err);
                }
                ProcessStartInfo i = new ProcessStartInfo(targetExe);
                i.UseShellExecute = false;
                i.WorkingDirectory = Path.GetDirectoryName(targetExe);
                Process.Start(i).Dispose();
            }
            return err == null ? 0 : 1;
        }

        // src の中身を targetExe のフォルダに入れる。中身が同じファイルは触らない。途中で失敗したらすべて元に戻す
        public static void Install(string src, string targetExe)
        {
            string dstDir = Path.GetDirectoryName(targetExe);
            List<string> done = new List<string>(), created = new List<string>();
            List<string> todo = new List<string>();
            src = Path.GetFullPath(src);
            try
            {
                foreach (string f in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
                {
                    string rel = f.Substring(src.Length).TrimStart('\\', '/');
                    string dst = rel == ExeName ? targetExe : Path.Combine(dstDir, rel);
                    byte[] data = File.ReadAllBytes(f);
                    if (File.Exists(dst) && Hash(File.ReadAllBytes(dst)) == Hash(data)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    todo.Add(dst);
                    File.WriteAllBytes(dst + ".new", data);
                }
                foreach (string dst in todo)
                {
                    if (File.Exists(dst))
                    {
                        if (File.Exists(dst + ".old")) { File.SetAttributes(dst + ".old", FileAttributes.Normal); File.Delete(dst + ".old"); }
                        File.Move(dst, dst + ".old");
                        done.Add(dst);
                    }
                    else created.Add(dst);
                    File.Move(dst + ".new", dst);
                }
            }
            catch
            {
                foreach (string dst in created) TryDelete(dst);
                foreach (string dst in done) try { if (File.Exists(dst)) File.Delete(dst); File.Move(dst + ".old", dst); } catch { }
                foreach (string dst in todo) TryDelete(dst + ".new");
                throw;
            }
            foreach (string dst in done) TryDelete(dst + ".old");
        }

        static void TryDelete(string f) { try { if (File.Exists(f)) { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); } } catch { } }

        // 前回の更新で残ったものを消す
        public static void CleanUp(string updateDir)
        {
            TryDelete(Application.ExecutablePath + ".old");
            try { if (Directory.Exists(updateDir)) Directory.Delete(updateDir, true); } catch { }
        }

        public static bool SelfTest()
        {
            UpdateInfo u = UpdateInfo.Parse("\uFEFFversion=1.10.0\r\nsha256=" + new string('A', 64) + "\r\nnote=あ\r\nnote=い\r\n");
            if (u == null || !(u.Version > new Version(1, 9, 0)) || u.Notes != "・あ\n・い") return false;
            if (UpdateInfo.Parse("<html>Not Found</html>") != null || UpdateInfo.Parse("version=1.0.0\nsha256=xyz") != null) return false;
            string t = Path.Combine(Path.GetTempPath(), "asc_update_test_" + Process.GetCurrentProcess().Id);
            try
            {
                string a = Path.Combine(t, "new"), b = Path.Combine(t, "app"), exe = Path.Combine(b, "名前を変えた.exe");
                Directory.CreateDirectory(Path.Combine(a, "fonts")); Directory.CreateDirectory(b);
                File.WriteAllText(Path.Combine(a, ExeName), "new"); File.WriteAllText(Path.Combine(a, "fonts", "f.ttf"), "font");
                File.WriteAllText(exe, "old"); File.WriteAllText(Path.Combine(b, "mine.txt"), "keep");
                Install(a, exe);
                if (File.ReadAllText(exe) != "new" || File.ReadAllText(Path.Combine(b, "fonts", "f.ttf")) != "font" || File.ReadAllText(Path.Combine(b, "mine.txt")) != "keep") return false;
                if (Directory.GetFiles(b, "*", SearchOption.AllDirectories).Length != 3) return false;
                // 途中で失敗したら元に戻る（z.txt と同じ名前のフォルダがあって置けない）
                File.WriteAllText(Path.Combine(a, ExeName), "newer"); File.WriteAllText(Path.Combine(a, "z.txt"), "z");
                Directory.CreateDirectory(Path.Combine(b, "z.txt"));
                bool threw = false;
                try { Install(a, exe); } catch { threw = true; }
                return threw && File.ReadAllText(exe) == "new" && Directory.GetFiles(b, "*", SearchOption.AllDirectories).Length == 3;
            }
            finally { try { Directory.Delete(t, true); } catch { } }
        }
    }

    // ---------------------------------------------------------------
    // 画面に出す項目の定義
    // ---------------------------------------------------------------
    public enum FieldType { Text, Bool, Choice }

    public class FieldDef
    {
        public int File;          // 0=videoconfig, 1=settings, 2=profile
        public string Key;
        public string Label;
        public FieldType Type;
        public string[] Choices;  // "値 : 説明"
        public string[] SyncKeys; // 同じ値を書き込む別のキー
        public string Section;    // 見出し
        public Control Ctrl;
        public Label LabelCtrl;
        public FieldBox Box;      // 入力欄（数値の検証表示用）
        public bool Numeric = true;
        public string Original;   // 読み込み直後の値（変更検出用）
        public bool Missing;
        public string[] Keys;     // 複数のキーを1つの項目で扱う（値は "a|b" の形）
        public Func<string, string> Hint;  // 値の下に出す補足（ゲーム内の表示など）
        public bool AllowCustom = true;    // 選択肢に「その他の値…」を出す
        public bool Slider;                // 0〜1 の値をスライダーで（音量）

        public static FieldDef T(int file, string section, string key, string label)
        { FieldDef f = new FieldDef(); f.File = file; f.Section = section; f.Key = key; f.Label = label; f.Type = FieldType.Text; return f; }
        public static FieldDef B(int file, string section, string key, string label)
        { FieldDef f = T(file, section, key, label); f.Type = FieldType.Bool; return f; }
        public static FieldDef C(int file, string section, string key, string label, params string[] choices)
        { FieldDef f = T(file, section, key, label); f.Type = FieldType.Choice; f.Choices = choices; return f; }
        public FieldDef Sync(params string[] keys) { SyncKeys = keys; return this; }
        public static FieldDef M(int file, string section, string[] keys, string label, params string[] choices)
        { FieldDef f = C(file, section, keys[0], label, choices); f.Keys = keys; f.AllowCustom = false; return f; }
        public FieldDef H(Func<string, string> hint) { Hint = hint; return this; }
        public FieldDef Fixed() { AllowCustom = false; return this; }
        public FieldDef SetSlider() { Slider = true; return this; }
        public string[] AllKeys { get { return Keys ?? new string[] { Key }; } }
    }

    // ---------------------------------------------------------------
    // メイン画面
    // ---------------------------------------------------------------
    public class MainForm : Form
    {
        static readonly string[] FileNames = { "videoconfig.txt", "settings.cfg", "profile.cfg" };

        readonly List<FieldDef> fields = new List<FieldDef>();
        readonly ConfigFile[] files = new ConfigFile[3];
        readonly TextBox[] pathBoxes = new TextBox[3];
        readonly Label[] pathStatus = new Label[3];
        PopupButton roPolicy;
        Label statusLabel;
        PopupButton customFile;
        // 「全項目」画面での変更（保存待ち）
        readonly Dictionary<string, string>[] pendingKeys = { new Dictionary<string, string>(), new Dictionary<string, string>(), new Dictionary<string, string>() };
        readonly Dictionary<string, string> pendingBinds = new Dictionary<string, string>(); // 元の行 → 新しい行
        TextBox customKey, customValue;

        public static string AppDataDir
        {
            get { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ApexSettingChanger"); }
        }
        static string BackupRoot { get { return System.IO.Path.Combine(AppDataDir, "backup"); } }
        static string ConfigPath { get { return System.IO.Path.Combine(AppDataDir, "config.txt"); } }

        // ---- 設定ファイルの場所を自動で探す ----
        static readonly string[] RelFiles = { "local\\videoconfig.txt", "local\\settings.cfg", "profile\\profile.cfg" };

        [DllImport("shell32.dll")]
        static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint flags, IntPtr token, out IntPtr path);

        static string SavedGamesFolder()
        {
            try
            {
                IntPtr p;
                if (SHGetKnownFolderPath(new Guid("4C5C32FF-BB9D-43b0-B5B4-2D72E54EAAA4"), 0, IntPtr.Zero, out p) == 0)
                {
                    string s = Marshal.PtrToStringUni(p);
                    Marshal.FreeCoTaskMem(p);
                    return s;
                }
            }
            catch { }
            return null;
        }

        // Apex フォルダの候補（保存したゲーム、OneDrive、ほかのドライブ、ドキュメント）
        static List<string> CandidateDirs()
        {
            List<string> roots = new List<string>();
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            roots.Add(SavedGamesFolder());
            roots.Add(System.IO.Path.Combine(home, "Saved Games"));
            foreach (string ev in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
            {
                string od = Environment.GetEnvironmentVariable(ev);
                if (!string.IsNullOrEmpty(od)) roots.Add(System.IO.Path.Combine(od, "Saved Games"));
            }
            try
            {
                string user = Environment.UserName;
                foreach (DriveInfo d in DriveInfo.GetDrives())
                    if (d.DriveType == DriveType.Fixed && d.IsReady) roots.Add(System.IO.Path.Combine(d.RootDirectory.FullName, "Users", user, "Saved Games"));
            }
            catch { }
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            roots.Add(docs);
            roots.Add(home);
            List<string> result = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string r in roots)
            {
                if (string.IsNullOrEmpty(r)) continue;
                string dir;
                try { dir = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.Combine(r, "Respawn"), "Apex")); } catch { continue; }
                if (seen.Add(dir)) result.Add(dir);
            }
            return result;
        }

        static string RelPath(string dir, int i) { return System.IO.Path.Combine(dir, RelFiles[i].Replace('\\', System.IO.Path.DirectorySeparatorChar)); }

        // ファイルがいちばん多く見つかったフォルダ（無ければ null）
        static string DetectApexDir()
        {
            string best = null; int bestN = 0;
            foreach (string dir in CandidateDirs())
            {
                int n = 0;
                try { for (int i = 0; i < 3; i++) if (File.Exists(RelPath(dir, i))) n++; } catch { }
                if (n > bestN) { best = dir; bestN = n; }
                if (n == 3) break;
            }
            return best;
        }

        // 見つからないファイルだけ、自動で見つけた場所に置き換える。置き換えた数を返す
        int AutoFillMissingPaths()
        {
            bool any = false;
            for (int i = 0; i < 3; i++) if (!File.Exists(pathBoxes[i].Text.Trim())) any = true;
            if (!any) return 0;
            string dir = DetectApexDir();
            if (dir == null) return 0;
            int n = 0;
            for (int i = 0; i < 3; i++)
            {
                string cand = RelPath(dir, i);
                if (!File.Exists(pathBoxes[i].Text.Trim()) && File.Exists(cand)) { pathBoxes[i].Text = cand; n++; }
            }
            return n;
        }

        void AutoDetectClicked()
        {
            string dir = DetectApexDir();
            if (dir == null)
            {
                AppleAlert.Inform(this, AlertIcon.Caution, "設定ファイルが見つかりませんでした", "Apex を一度起動して設定を変えると、ファイルが作られます。別の場所にある場合は「ファイルの場所」で選んでください。");
                return;
            }
            string[] old = new string[3];
            bool changed = false;
            for (int i = 0; i < 3; i++)
            {
                old[i] = pathBoxes[i].Text;
                string cand = RelPath(dir, i);
                if (File.Exists(cand) && !string.Equals(cand, pathBoxes[i].Text.Trim(), StringComparison.OrdinalIgnoreCase)) { pathBoxes[i].Text = cand; changed = true; }
            }
            if (!changed) { SetStatus("いまの場所が見つかった場所と同じです", false); return; }
            if (!ReloadWithConfirm()) { for (int i = 0; i < 3; i++) pathBoxes[i].Text = old[i]; return; }
            SaveAppConfig();
            SetStatus("設定ファイルの場所を自動で見つけました", false);
        }

        static string DefaultPath(int i)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string baseDir = System.IO.Path.Combine(home, "Saved Games\\Respawn\\Apex");
            if (i == 0) return System.IO.Path.Combine(baseDir, "local\\videoconfig.txt");
            if (i == 1) return System.IO.Path.Combine(baseDir, "local\\settings.cfg");
            return System.IO.Path.Combine(baseDir, "profile\\profile.cfg");
        }

        public MainForm()
        {
            Text = "Apex 設定 " + Updater.Current;
            AutoScaleMode = AutoScaleMode.None;
            Font = Theme.Body;
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(Math.Min(D(1320), wa.Width), Math.Min(D(900), wa.Height));
            MinimumSize = new Size(Math.Min(D(980), wa.Width), Math.Min(D(600), wa.Height));
            StartPosition = FormStartPosition.CenterScreen;

            SuspendLayout();
            DefineFields();
            BuildUi();
            Perf.Mark("BuildUi");
            LoadAppConfig();
            int found = AutoFillMissingPaths();
            ReloadAll();
            if (found > 0) SetStatus("設定ファイルの場所を自動で見つけました", false);
            ResumeLayout(true);
            late = new LateRows(this);
            foreach (SectionRef sr in sections)
                if (sr.Card != null)
                    foreach (Control row in sr.Card.Rows) if (sr.Card.Top + row.Top > (WindowState == FormWindowState.Maximized ? Screen.FromControl(this).Bounds : sr.Stack.Parent.Bounds).Height) late.Add(sr.Card, row);
            Perf.Mark("ReloadAll");
            Shown += delegate { Perf.Mark("Shown"); CheckUpdate(); BeginInvoke((MethodInvoker)delegate { GuideUnblock(false); }); };
            FormClosed += delegate { if (stagedExe != null && applyOnClose) try { Updater.StartApply(stagedExe); } catch (Exception ex) { UpdateFailed(ex.Message); } };
        }

        static double? Num(string v)
        {
            double d;
            if (v != null && double.TryParse(v.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d)) return d;
            return null;
        }
        static string Percent(string v)
        {
            double? d = Num(v);
            return d == null ? "未設定" : Math.Round(d.Value * 100) + "%";
        }


        void DefineFields()
        {
            const int V = 0, S = 1, P = 2;
            // ---- videoconfig.txt（ゲームの「ビデオ」設定と同じ順・同じ選択肢） ----
            fields.Add(FieldDef.M(V, "画面", new[] { "fullscreen", "nowindowborder" }, "ディスプレイモード",
                "1|* : フルスクリーン", "0|1 : ボーダーレスウィンドウ", "0|0 : ウィンドウ"));
            fields.Add(FieldDef.T(V, "画面", "defaultres", "解像度 幅").Sync("last_display_width"));
            fields.Add(FieldDef.T(V, "画面", "defaultresheight", "解像度 高さ").Sync("last_display_height"));
            fields.Add(FieldDef.T(V, "画面", "gamma", "明るさ (gamma)").H(delegate(string v)
            {
                double? g = Num(v);
                if (g == null) return "1.0 = ゲーム内の 50%";
                double pct = Math.Round((1.75 - g.Value) / 0.015);
                return "ゲーム内の明るさ 約 " + Math.Max(0, Math.Min(100, pct)) + "%";
            }));
            fields.Add(FieldDef.M(V, "画面", new[] { "mat_vsync_mode", "mat_backbuffer_count" }, "垂直同期",
                "0|* : 無効", "1|1 : ダブルバッファ", "2|2 : トリプルバッファ", "3|* : アダプティブ", "4|* : アダプティブ (1/2 レート)"));
            fields.Add(FieldDef.B(V, "画面", "dvs_enable", "適応解像度 (DVS)"));
            fields.Add(FieldDef.C(V, "画質", "mat_antialias_mode", "アンチエイリアス", "0 : なし", "12 : TSAA"));
            fields.Add(FieldDef.C(V, "画質", "stream_memory", "テクスチャストリーミング割り当て",
                "0 : なし", "160000 : 非常に低い (2GB)", "300000 : 低 (2〜3GB)", "600000 : 中 (3GB)",
                "1000000 : 高 (4GB)", "2000000 : 非常に高い (6GB)", "3000000 : 最高 (8GB)"));
            fields.Add(FieldDef.M(V, "画質", new[] { "mat_forceaniso", "mat_mip_linear" }, "テクスチャフィルタリング",
                "1|0 : バイリニア", "1|1 : トリリニア", "2|1 : 異方性 2X", "4|1 : 異方性 4X", "8|1 : 異方性 8X", "16|1 : 異方性 16X"));
            fields.Add(FieldDef.C(V, "画質", "mat_picmip", "テクスチャ解像度 (mat_picmip)", "0 : 高", "1 : 中", "2 : 低"));
            fields.Add(FieldDef.C(V, "画質", "ssao_quality", "アンビエントオクルージョン品質", "0 : 無効", "1 : 低", "2 : 高"));
            fields.Add(FieldDef.B(V, "画質", "csm_enabled", "太陽の影"));
            fields.Add(FieldDef.C(V, "画質", "csm_coverage", "太陽の影の範囲", "0 : 最小", "1 : 低", "2 : 高"));
            fields.Add(FieldDef.C(V, "画質", "csm_cascade_res", "太陽の影の詳細", "0 : 最小", "512 : 低", "1024 : 高"));
            fields.Add(FieldDef.B(V, "画質", "shadow_enable", "スポット影"));
            fields.Add(FieldDef.C(V, "画質", "shadow_maxdynamic", "動的スポット影", "0 : 無効", "4 : 有効"));
            fields.Add(FieldDef.B(V, "画質", "volumetric_lighting", "ボリュメトリックライト"));
            fields.Add(FieldDef.C(V, "画質", "r_lod_switch_scale", "モデル詳細 (LOD)", "0.6 : 最小", "0.8 : 低", "1.0 : 中", "2.0 : 高"));
            fields.Add(FieldDef.M(V, "画質", new[] { "cl_particle_fallback_base", "cl_particle_fallback_multiplier" }, "エフェクト詳細",
                "3|2 : 低", "0|1.75 : 中", "0|1 : 高"));
            fields.Add(FieldDef.C(V, "画質", "r_decals", "着弾痕", "0 : 無効", "256 : 有効"));
            fields.Add(FieldDef.C(V, "画質", "cl_ragdoll_maxcount", "ラグドール", "0 : 低", "4 : 中", "8 : 高"));
            fields.Add(FieldDef.T(V, "音", "sound_volume", "マスター音量").H(Percent).SetSlider());

            // ---- settings.cfg ----
            fields.Add(FieldDef.T(S, "マウス", "mouse_sensitivity", "マウス感度"));
            fields.Add(FieldDef.T(S, "マウス", "mouse_zoomed_sensitivity_scalar_0", "ADS 感度倍率"));
            fields.Add(FieldDef.B(S, "マウス", "m_acceleration", "マウス加速"));
            fields.Add(FieldDef.B(S, "マウス", "mouse_use_per_scope_sensitivity_scalars", "光学サイト別の ADS 感度"));
            string[] scopes = { "1x", "2x", "3x", "4x", "6x", "8x", "10x", "予備" };
            for (int i = 1; i < 8; i++)
                fields.Add(FieldDef.T(S, "光学サイト別の ADS 感度", "mouse_zoomed_sensitivity_scalar_" + i, i < 7 ? scopes[i] + " の倍率" : "予備 (scalar_7)"));
            fields.Add(FieldDef.M(S, "遅延", new[] { "gfx_nvnUseLowLatency", "gfx_nvnUseLowLatencyBoost" }, "NVIDIA Reflex",
                "0|0 : 無効", "1|0 : 有効", "1|1 : 有効 + ブースト"));
            fields.Add(FieldDef.B(S, "遅延", "gfx_amdUseLowLatency", "AMD 低遅延モード"));
            fields.Add(FieldDef.T(S, "音", "sound_volume_voice", "ボイスチャット音量").H(Percent).SetSlider());

            // ---- profile.cfg ----
            fields.Add(FieldDef.T(P, "視野", "cl_fovScale", "視野角 (FOV)").H(delegate(string v)
            {
                double? d = Num(v);
                return d != null && d.Value > 1.7001 ? "1.7（約 121°）を超えた分は効きません" : d != null && d.Value > 1.5501 ? "ゲーム内で選べる 110°（1.55）より広い値です" : d != null && d.Value < 0.9999 ? "ゲーム内の下限は 70°（1.0）です" : "片方を入れると、もう片方を計算します";
            }));
            fields.Add(FieldDef.B(P, "視野", "fov_disableAbilityScaling", "アビリティによる FOV 変化を無効"));
            fields.Add(FieldDef.C(P, "視野", "sprint_view_shake_style", "スプリント時の画面の揺れ", "0 : 通常", "1 : 最小").Fixed());
            fields.Add(FieldDef.B(P, "視野", "hud_setting_adsDof", "ADS 時の被写界深度"));
            fields.Add(FieldDef.B(P, "視野", "m_invert_pitch", "マウスの上下反転"));
            fields.Add(FieldDef.T(P, "音量", "sound_volume_sfx", "効果音").H(Percent).SetSlider());
            fields.Add(FieldDef.T(P, "音量", "sound_volume_dialogue", "会話").H(Percent).SetSlider());
            fields.Add(FieldDef.T(P, "音量", "sound_volume_music_game", "試合中の音楽").H(Percent).SetSlider());
            fields.Add(FieldDef.T(P, "音量", "sound_volume_music_lobby", "ロビーの音楽").H(Percent).SetSlider());
            fields.Add(FieldDef.B(P, "音量", "sound_without_focus", "ウィンドウが非アクティブでも音を出す"));
            fields.Add(FieldDef.B(P, "HUD", "hud_setting_minimapRotate", "ミニマップの回転"));
            fields.Add(FieldDef.B(P, "HUD", "hud_setting_showButtonHints", "ボタンのヒントを表示"));
            fields.Add(FieldDef.B(P, "HUD", "net_netGraph2", "パフォーマンスの表示"));
            fields.Add(FieldDef.C(P, "HUD", "colorblind_mode", "色覚モード",
                "0 : オフ", "1 : 1 型色覚 (Protanopia)", "2 : 2 型色覚 (Deuteranopia)", "3 : 3 型色覚 (Tritanopia)").Fixed());
            FieldDef rc = FieldDef.T(P, "HUD", "reticle_color", "レティクルの色 (R G B)"); rc.Numeric = false; fields.Add(rc);
            fields.Add(FieldDef.B(P, "操作", "player_setting_autosprint", "オートスプリント"));
            fields.Add(FieldDef.B(P, "操作", "player_setting_holdtosprint", "長押しでスプリント"));
        }

        // 「？」に出す説明（その設定で何が変わるか）。キーは FieldDef.Key
        static readonly Dictionary<string, string> HelpTexts = new Dictionary<string, string>
        {
            { "fullscreen", "ゲームの表示方法。フルスクリーンは入力遅延が最も少なくなります。ボーダーレスウィンドウは Alt+Tab での切り替えが速い代わりに、遅延が少し増えることがあります。ウィンドウは枠付きで表示します。" },
            { "defaultres", "ゲームを描画する横の画素数。アスペクト比を選んでいると、高さが自動で決まります。" },
            { "defaultresheight", "ゲームを描画する縦の画素数。モニターと同じ解像度にすると最もくっきりします。下げると fps は上がりますが、ぼやけます。" },
            { "gamma", "画面の明るさ。値が小さいほど明るくなります（1.0 がゲーム内の 50%）。暗い場所の敵を見やすくしたいときは値を下げます。" },
            { "mat_vsync_mode", "フレームをモニターの更新に合わせて、画面のずれ（ティアリング）を防ぎます。入力遅延が増えるので、対戦では無効がおすすめです。ダブル／トリプルバッファは待つフレームの数で、アダプティブは fps が下がったときだけ同期を外します。" },
            { "dvs_enable", "負荷が高いときに描画解像度を自動で下げて、fps を保ちます。そのあいだ画面が少しぼやけます。" },
            { "mat_antialias_mode", "物の輪郭のギザギザを滑らかにします。TSAA は滑らかになる代わりに、少しぼやけて負荷も少し増えます。" },
            { "stream_memory", "テクスチャ（物の表面の画像）を読み込んでおくビデオメモリの量。括弧内は必要な VRAM の目安です。グラフィックボードのメモリより大きくすると、カクついたり表面がぼやけたりします。" },
            { "mat_forceaniso", "斜めから見た地面や壁の模様の鮮明さ。異方性の倍率が高いほど遠くまでくっきりします。最近のグラフィックボードなら負荷はほとんど変わりません。" },
            { "mat_picmip", "テクスチャの解像度。低くするとビデオメモリの使用量が減りますが、物の表面がぼやけます。" },
            { "ssao_quality", "物の隅やすき間にできる柔らかい陰影。立体感が増しますが、GPU の負荷が比較的大きい設定です。" },
            { "csm_enabled", "太陽の光による影を描画します。無効にすると負荷が下がりますが、建物や地形の影が消えます。" },
            { "csm_coverage", "太陽の影を描画する距離。高いほど遠くの影まで描かれ、負荷が増えます。" },
            { "csm_cascade_res", "太陽の影の解像度。高いほど影の輪郭がくっきりします。" },
            { "shadow_enable", "照明（スポットライト）による影を描画します。" },
            { "shadow_maxdynamic", "キャラクターなど動くものが照明で落とす影。有効にすると室内で人の影が見えることがありますが、負荷が増えます。" },
            { "volumetric_lighting", "光の筋やもやなど、空気中の光の表現。見た目は良くなりますが、負荷が増え、明るい場所で見通しが悪くなることがあります。" },
            { "r_lod_switch_scale", "遠くのモデルを簡略版に切り替える距離。高いほど遠くまで細かいモデルで描画し、CPU と GPU の負荷が増えます。" },
            { "cl_particle_fallback_base", "爆発・煙・アビリティなどのエフェクトの細かさ。低くすると、乱戦での fps の落ち込みを抑えられます。" },
            { "r_decals", "壁や床に残る弾痕などの表示。無効にすると少し負荷が下がります。" },
            { "cl_ragdoll_maxcount", "倒れたものの物理演算（ラグドール）の数。低くすると CPU の負荷が下がります。" },
            { "sound_volume", "ゲーム全体の音量。ほかの音量は、この音量に対する割合です。" },
            { "mouse_sensitivity", "ADS していないとき（腰だめ）のマウス感度。ゲーム内の「マウス感度」と同じ値です。" },
            { "mouse_zoomed_sensitivity_scalar_0", "ADS 中の感度の倍率。1.0 で腰だめと同じ、0.5 で半分の感度になります。「光学サイト別の ADS 感度」が有効のときは、アイアンサイトと 1 倍サイトの倍率になります。" },
            { "m_acceleration", "マウスを速く動かすほど視点が大きく動くようになります。同じ距離を動かしても向きが変わるので、無効がおすすめです。" },
            { "mouse_use_per_scope_sensitivity_scalars", "有効にすると、「光学サイト別の ADS 感度」でサイトごとに倍率を決められます。無効のときは「ADS 感度倍率」をすべてのサイトに使います。" },
            { "mouse_zoomed_sensitivity_scalar_7", "ゲーム内の設定画面には出てこない予備の値です。普段は変える必要はありません。" },
            { "gfx_nvnUseLowLatency", "NVIDIA のグラフィックボードで入力遅延を減らします。ブーストは GPU のクロックを高く保って、さらに遅延を減らしますが、消費電力が増えます。NVIDIA 以外では効果がありません。" },
            { "gfx_amdUseLowLatency", "AMD のグラフィックボード向けの低遅延の設定です。AMD 以外では効果がありません。" },
            { "sound_volume_voice", "ボイスチャットで聞こえる声の大きさ。" },
            { "cl_fovScale", "視野の広さ。左にゲーム内と同じ度数を入れると、ファイルに書く倍率（右）を計算します。倍率を直接入れることもできます。広いほど周りが見えますが、遠くの物が小さく見え、負荷も少し増えます。ゲーム内で選べるのは 110°（1.55）までで、ゲームが使うのは 1.7（約 121°）までです。" },
            { "fov_disableAbilityScaling", "アビリティ（加速など）を使ったときに視野が広がる演出を止めます。" },
            { "sprint_view_shake_style", "走っているときの画面の揺れ。最小にすると揺れが小さくなり、周りが見やすく、酔いにくくなります。" },
            { "hud_setting_adsDof", "ADS したときに周りをぼかす演出。無効にすると、ADS 中も周りがくっきり見えます。" },
            { "m_invert_pitch", "マウスを前に動かすと下を向くようにします。" },
            { "sound_volume_sfx", "銃声や足音などの効果音の大きさ。" },
            { "sound_volume_dialogue", "レジェンドのセリフやアナウンスの大きさ。" },
            { "sound_volume_music_game", "試合中に流れる音楽の大きさ。足音を聞き取りやすくしたいときは下げます。" },
            { "sound_volume_music_lobby", "ロビーで流れる音楽の大きさ。" },
            { "sound_without_focus", "ほかのウインドウを操作しているときも、ゲームの音を出します。" },
            { "hud_setting_minimapRotate", "有効にすると、ミニマップが向いている方向に合わせて回ります。無効のときは北が常に上です。" },
            { "hud_setting_showButtonHints", "画面にボタン操作のヒントを表示します。" },
            { "net_netGraph2", "画面の隅に fps や通信の遅延などを表示します。" },
            { "colorblind_mode", "色の見分けにくさに合わせて、敵のハイライトなどの色を変えます。" },
            { "reticle_color", "照準（レティクル）の色。赤・緑・青をそれぞれ 0〜255 の数字で、スペースで区切って入れます（例: 255 0 0 で赤）。" },
            { "player_setting_autosprint", "前に進むと自動で走ります。" },
            { "player_setting_holdtosprint", "スプリントのキーを押しているあいだだけ走ります。無効のときは押すたびに切り替えます。" },
        };

        string HelpFor(FieldDef f)
        {
            string h;
            if (!HelpTexts.TryGetValue(f.Key, out h))
            {
                if (f.Key.StartsWith("mouse_zoomed_sensitivity_scalar_")) h = f.Label.Replace(" の倍率", "") + " サイトで ADS したときの感度の倍率。1.0 で腰だめと同じ感度です。「光学サイト別の ADS 感度」が有効のときだけ使われます。";
                else return null;
            }
            return h + "\nキー: " + string.Join(" / ", f.AllKeys);
        }

        Card fileCard;
        Label fileSummary;
        readonly List<Control> pathRows = new List<Control>();

        static int D(int px) { return Theme.D(px); }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyWindowTheme(this);
        }

        static void DarkScroll(Control c)
        {
            c.HandleCreated += delegate { Theme.ApplyWindowTheme(c); };
        }

        // 列（スクロールする縦の並び）。スクロールバーは macOS のオーバーレイ型
        VStack MakeColumn(string title, string sub, out ScrollHost host)
        {
            host = new ScrollHost(Theme.Bg); host.Dock = DockStyle.Fill;
            VStack stack = new VStack(Theme.Bg);
            stack.Padding = new Padding(D(8), 0, D(14), D(24));
            stack.Dock = DockStyle.Top;
            Label h = Theme.MakeLabel(title, Theme.Title2, Theme.LabelColor, Theme.Bg); h.Margin = new Padding(D(2), D(8), 0, 0);
            Label s = Theme.MakeLabel(sub, Theme.Subheadline, Theme.Secondary, Theme.Bg); s.Margin = new Padding(D(3), D(2), 0, 0);
            AddToStack(stack, h); AddToStack(stack, s);
            host.Inner.Controls.Add(stack);
            return stack;
        }

        static void AddToStack(VStack stack, Control c) { stack.Controls.Add(c); }

        // セクション見出し（Headline）＋グループ
        // 検索で絞り込むために、見出しとグループの組を覚えておく
        class SectionRef { public Label Header; public Control Sub; public Card Card; public KeyList List; public VStack Stack; }
        readonly List<SectionRef> sections = new List<SectionRef>();
        readonly Dictionary<Control, string> rowSearch = new Dictionary<Control, string>();
        readonly KeyList[] keyLists = new KeyList[3];
        readonly Label[] keyListHeaders = new Label[3];
        KeyList bindList;
        Label bindHeader, customNote;
        FieldBox searchField;

        Card AddSection(VStack stack, string title)
        {
            Label h = Theme.MakeLabel(title, Theme.Headline, Theme.LabelColor, Theme.Bg);
            h.Margin = new Padding(D(2), D(18), 0, D(7));
            AddToStack(stack, h);
            Card c = new Card();
            AddToStack(stack, c);
            SectionRef r = new SectionRef(); r.Header = h; r.Card = c; r.Stack = stack; sections.Add(r);
            return c;
        }

        KeyList AddListSection(VStack stack, string title, out Label header)
        {
            header = Theme.MakeLabel(title, Theme.Headline, Theme.LabelColor, Theme.Bg);
            header.Margin = new Padding(D(2), D(18), 0, D(7));
            AddToStack(stack, header);
            KeyList l = new KeyList();
            AddToStack(stack, l);
            SectionRef r = new SectionRef(); r.Header = header; r.List = l; r.Stack = stack; sections.Add(r);
            return l;
        }

        // ツールバーの検索欄: すべての列の項目を絞り込む
        void ApplySearch()
        {
            string q = searchField.Box.Text.Trim();
            int hits = 0;
            HashSet<VStack> stacks = new HashSet<VStack>();
            foreach (SectionRef sr in sections) if (stacks.Add(sr.Stack)) { Theme.Redraw(sr.Stack.Parent, false); sr.Stack.SuspendLayout(); }   // 途中の状態を見せない
            foreach (SectionRef sr in sections)
            {
                int vis = 0;
                if (sr.Card != null)
                {
                    foreach (Control row in sr.Card.Rows)
                    {
                        string text;
                        bool m = q.Length == 0 || (rowSearch.TryGetValue(row, out text) && text.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
                        sr.Card.SetRowVisibleQuiet(row, m);
                        if (m) vis++;
                    }
                    sr.Card.Invalidate();
                }
                else { sr.List.SetFilter(q); vis = sr.List.VisibleCount; }
                if (sr.List != null) sr.Header.Text = ListTitle(sr.Header.Text, vis, sr.List.Items.Count);
                sr.Stack.SetChildVisible(sr.Header, vis > 0);
                sr.Stack.SetChildVisible(sr.Card != null ? (Control)sr.Card : sr.List, vis > 0);
                hits += vis;
            }
            if (customNote != null)
                foreach (SectionRef sr in sections) if (sr.Stack.Controls.Contains(customNote)) sr.Stack.SetChildVisible(customNote, q.Length == 0);
            foreach (SectionRef sr in sections) if (sr.Card != null) sr.Card.PerformLayout();
            foreach (VStack st in stacks) { st.ResumeLayout(false); st.PerformLayout(); Theme.Redraw(st.Parent, true); }
            if (q.Length > 0) SetStatus(hits > 0 ? "「" + q + "」に一致する項目 " + hits + " 件" : "「" + q + "」に一致する項目はありません", false);
            else UpdateChangedMarks();
        }

        // 「その他の項目（23）」。絞り込み中は「（3 / 23）」
        static string ListTitle(string title, int shown, int all)
        {
            int p = title.IndexOf('（');
            return (p < 0 ? title : title.Substring(0, p)) + "（" + (shown == all ? "" : shown + " / ") + all + "）";
        }

        Label MakeRowLabel(string text)
        {
            Label l = Theme.MakeLabel(text, Theme.Body, Theme.LabelColor, Theme.Card);
            l.Anchor = AnchorStyles.Left;
            l.Margin = new Padding(0, D(10), D(12), D(10));
            return l;
        }

        // 項目名の下に出す補足（ゲーム内の表示など）
        Label MakeNote()
        {
            return Theme.MakeLabel(" ", Theme.Subheadline, Theme.Secondary, Theme.Card);
        }

        static FormRow AddCardRow(Card card, Label label, Control value, Label note = null, RowMode mode = RowMode.Right)
        {
            FormRow row = new FormRow(label, note, value, mode);
            card.AddRow(row);
            return row;
        }

        // 数値などの短い入力欄（入る文字数に合わせた幅、右寄せ、英数字フォント）
        FieldBox MakeValueField(int width, bool latin)
        {
            FieldBox fb = new FieldBox(HorizontalAlignment.Right);
            fb.Width = D(width); fb.Anchor = AnchorStyles.Right;
            if (latin) fb.Box.Font = Theme.Body;
            return fb;
        }

        static string ChoiceValue(string text)
        {
            if (text == null) return "";
            int p = text.IndexOf(" : ");
            return (p >= 0 ? text.Substring(0, p) : text).Trim();
        }
        static string ChoiceLabel(string text)
        {
            int p = text.IndexOf(" : ");
            return p >= 0 ? text.Substring(p + 3).Trim() : text;
        }

        PopupButton MakePopup(string name)
        {
            PopupButton pb = new PopupButton();
            pb.Anchor = AnchorStyles.Right;
            pb.AccessibleName = name;
            pb.CustomTitle = name;
            return pb;
        }

        Control MakeValueControl(FieldDef f)
        {
            if (f.Type == FieldType.Bool)
            {
                ToggleSwitch t = new ToggleSwitch();
                t.Anchor = AnchorStyles.Right; t.Margin = new Padding(0, D(5), 0, D(5));
                f.Ctrl = t;
                t.CheckedChanged += delegate { UpdateChangedMarks(); };
                return t;
            }
            if (f.Type == FieldType.Choice)
            {
                PopupButton pb = MakePopup(f.Label);
                foreach (string c in f.Choices) pb.Add(ChoiceValue(c), ChoiceLabel(c));
                pb.AllowCustom = f.AllowCustom;
                pb.FitWidth();
                f.Ctrl = pb;
                pb.ValueChanged += delegate { UpdateChangedMarks(); };
                return pb;
            }
            if (f.Slider)
            {
                AppleSlider sl = new AppleSlider();
                sl.Anchor = AnchorStyles.Right;
                f.Ctrl = sl;
                sl.TextChanged += delegate { UpdateChangedMarks(); };
                return sl;
            }
            FieldBox fb = MakeValueField(f.Numeric ? 112 : 150, true);
            f.Ctrl = fb.Box; f.Box = fb;
            fb.Box.TextChanged += delegate { UpdateChangedMarks(); };
            return fb;
        }

        // ---- 視野角: 度数と倍率の片方を入れると、もう片方を計算 ----
        // ゲームと同じ式: 倍率 = 1 + (度数 - 70) / 40 × 0.55（ゲーム本体 v3.0.2.40 で確認）
        public static double FovToScale(double deg) { return Math.Round(1 + (deg - 70) * 0.01375, 5); }
        public static double ScaleToFov(double scale) { return Math.Round(70 + (scale - 1) / 0.01375, 1); }

        Control BuildFovValue(FieldDef f, FieldBox scale)
        {
            System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
            FieldBox deg = MakeValueField(66, true); deg.Box.AccessibleName = "視野角の度数";
            tip.SetToolTip(deg.Box, "ゲーム内の度数（例: 110）");
            Label unit = Theme.MakeLabel("°", Theme.Body, Theme.LabelColor, Theme.Card); unit.AutoSize = false; unit.Margin = new Padding(D(2), 0, D(8), 0);
            scale.Width = D(88);
            HBox box = new HBox(Theme.Card);
            box.Controls.AddRange(new Control[] { deg, unit, scale });
            int w = 0; foreach (Control c in box.Controls) w += Lay.W(c) + c.Margin.Horizontal;
            box.Width = w; box.Height = box.HeightFor(w);
            f.Ctrl.EnabledChanged += delegate { deg.Box.Enabled = f.Ctrl.Enabled; };
            bool sync = false;
            deg.Box.TextChanged += delegate
            {
                if (sync) return;
                // 「110°」「１１０度」のように入れてもよい
                double? d = Num(deg.Box.Text.Normalize(NormalizationForm.FormKC).Replace("°", "").Replace("度", ""));
                deg.Invalid = d == null || d.Value < 1 || d.Value >= 180;
                if (deg.Invalid) return;
                sync = true; f.Ctrl.Text = FovToScale(d.Value).ToString("0.0####", inv); sync = false;
            };
            MethodInvoker show = delegate
            {
                double? v = Num(f.Ctrl.Text);
                sync = true; deg.Box.Text = v == null ? "" : ScaleToFov(v.Value).ToString("0.#", inv); deg.Invalid = false; sync = false;
            };
            f.Ctrl.TextChanged += delegate { if (!sync) show(); };
            deg.Box.Leave += delegate { if (deg.Invalid) show(); };
            return box;
        }

        // ---- 解像度: 比率を選ぶと、幅か高さの片方を入れるだけでもう片方を計算 ----
        static readonly int[][] Ratios = { new[] { 16, 9 }, new[] { 16, 10 }, new[] { 4, 3 }, new[] { 5, 4 } };
        PopupButton aspectPop;
        FieldDef resW, resH;
        bool resSyncing;
        Label resNote;

        int[] CurrentRatio
        {
            get { int i; return aspectPop != null && int.TryParse(aspectPop.Value, out i) && i >= 0 && i < Ratios.Length ? Ratios[i] : null; }
        }

        void ResolutionEdited(bool widthEdited)
        {
            if (resSyncing || loading) return;
            int[] r = CurrentRatio;
            if (r == null) { UpdateResNote(); return; }
            int v;
            string src = (widthEdited ? resW : resH).Ctrl.Text.Trim();
            if (!int.TryParse(src, out v) || v <= 0) { UpdateResNote(); return; }
            resSyncing = true;
            if (widthEdited) resH.Ctrl.Text = ((int)Math.Round(v * (double)r[1] / r[0])).ToString();
            else resW.Ctrl.Text = ((int)Math.Round(v * (double)r[0] / r[1])).ToString();
            resSyncing = false;
            UpdateResNote();
        }

        // 読み込んだ幅と高さから比率を判定（1px 以内の誤差は同じ比率とみなす。例: 1366×768 → 16:9）
        void DetectRatio()
        {
            int w, h;
            string val = "custom";
            if (int.TryParse(resW.Ctrl.Text.Trim(), out w) && int.TryParse(resH.Ctrl.Text.Trim(), out h) && w > 0 && h > 0)
                for (int i = 0; i < Ratios.Length; i++)
                    if (Math.Abs(w * (double)Ratios[i][1] / Ratios[i][0] - h) <= 1.0) { val = i.ToString(); break; }
            aspectPop.Value = val;
            UpdateResNote();
        }

        void UpdateResNote()
        {
            if (resNote == null) return;
            int w, h;
            if (int.TryParse(resW.Ctrl.Text.Trim(), out w) && int.TryParse(resH.Ctrl.Text.Trim(), out h) && w > 0 && h > 0)
            {
                int[] r = CurrentRatio;
                resNote.Text = r != null ? "幅か高さを入れると、もう片方を " + r[0] + ":" + r[1] + " で計算します"
                                         : "比率 " + (Math.Round(w / (double)h, 3)).ToString(System.Globalization.CultureInfo.InvariantCulture) + " : 1（自由入力）";
            }
            else resNote.Text = "幅と高さは数値で入力します";
        }

        Control BuildAspectRow(Card card)
        {
            aspectPop = MakePopup("アスペクト比");
            for (int i = 0; i < Ratios.Length; i++) aspectPop.Add(i.ToString(), Ratios[i][0] + ":" + Ratios[i][1]);
            aspectPop.Add("custom", "自由入力");
            aspectPop.FitWidth();
            aspectPop.ValueChanged += delegate { ResolutionEdited(true); };
            resNote = MakeNote();
            Label arl = MakeRowLabel("アスペクト比");
            ((MixLabel)arl).SetHelp("アスペクト比", "画面の縦横の比率。選んでおくと、解像度の幅か高さの片方を入れるだけで、もう片方をこの比率で計算します（例: 5:4 で高さ 2160 → 幅 2700）。ファイルには書き込まれません。");
            FormRow ar = AddCardRow(card, arl, aspectPop, resNote);
            rowSearch[ar] = "アスペクト比 解像度 defaultres";
            return aspectPop;
        }

        readonly Dictionary<FieldDef, Label> hintLabels = new Dictionary<FieldDef, Label>();
        readonly ThemedTip tip = new ThemedTip();
        DisclosureButton fileToggle;
        AppleButton saveButton, updateButton;

        void BuildUi()
        {
            BackColor = Theme.Bg;
            ForeColor = Theme.LabelColor;
            Icon appIcon = Theme.MakeAppIcon();
            if (appIcon != null) Icon = appIcon;

            // ---- ツールバー（上部）: タイトル・状態・操作。macOS では重要な操作をウインドウ下端に置かない ----
            Panel toolbar = new Panel(); toolbar.Dock = DockStyle.Top; toolbar.Height = D(64); toolbar.BackColor = Theme.Toolbar;
            toolbar.Paint += delegate(object s, PaintEventArgs e) { using (Pen p = new Pen(Theme.Separator)) e.Graphics.DrawLine(p, 0, toolbar.Height - 1, toolbar.Width, toolbar.Height - 1); };
            Label title = Theme.MakeLabel("Apex 設定", Theme.Headline, Theme.LabelColor, Theme.Toolbar);
            title.Anchor = AnchorStyles.Left | AnchorStyles.Bottom; title.Margin = new Padding(0);
            statusLabel = Theme.MakeLabel("", Theme.Subheadline, Theme.Secondary, Theme.Toolbar);
            statusLabel.Anchor = AnchorStyles.Left | AnchorStyles.Top; statusLabel.Margin = new Padding(0, D(2), 0, 0);

            AppleButton all = new AppleButton("表で編集…", ButtonKind.Secondary);
            searchField = new FieldBox(HorizontalAlignment.Left); searchField.Search = true;
            searchField.BackColor = Theme.Toolbar; searchField.Width = D(210);
            searchField.Box.AccessibleName = "項目を検索";
            searchField.SetPlaceholder("検索");
            searchField.Box.TextChanged += delegate
            {
                ApplySearch();
                foreach (Label h in keyListHeaders) ((ScrollableControl)h.Parent.Parent).AutoScrollPosition = Point.Empty;   // 見つかった項目を上から見せる
            };
            searchField.Box.KeyDown += delegate(object s2, KeyEventArgs e2) { if (e2.KeyCode == Keys.Escape) { e2.SuppressKeyPress = true; searchField.Box.Text = ""; } };
            all.Click += delegate { ShowAllSettings(); };
            AppleButton backup = new AppleButton("バックアップ", ButtonKind.Secondary);
            backup.ShowChevron = true;
            bool bkClosed = false;
            backup.MouseDown += delegate { bkClosed = AppleMenu.PressCloses(backup); };
            backup.MouseUp += delegate { bkClosed = false; };   // クリックの後に届く。外で離したときに、次のキー操作を無視しないように
            backup.Click += delegate
            {
                bool again = bkClosed; bkClosed = false;
                if (again) return;
                ContextMenuStrip bkMenu = AppleMenu.Create();
                AppleMenu.Track(bkMenu, backup); backup.Open = true;
                bkMenu.Items.Add("バックアップのフォルダを開く", null, delegate { Directory.CreateDirectory(BackupRoot); Process.Start("explorer.exe", "\"" + BackupRoot + "\""); });
                bkMenu.Items.Add("バックアップから復元…", null, delegate { RestoreBackup(); });
                foreach (ToolStripItem it in bkMenu.Items) AppleMenu.Style(it);
                bkMenu.Closed += delegate { backup.Open = false; BeginInvoke((MethodInvoker)delegate { bkMenu.Dispose(); }); };
                bkMenu.Show(backup, new Point(0, backup.Height + D(4)));
            };
            AppleButton reload = new AppleButton("読み込み直す", ButtonKind.Secondary);
            reload.Click += delegate { ReloadWithConfirm(); };
            saveButton = new AppleButton("保存", ButtonKind.Primary);
            saveButton.Click += delegate { SaveAll(); };
            updateButton = new AppleButton("", ButtonKind.Primary);
            updateButton.Visible = false;
            updateButton.Click += delegate { UpdateClicked(); };
            title.AutoSize = false; statusLabel.AutoSize = false;
            toolbar.Controls.AddRange(new Control[] { title, statusLabel, updateButton, searchField, all, backup, reload, saveButton });
            // 左にタイトルと状態（2行を上下中央に）、右にボタン（間隔 8px、主な操作の前は 16px）
            toolbar.Layout += delegate
            {
                int h = toolbar.Height - 1;
                int th = Lay.H(title, 0), sh = Lay.H(statusLabel, 0), gapV = D(2);
                int y0 = (h - th - gapV - sh) / 2;
                int x = toolbar.Width - D(18);
                Control[] right = { saveButton, reload, backup, all, searchField, updateButton };
                for (int i = 0; i < right.Length; i++)
                {
                    Control b = right[i];
                    if (b == updateButton && !updateShown) continue;
                    x -= b.Width;
                    b.SetBounds(x, (h - b.Height) / 2, b.Width, b.Height);
                    x -= i == 0 || i == 3 || i == 4 ? D(16) : D(8);
                }
                int tw = Math.Max(1, x - D(22) - D(12));
                title.SetBounds(D(22), y0, Math.Min(tw, Lay.W(title)), th);
                statusLabel.SetBounds(D(22), y0 + th + gapV, tw, sh);
            };
            // ツールチップは操作の名前とショートカット
            tip.SetToolTip(all, "すべてのキーを表で並べ替え・編集（Ctrl+E）");
            tip.SetToolTip(searchField.Box, "すべての項目から探す（Ctrl+F）");
            tip.SetToolTip(backup, "バックアップを開く・復元する");
            tip.SetToolTip(reload, "ファイルを読み込み直す（F5）");
            tip.SetToolTip(saveButton, "ファイルに保存（Ctrl+S）");

            // ---- 設定ファイル（普段は概要だけ。開閉ボタンで場所を表示） ----
            VStack filePanel = new VStack(Theme.Bg); filePanel.Dock = DockStyle.Top;
            filePanel.Padding = new Padding(D(22), D(16), D(22), D(8));   // 下にも余白: スクロールした中身がグループに接しないように
            fileCard = new Card();
            List<FormRow> fileRows = new List<FormRow>();
            {
                HBox sum = new HBox(Theme.Card);
                fileSummary = Theme.MakeLabel("", Theme.Body, Theme.Secondary, Theme.Card); fileSummary.AutoSize = false; fileSummary.Margin = new Padding(0);
                fileToggle = new DisclosureButton("ファイルの場所");
                fileToggle.Margin = new Padding(D(8), D(7), 0, D(7));
                fileToggle.Toggled += delegate { SetPathRowsVisible(fileToggle.Expanded); };
                AppleButton detect = new AppleButton("自動で探す", ButtonKind.Secondary);
                detect.Margin = new Padding(D(8), D(7), 0, D(7));
                detect.Click += delegate { AutoDetectClicked(); };
                tip.SetToolTip(detect, "保存したゲームや OneDrive から設定ファイルを探す");
                sum.Controls.Add(fileSummary); sum.Controls.Add(detect); sum.Controls.Add(fileToggle); sum.Fill = fileSummary;
                Label sfl = MakeRowLabel("設定ファイル");
                ((MixLabel)sfl).SetHelp("設定ファイル", "Apex の設定が入っている 3 つのファイルを読み込めたかを表示します。「自動で探す」で場所を探し直し、「ファイルの場所」で場所を確認・変更できます。");
                fileRows.Add(AddCardRow(fileCard, sfl, sum, null, RowMode.Fill));
            }
            for (int i = 0; i < 3; i++)
            {
                int idx = i;
                HBox row = new HBox(Theme.Card);
                FieldBox fb = new FieldBox(HorizontalAlignment.Left); fb.Margin = new Padding(0, D(6), 0, D(6)); pathBoxes[i] = fb.Box;
                fb.Box.Font = Theme.Body;
                fb.Box.AccessibleName = FileNames[i] + " の場所";
                fb.Box.TextChanged += delegate { tip.SetToolTip(fb.Box, fb.Box.Text); }; // 長いパスも全体を確認できるように
                MethodInvoker commit = delegate { if (files[idx] == null || fb.Box.Text.Trim() != files[idx].Path) PathChanged(idx); };
                fb.Box.Leave += delegate { commit(); };
                fb.Box.KeyDown += delegate(object s2, KeyEventArgs e2) { if (e2.KeyCode == Keys.Enter) commit(); };
                AppleButton b = new AppleButton("選択…", ButtonKind.Secondary); b.Height = D(26); b.Margin = new Padding(D(10), 0, D(4), 0);
                b.AccessibleName = FileNames[i] + " を選択";
                b.Click += delegate { BrowseFile(idx); };
                Label st = Theme.MakeLabel("", Theme.Subheadline, Theme.Secondary, Theme.Card); st.AutoSize = false;
                st.MinimumSize = new Size(D(200), 0); st.Margin = new Padding(D(8), 0, 0, 0);
                pathStatus[i] = st;
                row.Controls.Add(fb); row.Controls.Add(b); row.Controls.Add(st); row.Fill = fb;
                Label pl = MakeRowLabel(FileNames[i]);
                ((MixLabel)pl).SetHelp(FileNames[i], new[] {
                    "ビデオ設定（解像度・画質・表示モードなど）のファイル。通常は Saved Games\\Respawn\\Apex\\local にあります。",
                    "マウス感度・キー割り当て・遅延対策・ボイスチャットなどのファイル。通常は Saved Games\\Respawn\\Apex\\local にあります。",
                    "視野角・音量・HUD・コントローラーなどのファイル。通常は Saved Games\\Respawn\\Apex\\profile にあります。" }[i]
                    + "右の欄に場所を入れるか、「選択…」で選びます。");
                FormRow fr = AddCardRow(fileCard, pl, row, null, RowMode.Fill);
                fileRows.Add(fr);
                pathRows.Add(fr);
            }
            {
                roPolicy = MakePopup("保存後の読み取り専用");
                roPolicy.Add("0", "元に戻す（おすすめ）"); roPolicy.Add("1", "常に読み取り専用にする"); roPolicy.Add("2", "読み取り専用にしない");
                roPolicy.FitWidth(); roPolicy.Value = "0";
                roPolicy.ValueChanged += delegate { SaveAppConfig(); };
                Label rol = MakeRowLabel("保存後の読み取り専用");
                ((MixLabel)rol).SetHelp("保存後の読み取り専用", "Apex が起動時に設定を書き戻さないように、ファイルを読み取り専用にしておくことがあります。保存のときは読み取り専用を自動で外して書き込み、そのあとここで選んだ状態にします。");
                fileRows.Add(AddCardRow(fileCard, rol, roPolicy, null, RowMode.Left));
            }
            // ---- Steam の起動オプション ----
            Card steamCard = new Card(); steamCard.Margin = new Padding(0, D(10), 0, 0);
            fileRows.Add(BuildSteamRow(steamCard));

            // 項目名の列の幅をそろえる
            int labelCol = 0;
            foreach (FormRow fr in fileRows) labelCol = Math.Max(labelCol, Lay.W(fr.Label));
            foreach (FormRow fr in fileRows) fr.LabelWidth = labelCol + D(24);
            filePanel.Controls.Add(fileCard);
            filePanel.Controls.Add(steamCard);

            Perf.Mark("ui top");
            // ---- 3列 ----
            TableLayoutPanel body = new TableLayoutPanel();
            body.Dock = DockStyle.Fill; body.BackColor = Theme.Bg;
            body.ColumnCount = 3; body.RowCount = 1;
            body.Padding = new Padding(D(14), 0, D(8), 0);
            for (int i = 0; i < 3; i++) body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            string[] colTitles = { "ビデオ", "マウス・入力", "視野・サウンド・HUD" };
            VStack[] stacks = new VStack[3];
            for (int i = 0; i < 3; i++)
            {
                ScrollHost host;
                stacks[i] = MakeColumn(colTitles[i], FileNames[i], out host);
                host.Margin = new Padding(0);
                body.Controls.Add(host, i, 0);
            }

            string[] lastSection = new string[3];
            Card[] currentCard = new Card[3];
            foreach (FieldDef f in fields)
            {
                if (lastSection[f.File] != f.Section)
                {
                    lastSection[f.File] = f.Section;
                    currentCard[f.File] = AddSection(stacks[f.File], f.Section);
                }
                if (f.Key == "defaultres") BuildAspectRow(currentCard[f.File]);
                Control value = MakeValueControl(f);
                if (f.Key == "cl_fovScale") value = BuildFovValue(f, (FieldBox)value);
                Label lbl = MakeRowLabel(f.Label);
                Label note = null;
                if (f.Hint != null)
                {
                    note = MakeNote();
                    hintLabels[f] = note;
                    FieldDef ff = f;
                    Label nt = note;
                    f.Ctrl.TextChanged += delegate { nt.Text = ff.Hint(GetCtrlValue(ff)); };
                }
                if (f.Key == "defaultres") { resW = f; f.Ctrl.TextChanged += delegate { ResolutionEdited(true); }; }
                if (f.Key == "defaultresheight") { resH = f; f.Ctrl.TextChanged += delegate { ResolutionEdited(false); }; }
                f.LabelCtrl = lbl;
                f.Ctrl.AccessibleName = f.Label;
                string keys = string.Join(" / ", f.AllKeys);
                string help = HelpFor(f);
                if (help != null) ((MixLabel)lbl).SetHelp(f.Label, help);
                else tip.SetToolTip(lbl, keys);
                tip.SetToolTip(f.Ctrl, keys);
                FormRow fr = AddCardRow(currentCard[f.File], lbl, value, note);
                rowSearch[fr] = f.Label + " " + keys + " " + f.Section;
            }

            Perf.Mark("ui rows");
            // ---- ファイルにあるほかのキーとキー割り当ても、同じ画面にすべて並べる ----
            for (int i = 0; i < 3; i++)
            {
                keyLists[i] = AddListSection(stacks[i], "その他の項目", out keyListHeaders[i]);
                keyLists[i].ItemChanged += delegate(KeyItem it)
                {
                    int fi = (int)it.Tag;
                    if (it.Changed) pendingKeys[fi][it.Label] = it.Value; else pendingKeys[fi].Remove(it.Label);
                    UpdateChangedMarks();
                };
            }
            bindList = AddListSection(stacks[1], "キー割り当て", out bindHeader);
            bindList.ValueWidth = D(110);
            bindList.ItemChanged += delegate(KeyItem it)
            {
                string orig = (string)it.Tag;
                string cur = pendingBinds.ContainsKey(orig) ? pendingBinds[orig] : orig;
                string nl = ConfigFile.MakeBindLine(orig, it.Value, ConfigFile.BindRe.Match(cur).Groups[4].Value);
                if (nl == orig) pendingBinds.Remove(orig); else pendingBinds[orig] = nl;
                UpdateChangedMarks();
            };

            // ---- その他のキー ----
            {
                Card card = AddSection(stacks[2], "キーを追加");
                customFile = MakePopup("ファイル");
                for (int i = 0; i < 3; i++) customFile.Add(i.ToString(), FileNames[i]);
                customFile.FitWidth(); customFile.Value = "1";
                FieldBox k = MakeValueField(170, true); customKey = k.Box; k.SetPlaceholder("例: fps_max"); customKey.AccessibleName = "キー名";
                FieldBox v = MakeValueField(112, true); customValue = v.Box; v.SetPlaceholder("変更しない"); customValue.AccessibleName = "新しい値";
                customKey.Leave += delegate { ShowCustomCurrent(); };
                customValue.TextChanged += delegate { UpdateChangedMarks(); };
                customFile.ValueChanged += delegate { ShowCustomCurrent(); };
                Label l1 = MakeRowLabel("ファイル"), l2 = MakeRowLabel("キー名"), l3 = MakeRowLabel("新しい値");
                ((MixLabel)l1).SetHelp("ファイル", "キーを書き込むファイルを選びます。");
                ((MixLabel)l2).SetHelp("キー名", "書き込むキーの名前（例: fps_max）。ファイルにすでにあるキーなら、今の値が下に表示されます。");
                ((MixLabel)l3).SetHelp("新しい値", "保存するときにこの値を書き込みます。ファイルに無いキーは新しく追加されます。空のままなら何もしません。");
                AddCardRow(card, l1, customFile);
                AddCardRow(card, l2, k);
                AddCardRow(card, l3, v);
                customNote = Theme.MakeLabel("ファイルに無いキーを新しく追加します。", Theme.Subheadline, Theme.Secondary, Theme.Bg);
                customNote.Margin = new Padding(D(2), D(6), 0, 0);
                AddToStack(stacks[2], customNote);
            }

            Perf.Mark("ui add");
            Controls.Add(body);
            Controls.Add(filePanel);
            Controls.Add(toolbar);
            // Tab キーは見た目の順（上から下）に動く。開いた直後は、入力欄にカーソルを置かない
            toolbar.TabIndex = 0; filePanel.TabIndex = 1; body.TabIndex = 2;
            ActiveControl = fields[0].Ctrl;
            KeyPreview = true;
            KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Control && e.KeyCode == Keys.S) { e.SuppressKeyPress = true; SaveAll(); }
                else if (e.KeyCode == Keys.F5 || (e.Control && e.KeyCode == Keys.R)) { e.SuppressKeyPress = true; ReloadWithConfirm(); }
                else if (e.Control && e.KeyCode == Keys.E) { e.SuppressKeyPress = true; ShowAllSettings(); }
                else if (e.Control && e.KeyCode == Keys.F) { e.SuppressKeyPress = true; searchField.Box.Focus(); searchField.Box.SelectAll(); }
            };
            FormClosing += OnClosingAsk;
            SetPathRowsVisible(false);
        }

        int CustomFileIndex { get { int i; return int.TryParse(customFile.Value, out i) ? i : 1; } }
        int RoPolicyIndex { get { int i; return int.TryParse(roPolicy.Value, out i) ? i : 0; } }

        void SetPathRowsVisible(bool visible)
        {
            foreach (Control c in pathRows) fileCard.SetRowVisible(c, visible);
            fileToggle.Expanded = visible;
        }

        // ---------------- 値の出し入れ ----------------
        string GetCtrlValue(FieldDef f)
        {
            if (f.Type == FieldType.Bool) return ((CheckBox)f.Ctrl).Checked ? "1" : "0";
            if (f.Type == FieldType.Choice) return ((PopupButton)f.Ctrl).Value;
            return f.Ctrl.Text.Trim();
        }

        void SetCtrlValue(FieldDef f, string value)
        {
            if (f.Type == FieldType.Bool)
            {
                double? d = Num(value);
                ((CheckBox)f.Ctrl).Checked = d != null && d.Value != 0;
            }
            else if (f.Type == FieldType.Choice)
            {
                ((PopupButton)f.Ctrl).Value = value ?? "";
                if (hintLabels.ContainsKey(f)) hintLabels[f].Text = f.Hint(value);
            }
            else f.Ctrl.Text = value ?? "";
        }

        // ファイルから項目の値を読む（複数キーの項目は "a|b"）
        string ReadField(FieldDef f, out bool missing)
        {
            ConfigFile cf = files[f.File];
            missing = false;
            List<string> parts = new List<string>();
            foreach (string k in f.AllKeys)
            {
                string v = cf.Loaded ? cf.Get(k) : null;
                if (v == null) { missing = true; v = ""; }
                parts.Add(v);
            }
            if (f.Keys == null && missing) return null;
            return string.Join("|", parts.ToArray());
        }

        // 複数キーの項目の、あるキーの部分
        static string PartFor(FieldDef f, string value, string key)
        {
            if (f.Keys == null) return value;
            string[] parts = (value ?? "").Split('|');
            for (int i = 0; i < f.Keys.Length; i++)
                if (string.Equals(f.Keys[i], key, StringComparison.OrdinalIgnoreCase)) return i < parts.Length ? parts[i] : "";
            return value;
        }
        static string WithPart(FieldDef f, string value, string key, string part)
        {
            if (f.Keys == null) return part;
            string[] parts = (value ?? "").Split('|');
            if (parts.Length != f.Keys.Length) { parts = new string[f.Keys.Length]; for (int i = 0; i < parts.Length; i++) parts[i] = ""; }
            for (int i = 0; i < f.Keys.Length; i++)
                if (string.Equals(f.Keys[i], key, StringComparison.OrdinalIgnoreCase)) parts[i] = part;
            return string.Join("|", parts);
        }

        // ---------------- Steam の起動オプション ----------------
        List<SteamAccount> steamAccounts = new List<SteamAccount>();
        SteamAccount steam;            // 選んでいるアカウント（Steam 版の Apex が無ければ null）
        FieldBox steamField;
        MixLabel steamLabel;
        PopupButton steamPop;
        AppleButton steamAdd;
        HBox steamRow;
        Pulldown steamMenu;            // 起動オプションのプルダウン。一度作ったら使い回す
        LateRows steamMenuLate, late;
        MethodInvoker steamMenuSync;   // 開くときに、今の起動オプションに合わせる
        string steamMenuUnknown;       // 作ったときの「一覧にないもの」
        bool keepSteam;                // 読み込み直しても、入力中の起動オプションを残す

        FormRow BuildSteamRow(Card card)
        {
            steamLabel = (MixLabel)MakeRowLabel("Steam の起動オプション");
            steamLabel.SetHelp("Steam の起動オプション", "Steam の「プロパティ」→「一般」→「起動オプション」と同じものです。空にすると起動オプションなしになります。「オプションを選ぶ」で、説明を見ながら付け外しできます。\n"
                + "Steam に入れられるのは " + SteamAccount.MaxLength + " 文字ほどまでという報告があります。\n"
                + "Steam が起動しているときは、保存するときに Steam を再起動します。");
            steamRow = new HBox(Theme.Card);
            steamField = new FieldBox(HorizontalAlignment.Left); steamField.Margin = new Padding(0, D(6), 0, D(6));
            steamField.Box.Font = Theme.Body;
            steamField.Box.AccessibleName = "Steam の起動オプション";
            steamField.Box.TextChanged += delegate { tip.SetToolTip(steamField.Box, steamField.Box.Text); steamField.Invalid = SteamText.Length > SteamAccount.MaxLength; UpdateChangedMarks(); };
            steamPop = MakePopup("Steam のアカウント"); steamPop.Margin = new Padding(D(10), 0, 0, 0);
            steamPop.ValueChanged += delegate
            {
                SteamAccount next = steamAccounts.Find(delegate(SteamAccount a) { return a.AccountId == steamPop.Value; });
                if (next == null || next == steam) return;
                if (SteamDirty && AppleAlert.Show(this, AlertIcon.Caution, "起動オプションの変更を破棄しますか？", "別のアカウントに切り替えると、入力した内容は失われます。",
                    new string[] { "キャンセル", "切り替える" }, 0, 0, 1) != 1) { steamPop.Value = steam.AccountId; return; }
                steam = next; steamField.Box.Text = steam.Value; UpdateChangedMarks();
            };
            steamAdd = new AppleButton("オプションを選ぶ", ButtonKind.Secondary); steamAdd.ShowChevron = true; steamAdd.Height = D(26);
            steamAdd.Margin = new Padding(D(10), 0, 0, 0);
            steamAdd.AccessibleName = "起動オプションを選ぶ";
            bool wasOpen = false;
            steamAdd.MouseDown += delegate { wasOpen = steamMenu != null && steamMenu.WasOpen; };
            steamAdd.MouseUp += delegate { wasOpen = false; };
            steamAdd.Click += delegate
            {
                bool w = wasOpen; wasOpen = false;
                if (w) steamMenu.Dismiss(); else ShowSteamOptions();
            };
            steamRow.Controls.Add(steamField); steamRow.Controls.Add(steamAdd); steamRow.Fill = steamField;
            return AddCardRow(card, steamLabel, steamRow, null, RowMode.Fill);
        }

        // 起動オプションを選ぶプルダウン。スイッチを切り替えると、すぐ入力欄に反映する（Steam に書くのは「保存」のとき）
        void ShowSteamOptions()
        {
            if (steam == null) return;
            string unknown = "";
            Perf.Mark("menu start");
            foreach (string[] kv in LaunchOption.Unknown(SteamText)) unknown += kv[0] + " " + kv[1] + "\n";
            if (steamMenu == null || unknown != steamMenuUnknown)
            {
                if (steamMenu != null) steamMenu.Dispose();
                Perf.Mark("menu options");
                steamMenu = BuildSteamMenu(); steamMenuUnknown = unknown;
                Perf.Mark("menu build");
            }
            steamMenuSync();
            Perf.Mark("menu sync");
            steamMenu.ShowUnder(steamAdd, D(640), D(620));
            Perf.Mark("menu show");
        }

        Pulldown BuildSteamMenu()
        {
            Pulldown dlg = new Pulldown();
            dlg.Text = "起動オプションを選ぶ"; dlg.AccessibleName = dlg.Text;
            dlg.VisibleChanged += delegate { steamAdd.Open = dlg.Visible; };

            string cur = SteamText;
            bool loading = false;
            List<MethodInvoker> refresh = new List<MethodInvoker>();
            List<SectionRef> secs = new List<SectionRef>();
            Dictionary<Control, string> words = new Dictionary<Control, string>();

            // ---- 上: 検索 ----
            HBox top = new HBox(Theme.Bg); top.Dock = DockStyle.Top; top.Height = D(50); top.Padding = new Padding(0);
            FieldBox searchBox = new FieldBox(HorizontalAlignment.Left); searchBox.Search = true;
            searchBox.BackColor = Theme.Bg; searchBox.Margin = new Padding(D(16), 0, D(16), 0);
            searchBox.Box.AccessibleName = "起動オプションを検索"; searchBox.SetPlaceholder("検索");
            top.Controls.Add(searchBox); top.Fill = searchBox;

            // ---- 下: 文字数 ----
            Panel bottom = new Panel(); bottom.Dock = DockStyle.Bottom; bottom.BackColor = Theme.Bg; bottom.Height = D(34);
            WrapLabel count = new WrapLabel("", Theme.Subheadline, Theme.Secondary); count.BackColor = Theme.Bg; count.Align = -1;
            bottom.Controls.Add(count);
            bottom.Paint += delegate(object s, PaintEventArgs e) { using (Pen p = new Pen(Theme.Separator)) e.Graphics.DrawLine(p, 0, 0, bottom.Width, 0); };
            MethodInvoker layoutBottom = delegate
            {
                int w = bottom.Width - D(40);
                if (w <= 0) return;
                int ch = count.HeightFor(w), h = ch + D(18);
                if (bottom.Height != h) bottom.Height = h;
                count.SetBounds(D(20), (h - ch) / 2, w, ch);
            };
            bottom.Resize += delegate { layoutBottom(); };

            MethodInvoker sync = delegate
            {
                loading = true;
                foreach (MethodInvoker r in refresh) r();
                loading = false;
                bool over = cur.Length > SteamAccount.MaxLength;
                count.Text = cur.Length + " / " + SteamAccount.MaxLength + " 文字" + (over ? "　超えた分は Steam に切り捨てられることがあります" : "");
                count.ForeColor = over ? Theme.Red : Theme.Secondary;
                layoutBottom(); count.Invalidate();
            };
            MethodInvoker changed = delegate { sync(); steamField.Box.Text = cur; };

            // ---- 中央: 確かさごとの一覧 ----
            ScrollHost host = new ScrollHost(Theme.Bg); host.Dock = DockStyle.Fill;
            VStack stack = new VStack(Theme.Bg); stack.Dock = DockStyle.Top; stack.Padding = new Padding(D(16), 0, D(16), D(16));
            stack.SuspendLayout();
            Func<string, string, Card> section = delegate(string title, string sub)
            {
                Label h = Theme.MakeLabel(title, Theme.Headline, Theme.LabelColor, Theme.Bg); h.Margin = new Padding(D(2), secs.Count == 0 ? D(4) : D(20), 0, 0);
                WrapLabel n = new WrapLabel(sub, Theme.Subheadline, Theme.Secondary); n.BackColor = Theme.Bg; n.Align = -1; n.Margin = new Padding(D(4), D(2), D(4), D(7));
                Card c = new Card();
                c.SuspendLayout();
                AddToStack(stack, h); AddToStack(stack, n); AddToStack(stack, c);
                SectionRef r = new SectionRef(); r.Header = h; r.Sub = n; r.Card = c; r.Stack = stack; secs.Add(r);
                return c;
            };
            Func<string, ToggleSwitch> makeToggle = delegate(string name)
            {
                ToggleSwitch t = new ToggleSwitch(); t.Margin = new Padding(D(4), D(5), 0, D(5)); t.AccessibleName = name;
                return t;
            };

            List<string[]> unknown = LaunchOption.Unknown(cur);
            if (unknown.Count > 0)
            {
                Card c = section("今入っている、一覧にないもの", "オフにすると外れます。");
                foreach (string[] kv0 in unknown)
                {
                    string[] kv = kv0;
                    string why;
                    if (!LaunchOption.Avoid.TryGetValue(kv[0], out why)) why = "このアプリが知らない起動オプションです";
                    ToggleSwitch t = makeToggle(kv[0]);
                    Label note = MakeNote(); note.Text = why;
                    FormRow row = AddCardRow(c, MakeRowLabel(kv[1].Length > 0 ? kv[0] + " " + kv[1] : kv[0]), t, note);
                    words[row] = kv[0] + " " + why;
                    refresh.Add(delegate { t.Checked = SteamAccount.GetOption(cur, kv[0]) != null; });
                    t.CheckedChanged += delegate { if (loading) return; cur = SteamAccount.SetOption(cur, kv[0], t.Checked ? kv[1] : null); changed(); };
                }
            }

            string[][] heads =
            {
                new[] { "EA が案内しているもの", "EA のヘルプか、過去の更新情報に載っているものです。" },
                new[] { "ゲームの中に名前があるもの", "今のゲーム本体に名前があることを確かめたものです。遊んで効果を試したものではありません。" },
                new[] { "ゲームの設定を起動時に変えるもの", "ゲーム本体で、設定として使える印が付いているものです。設定ファイルの値が優先されることがあります。" },
                new[] { "試合の情報をツールに送るもの（LiveAPI）", "EA の説明書にあるものです。配信、大会、分析のツールを使う人向けです。" },
                new[] { "効かない可能性が高いもの", "名前はありますが、開発者向けの印が付いています。" },
            };
            for (int lv = 0; lv < heads.Length; lv++)
            {
                Card c = section(heads[lv][0], heads[lv][1]);
                foreach (LaunchOption o0 in LaunchOption.All)
                {
                    if ((int)o0.Level != lv) continue;
                    LaunchOption o = o0;
                    string value = o.In(cur) ?? o.Value;     // オフの間も、入力した値を覚えておく
                    ToggleSwitch t = makeToggle(o.Label);
                    HBox right = new HBox(Theme.Card);
                    FieldBox field = null; PopupButton pop = null;
                    if (o.Choices != null)
                    {
                        pop = MakePopup(o.Label);
                        foreach (string ch in o.Choices) pop.Add(ChoiceValue(ch), ChoiceLabel(ch));
                        dlg.Watch(pop); pop.FitWidth(); right.Controls.Add(pop);
                    }
                    else if (o.Editable)
                    {
                        field = MakeValueField(o.Value.Length > 14 ? 190 : o.Value.Length > 6 ? 110 : 76, true); field.Box.AccessibleName = o.Label;
                        right.Controls.Add(field);
                    }
                    right.Controls.Add(t);
                    int rw = 0; foreach (Control k in right.Controls) rw += Lay.W(k) + k.Margin.Horizontal;
                    right.Width = rw; right.Height = right.HeightFor(rw);

                    MixLabel label = (MixLabel)MakeRowLabel(o.Label); label.SetHelp(o.Label, o.Help);
                    Label note = MakeNote();
                    FormRow row = AddCardRow(c, label, right, note);
                    words[row] = o.Label + " " + o.Name + " " + string.Join(" ", o.Alias) + " " + o.Note + " " + o.Help;
                    MethodInvoker setNote = delegate
                    {
                        string n = o.Text(value) + (o.Note.Length > 0 ? "　" + o.Note : "");
                        if (n != note.Text) { note.Text = n; row.PerformLayout(); }
                    };
                    refresh.Add(delegate
                    {
                        string v = o.In(cur);
                        t.Checked = v != null;
                        if (v != null && o.Editable) value = v;
                        if (field != null && !field.Box.Focused) { field.Box.Text = value; field.Invalid = false; }
                        if (pop != null) pop.Value = value;
                        setNote();
                    });
                    Action<string> edit = delegate(string v)
                    {
                        if (loading || v == value) return;
                        double d;
                        bool number = double.TryParse(o.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d);
                        bool bad = v.Length == 0 || (number && !double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d));
                        if (field != null) field.Invalid = bad;
                        if (bad) return;
                        value = v;
                        if (t.Checked) { cur = o.Set(cur, value); changed(); } else setNote();
                    };
                    if (field != null) { FieldBox fb = field; fb.Box.TextChanged += delegate { edit(fb.Box.Text.Trim()); }; fb.Box.Leave += delegate { if (fb.Invalid) { fb.Box.Text = value; fb.Invalid = false; } }; }
                    if (pop != null) { PopupButton pb = pop; pb.ValueChanged += delegate { edit(pb.Value); }; }
                    t.CheckedChanged += delegate { if (loading) return; cur = o.Set(cur, t.Checked ? value : null); changed(); };
                }
            }
            host.Inner.Controls.Add(stack);

            Label none = Theme.MakeLabel("一致する起動オプションはありません", Theme.Body, Theme.Secondary, Theme.Bg); none.Margin = new Padding(D(4), D(4), 0, 0);
            AddToStack(stack, none); stack.SetChildVisible(none, false);
            foreach (SectionRef sr in secs) sr.Card.ResumeLayout(false);
            stack.ResumeLayout(false);
            steamMenuLate = new LateRows(dlg);
            int n0 = 0;
            foreach (SectionRef sr in secs) foreach (Control row in sr.Card.Rows) if (++n0 > 16) steamMenuLate.Add(sr.Card, row);
            searchBox.Box.TextChanged += delegate
            {
                string q = searchBox.Box.Text.Trim();
                int hits = 0;
                Theme.Redraw(host.Inner, false);     // 途中の状態を見せない
                foreach (SectionRef sr in secs)
                {
                    int vis = 0;
                    foreach (Control row in sr.Card.Rows)
                    {
                        bool m = q.Length == 0 || words[row].IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
                        sr.Card.SetRowVisibleQuiet(row, m);
                        if (m) vis++;
                    }
                    sr.Card.PerformLayout(); sr.Card.Invalidate();
                    foreach (Control k in new Control[] { sr.Header, sr.Sub, sr.Card }) stack.SetChildVisible(k, vis > 0);
                    hits += vis;
                }
                stack.SetChildVisible(none, hits == 0);
                stack.PerformLayout();
                host.Inner.AutoScrollPosition = Point.Empty;
                Theme.Redraw(host.Inner, true);
            };

            dlg.KeyDown += delegate(object s, KeyEventArgs e) { if (e.Control && e.KeyCode == Keys.F) { e.SuppressKeyPress = true; searchBox.Box.Focus(); searchBox.Box.SelectAll(); } };
            // 検索欄にカーソルがあるままでも、ホイールで一覧を動かせるように（一覧の上のホイールは一覧が自分で処理する）
            MouseEventHandler wheel = delegate(object s, MouseEventArgs e) { host.Inner.AutoScrollPosition = new Point(0, -host.Inner.AutoScrollPosition.Y - e.Delta); };
            dlg.MouseWheel += wheel;
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) searchBox.Box.MouseWheel += wheel;
            dlg.Controls.Add(host); dlg.Controls.Add(bottom); dlg.Controls.Add(top);
            steamMenuSync = delegate
            {
                dlg.ActiveControl = searchBox.Box;
                if (searchBox.Box.Text.Length > 0) searchBox.Box.Text = "";
                cur = SteamText; sync();
                host.Inner.AutoScrollPosition = Point.Empty;
            };
            return dlg;
        }

        string SteamText { get { return steamField.Box.Text.Trim(); } }
        bool SteamDirty { get { return steam != null && SteamText != steam.Value.Trim(); } }

        void LoadSteam()
        {
            if (keepSteam) return;
            string id = steam != null ? steam.AccountId : null;
            try { steamAccounts = SteamAccount.FindAll(); } catch { steamAccounts = new List<SteamAccount>(); }
            steam = steamAccounts.Find(delegate(SteamAccount a) { return a.AccountId == id; });
            if (steam == null && steamAccounts.Count > 0) steam = steamAccounts[0];
            steamPop.Items.Clear();
            foreach (SteamAccount a in steamAccounts) steamPop.Add(a.AccountId, a.Name);
            bool many = steamAccounts.Count > 1;
            if (many) { steamPop.Value = steam.AccountId; steamPop.FitWidth(); }
            if (many && !steamRow.Controls.Contains(steamPop)) { steamRow.Controls.Add(steamPop); steamRow.Controls.SetChildIndex(steamPop, 1); }
            else if (!many && steamRow.Controls.Contains(steamPop)) steamRow.Controls.Remove(steamPop);
            steamField.Box.Text = steam != null ? steam.Value : "";
            steamField.Box.Enabled = steamAdd.Enabled = steam != null;
            steamField.SetPlaceholder(steam != null ? "なし" : "Steam 版の Apex が見つかりません");
            steamRow.PerformLayout();
        }

        // 起動オプションを保存する。Steam は終了するときに自分の記憶で上書きするため、動いていれば終了 → 書き込み → 起動
        bool SaveSteam()
        {
            bool restart = SteamAccount.Running;
            string value = SteamText, error = null;
            bool closed = false;
            UseWaitCursor = true; Enabled = false;
            try
            {
                if (restart)
                {
                    SetStatus("Steam を終了しています…", false);
                    steam.RequestShutdown();
                    DateTime until = DateTime.Now.AddSeconds(45);
                    while (SteamAccount.Running && DateTime.Now < until) { Application.DoEvents(); System.Threading.Thread.Sleep(100); }
                    if (SteamAccount.Running) throw new IOException("Steam が終了しませんでした。Steam を終了してから、もう一度保存してください。");
                    closed = true;
                    System.Threading.Thread.Sleep(500);
                }
                steam.Save(value, System.IO.Path.Combine(BackupRoot, DateTime.Now.ToString("yyyyMMdd_HHmmss")));
            }
            catch (Exception ex) { error = ex.Message; }
            finally { Enabled = true; UseWaitCursor = false; }
            if (closed) try { steam.Launch(); } catch { }
            if (error != null)
            {
                UpdateChangedMarks();
                SetStatus("起動オプションを保存できませんでした", true);
                AppleAlert.Inform(this, AlertIcon.Caution, "起動オプションを保存できませんでした", error);
                return false;
            }
            steamField.Box.Text = value;
            UpdateChangedMarks();
            SetStatus(closed ? "保存しました。Steam を再起動しています" : "保存しました。保存前のファイルはバックアップにあります", false);
            return true;
        }

        // 保存できたら true（ゲームの 3 ファイル → 起動オプションの順）
        bool SaveAll()
        {
            bool steamToo = SteamDirty, others = unsavedCount > (steamToo ? 1 : 0);
            if (steamToo && SteamText.Length > SteamAccount.MaxLength && AppleAlert.Show(this, AlertIcon.Caution, "起動オプションが長すぎるかもしれません",
                "今は " + SteamText.Length + " 文字です。" + SteamAccount.MaxLength + " 文字を超えた分は、Steam に切り捨てられることがあります。",
                new string[] { "キャンセル", "このまま保存" }, 0, 0, -1) != 1) return false;
            if (steamToo && ApexRunning())
            {
                if (!others) { AppleAlert.Inform(this, AlertIcon.Caution, "Apex を終了してから保存してください", "起動オプションの保存には Steam の再起動が必要です。"); return false; }
                if (AppleAlert.Show(this, AlertIcon.Caution, "起動オプションを除いて保存しますか？", "起動オプションの保存には Steam の再起動が必要なため、Apex の起動中は保存できません。",
                    new string[] { "キャンセル", "ほかの変更を保存" }, 1, 0, -1) != 1) return false;
                steamToo = false;
            }
            else if (steamToo && SteamAccount.Running)
            {
                string msg = "Steam は終了するときに起動オプションを元の内容で上書きします。いったん終了してから書き込み、もう一度起動します。ダウンロード中のものは一時停止します。";
                if (others)
                {
                    int r = AppleAlert.Show(this, AlertIcon.Caution, "Steam を再起動して保存しますか？", msg, new string[] { "再起動して保存", "起動オプション以外を保存", "キャンセル" }, 0, 2, -1);
                    if (r == 2) return false;
                    if (r == 1) steamToo = false;
                }
                else if (AppleAlert.Show(this, AlertIcon.Caution, "Steam を再起動して保存しますか？", msg, new string[] { "キャンセル", "再起動して保存" }, 1, 0, -1) != 1) return false;
            }
            bool left = SteamDirty && !steamToo;
            if (others)
            {
                keepSteam = true;
                try { if (!SaveFiles()) return false; }
                finally { keepSteam = false; }
            }
            if (steamToo) return SaveSteam();
            if (left) { UpdateChangedMarks(); return false; }   // 起動オプションはまだ保存していない
            return true;
        }

        bool HasUnsaved { get { return unsavedCount > 0; } }
        int unsavedCount;

        // 閉じる前に未保存の変更を確認（macOS の「変更を保存しますか？」と同じ）
        void OnClosingAsk(object sender, FormClosingEventArgs e)
        {
            if (!Enabled) { e.Cancel = true; return; }   // Steam の再起動を待っている間
            if (HasUnsaved)
            {
                int r = AppleAlert.Show(this, AlertIcon.Caution, "変更を保存しますか？", "保存しないと、" + unsavedCount + " 件の変更は失われます。",
                    new string[] { "保存", "保存しない", "キャンセル" }, 0, 2, 1);
                if (r == 2) { e.Cancel = true; return; }
                if (r == 0 && !SaveAll()) { e.Cancel = true; return; }
            }
            SaveAppConfig();
        }

        bool ReloadWithConfirm()
        {
            if (HasUnsaved)
            {
                int r = AppleAlert.Show(this, AlertIcon.Caution, "変更を破棄して読み込み直しますか？", "保存していない " + unsavedCount + " 件の変更は失われます。",
                    new string[] { "キャンセル", "読み込み直す" }, 0, 0, 1);
                if (r != 1) return false;
            }
            ReloadAll();
            return true;
        }

        bool loading;

        void ReloadAll()
        {
            loading = true;
            for (int i = 0; i < 3; i++)
            {
                string p = pathBoxes[i].Text.Trim();
                files[i] = new ConfigFile(p, i == 0 ? FileKind.Vdf : FileKind.Cfg);
                try
                {
                    files[i].Load();
                    bool ro = (File.GetAttributes(p) & FileAttributes.ReadOnly) != 0;
                    pathStatus[i].Text = ro ? "✓ 読み込み済み・読み取り専用" : "✓ 読み込み済み";
                    pathStatus[i].ForeColor = Theme.Green;
                }
                catch (Exception ex)
                {
                    pathStatus[i].Text = "× " + (ex is FileNotFoundException || ex is DirectoryNotFoundException ? "ファイルがありません" : ex.Message);
                    pathStatus[i].ForeColor = Theme.Red;
                }
            }
            int okCount = 0;
            for (int i = 0; i < 3; i++) if (files[i].Loaded) okCount++;
            fileSummary.Text = okCount == 3 ? "✓ 3つとも読み込みました" : "× 読み込めないファイルがあります";
            fileSummary.ForeColor = okCount == 3 ? Theme.Secondary : Theme.Red;
            if (okCount < 3) SetPathRowsVisible(true);
            foreach (FieldDef f in fields)
            {
                bool missing;
                string v = ReadField(f, out missing);
                f.Missing = missing;
                SetCtrlValue(f, v);
                f.Ctrl.Enabled = files[f.File].Loaded;
                if (f.Box != null) f.Box.SetPlaceholder(f.Missing ? "未設定" : "");
                f.Original = GetCtrlValue(f);
            }
            aspectPop.Enabled = files[0].Loaded;
            DetectRatio();
            foreach (KeyValuePair<FieldDef, Label> h in hintLabels) h.Value.Text = h.Key.Hint(GetCtrlValue(h.Key));
            customValue.Text = "";
            foreach (Dictionary<string, string> d in pendingKeys) d.Clear();
            pendingBinds.Clear();
            FillKeyLists();
            LoadSteam();
            loading = false;
            UpdateChangedMarks();
            ShowCustomCurrent();
            if (invalidCount == 0) SetStatus(okCount == 3 ? "読み込みました" : "読み込めないファイルがあります。「ファイルの場所」で確認してください", okCount < 3);
        }

        int invalidCount;
        string firstInvalid;

        static bool IsNumber(string v) { return Num(v) != null; }

        void UpdateChangedMarks()
        {
            if (loading) return;
            int n = 0;
            invalidCount = 0; firstInvalid = null;
            foreach (FieldDef f in fields)
            {
                string v = GetCtrlValue(f);
                bool changed = f.Ctrl.Enabled && v != f.Original;
                MixLabel ml = f.LabelCtrl as MixLabel;
                if (ml != null) ml.Dot = changed;
                if (changed) n++;
                // 数値の項目は入力を検証（変更したものだけ）
                bool bad = changed && f.Type == FieldType.Text && f.Numeric && !IsNumber(v);
                if (f.Box != null) f.Box.Invalid = bad;
                if (bad) { invalidCount++; if (firstInvalid == null) firstInvalid = f.Label; }
            }
            int pc = pendingBinds.Count;
            foreach (Dictionary<string, string> d in pendingKeys) pc += d.Count;
            int custom = customKey.Text.Trim().Length > 0 && customValue.Text.Trim().Length > 0 ? 1 : 0;
            steamLabel.Dot = SteamDirty;
            unsavedCount = n + pc + custom + (SteamDirty ? 1 : 0);
            if (invalidCount > 0) SetStatus("「" + firstInvalid + "」には数値を入力してください", true);
            else if (unsavedCount > 0) SetStatus("保存していない変更が " + unsavedCount + " 件あります" + (pc > 0 ? "（すべての項目で " + pc + " 件）" : ""), false);
            else SetStatus("変更はありません", false);
            saveButton.Enabled = unsavedCount > 0 && invalidCount == 0;
        }

        void ShowCustomCurrent()
        {
            string key = customKey.Text.Trim();
            ConfigFile cf = files[CustomFileIndex];
            if (key.Length == 0 || cf == null || !cf.Loaded) { tip.SetToolTip(customValue, ""); UpdateChangedMarks(); return; }
            string v = cf.Get(key);
            string msg = v == null ? "このキーはまだありません。値を入れると追加します" : "今の値: " + v;
            tip.SetToolTip(customValue, msg);
            customValue.Parent.Invalidate();
            ((FieldBox)customValue.Parent).SetPlaceholder(v == null ? "新しく追加" : v);
            UpdateChangedMarks();
            if (invalidCount == 0) SetStatus(key + "：" + msg, false);
        }

        void SetStatus(string msg, bool error)
        {
            statusLabel.Text = error ? "× " + msg : msg;
            statusLabel.ForeColor = error ? Theme.Red : Theme.Secondary;
            tip.SetToolTip(statusLabel, statusLabel.Text);   // 狭くて「…」になっても読めるように
        }

        // 上のグループに出ていないキーと、キー割り当てを一覧に入れる
        void FillKeyLists()
        {
            HashSet<string> synced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (FieldDef f in fields) if (f.SyncKeys != null) foreach (string k in f.SyncKeys) synced.Add(f.File + ":" + k);
            for (int i = 0; i < 3; i++)
            {
                List<KeyItem> items = new List<KeyItem>();
                if (files[i] != null && files[i].Loaded)
                    foreach (string[] kv in files[i].ListKeys())
                    {
                        if (FindField(i, kv[0]) != null || synced.Contains(i + ":" + kv[0])) continue;
                        KeyItem it = new KeyItem(); it.Label = kv[0]; it.Value = it.Original = kv[1]; it.Tag = i;
                        it.Help = KeyHelp.ForKey(kv[0]);
                        items.Add(it);
                    }
                keyLists[i].SetItems(items);
                keyListHeaders[i].Text = "その他の項目（" + items.Count + "）";
            }
            List<KeyItem> binds = new List<KeyItem>();
            if (files[1] != null && files[1].Loaded)
                foreach (string line in files[1].BindLines())
                {
                    Match m = ConfigFile.BindRe.Match(line);
                    KeyItem it = new KeyItem();
                    it.Label = m.Groups[4].Value;
                    it.Sub = m.Groups[2].Value.StartsWith("bind_held") ? "長押し" : null;
                    it.Value = it.Original = m.Groups[3].Value;
                    it.Tag = line;
                    it.Help = KeyHelp.ForBind(m.Groups[4].Value, it.Sub != null);
                    binds.Add(it);
                }
            bindList.SetItems(binds);
            bindHeader.Text = "キー割り当て（" + binds.Count + "）";
            if (searchField != null && searchField.Box.Text.Trim().Length > 0) ApplySearch();
            else foreach (SectionRef sr in sections) if (sr.List != null) { sr.Stack.SetChildVisible(sr.Header, sr.List.VisibleCount > 0); sr.Stack.SetChildVisible(sr.List, sr.List.VisibleCount > 0); sr.Stack.PerformLayout(); }
        }

        // 表で編集した内容を一覧にも反映する
        void SyncKeyListsFromPending()
        {
            for (int i = 0; i < 3; i++)
            {
                foreach (KeyItem it in keyLists[i].Items)
                {
                    string v;
                    it.Value = pendingKeys[i].TryGetValue(it.Label, out v) ? v : it.Original;
                }
                keyLists[i].Invalidate();
            }
            foreach (KeyItem it in bindList.Items)
            {
                string orig = (string)it.Tag, nl;
                it.Value = pendingBinds.TryGetValue(orig, out nl) ? ConfigFile.BindRe.Match(nl).Groups[3].Value : it.Original;
                string cmd = ConfigFile.BindRe.Match(nl ?? orig).Groups[4].Value;
                if (cmd != it.Label) { it.Label = cmd; it.Help = KeyHelp.ForBind(cmd, it.Sub != null); }
            }
            bindList.Invalidate();
        }

        // ---------------- 全項目の編集 ----------------
        FieldDef FindField(int file, string key)
        {
            foreach (FieldDef f in fields)
                if (f.File == file)
                    foreach (string k in f.AllKeys) if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) return f;
            return null;
        }

        string EffectiveValue(int file, string key, string fileValue)
        {
            FieldDef f = FindField(file, key);
            if (f != null && f.Type != FieldType.Bool) return PartFor(f, GetCtrlValue(f), key);
            if (f != null) return GetCtrlValue(f) != f.Original ? GetCtrlValue(f) : fileValue;
            string pv;
            if (pendingKeys[file].TryGetValue(key, out pv)) return pv;
            return fileValue;
        }

        DataGridView MakeGrid()
        {
            DataGridView g = new DataGridView();
            g.Dock = DockStyle.Fill;
            g.AllowUserToAddRows = false; g.AllowUserToDeleteRows = false; g.AllowUserToResizeRows = false;
            g.AllowUserToResizeColumns = true;
            g.RowHeadersVisible = false;
            g.SelectionMode = DataGridViewSelectionMode.CellSelect;
            g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            g.BackgroundColor = Theme.Card;
            g.BorderStyle = BorderStyle.None;
            g.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            g.GridColor = Theme.Separator;
            g.EnableHeadersVisualStyles = false;
            g.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            g.ColumnHeadersDefaultCellStyle.BackColor = Theme.Card;
            g.ColumnHeadersDefaultCellStyle.ForeColor = Theme.Secondary;
            g.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.Card;
            g.ColumnHeadersDefaultCellStyle.SelectionForeColor = Theme.Secondary;
            g.ColumnHeadersDefaultCellStyle.Font = Theme.Subheadline;
            g.ColumnHeadersDefaultCellStyle.Padding = new Padding(D(4), 0, 0, 0);
            g.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            g.ColumnHeadersHeight = D(30);
            g.RowTemplate.Height = D(28);
            g.DefaultCellStyle.Font = Theme.Body;
            g.DefaultCellStyle.ForeColor = Theme.LabelColor;
            g.DefaultCellStyle.BackColor = Theme.Card;
            g.DefaultCellStyle.SelectionBackColor = Theme.Selection;
            g.DefaultCellStyle.SelectionForeColor = Theme.LabelColor;
            g.DefaultCellStyle.Padding = new Padding(D(4), 0, D(4), 0);
            g.AlternatingRowsDefaultCellStyle.BackColor = Theme.Alternate; // 行を追いやすく
            g.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
            g.EditingControlShowing += delegate(object sender, DataGridViewEditingControlShowingEventArgs e)
            {
                e.Control.BackColor = Theme.Card; e.Control.ForeColor = Theme.LabelColor;
            };
            g.CellValueChanged += delegate(object sender, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0) return;
                DataGridViewRow row = g.Rows[e.RowIndex];
                string[] orig = row.Tag as string[];
                if (orig == null) return;
                bool changed = false;
                for (int c = 0; c < g.Columns.Count; c++)
                    if (!g.Columns[c].ReadOnly && Convert.ToString(row.Cells[c].Value) != orig[c]) changed = true;
                MarkRow(row, changed);
            };
            return g;
        }

        static void MarkRow(DataGridViewRow row, bool changed)
        {
            row.DefaultCellStyle.BackColor = changed ? Theme.AccentTint : Color.Empty;
            row.DefaultCellStyle.SelectionBackColor = changed ? Theme.Mix(Theme.AccentTint, Theme.Accent, 0.25) : Color.Empty;
        }

        // 編集できる列（値・キー）を選んでおく。すぐ F2 で編集できるように
        static void SelectValueCell(DataGridView g)
        {
            if (g.CurrentCell != null && g.CurrentCell.ColumnIndex != 0) return;
            foreach (DataGridViewRow r in g.Rows) if (r.Visible) { try { g.CurrentCell = r.Cells[1]; } catch { } return; }
        }

        static void LatinColumn(DataGridViewColumn c)
        {
            c.DefaultCellStyle.Font = Theme.Body;
        }

        void ShowAllSettings()
        {
            Form dlg = new Form();
            dlg.Text = "すべての項目"; dlg.Icon = Icon;
            dlg.AutoScaleMode = AutoScaleMode.None;
            dlg.Font = Theme.Body;
            dlg.BackColor = Theme.Bg;
            dlg.ForeColor = Theme.LabelColor;
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            dlg.Size = new Size(Math.Min(D(1000), wa.Width), Math.Min(D(760), wa.Height));
            dlg.MinimumSize = new Size(Math.Min(D(640), wa.Width), Math.Min(D(420), wa.Height));
            dlg.StartPosition = FormStartPosition.CenterParent;
            dlg.MinimizeBox = false; dlg.ShowInTaskbar = false;
            dlg.KeyPreview = true;
            dlg.HandleCreated += delegate { Theme.ApplyWindowTheme(dlg); };

            // ---- 表 ----
            DataGridView[] grids = new DataGridView[3];
            for (int i = 0; i < 3; i++)
            {
                DataGridView g = MakeGrid();
                g.Columns.Add("key", "キー"); g.Columns.Add("value", "値"); g.Columns.Add("label", "画面の項目名");
                g.Columns[0].ReadOnly = true; g.Columns[2].ReadOnly = true;
                g.Columns[0].FillWeight = 45; g.Columns[1].FillWeight = 25; g.Columns[2].FillWeight = 30;
                LatinColumn(g.Columns[0]); LatinColumn(g.Columns[1]);
                g.Columns[2].DefaultCellStyle.ForeColor = Theme.Secondary;
                if (files[i] != null && files[i].Loaded)
                    foreach (string[] kv in files[i].ListKeys())
                    {
                        FieldDef f = FindField(i, kv[0]);
                        string shown = EffectiveValue(i, kv[0], kv[1]);
                        int r = g.Rows.Add(kv[0], shown, f != null ? f.Label : "");
                        g.Rows[r].Tag = new string[] { kv[0], kv[1], f != null ? f.Label : "" }; // 比較元はファイルの値
                        if (shown != kv[1]) MarkRow(g.Rows[r], true);
                    }
                grids[i] = g;
            }

            DataGridView bg = MakeGrid();
            bg.Columns.Add("type", "操作"); bg.Columns.Add("key", "キー"); bg.Columns.Add("cmd", "コマンド"); bg.Columns.Add("slot", "枠");
            bg.Columns[0].ReadOnly = true; bg.Columns[3].ReadOnly = true;
            bg.Columns[0].FillWeight = 16; bg.Columns[1].FillWeight = 22; bg.Columns[2].FillWeight = 54; bg.Columns[3].FillWeight = 8;
            LatinColumn(bg.Columns[1]); LatinColumn(bg.Columns[2]); LatinColumn(bg.Columns[3]);
            bg.Columns[0].DefaultCellStyle.ForeColor = Theme.Secondary;
            Dictionary<DataGridViewRow, string> bindOriginal = new Dictionary<DataGridViewRow, string>(); // 並べ替えても元の行が分かるように
            if (files[1] != null && files[1].Loaded)
                foreach (string line in files[1].BindLines())
                {
                    string shown = pendingBinds.ContainsKey(line) ? pendingBinds[line] : line;
                    Match m = ConfigFile.BindRe.Match(shown);
                    Match mo = ConfigFile.BindRe.Match(line);
                    string type = mo.Groups[2].Value.StartsWith("bind_held") ? "長押し" : "押す";
                    int i = bg.Rows.Add(type, m.Groups[3].Value, m.Groups[4].Value, m.Groups[5].Value.Trim());
                    bg.Rows[i].Tag = new string[] { type, mo.Groups[3].Value, mo.Groups[4].Value, mo.Groups[5].Value.Trim() };
                    bindOriginal[bg.Rows[i]] = line;
                    if (shown != line) MarkRow(bg.Rows[i], true);
                }
            DataGridView[] allGrids = { grids[0], grids[1], grids[2], bg };

            // ---- 上: タイトルと検索 ----
            TableLayoutPanel top = new TableLayoutPanel(); top.Dock = DockStyle.Top; top.AutoSize = true; top.BackColor = Theme.Bg;
            top.ColumnCount = 2; top.Padding = new Padding(D(22), D(16), D(22), D(6));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, D(260)));
            Label t1 = Theme.MakeLabel("すべての項目", Theme.Title2, Theme.LabelColor, Theme.Bg); t1.Margin = new Padding(0);
            Label t2 = Theme.MakeLabel("値をダブルクリックするか F2 キーで編集します。見出しをクリックすると並べ替えます。", Theme.Subheadline, Theme.Secondary, Theme.Bg);
            t2.Margin = new Padding(D(1), D(3), 0, 0);
            FieldBox searchBox = new FieldBox(HorizontalAlignment.Left); searchBox.Search = true;
            searchBox.Anchor = AnchorStyles.Left | AnchorStyles.Right; searchBox.BackColor = Theme.Bg; searchBox.Margin = new Padding(0);
            TextBox search = searchBox.Box;
            search.AccessibleName = "検索";
            searchBox.SetPlaceholder("検索");
            top.Controls.Add(t1, 0, 0); top.Controls.Add(t2, 0, 1);
            top.Controls.Add(searchBox, 1, 0); top.SetRowSpan(searchBox, 2);

            // ---- 中央: タブビュー（中央寄せのタブ＋角丸の枠） ----
            string[] segNames = { "映像", "入力", "プロフィール", "キー割り当て" };
            for (int i = 0; i < 3; i++) if (!files[i].Loaded) segNames[i] += "（未読込）";
            Segmented seg = new Segmented(segNames);
            seg.AccessibleName = "表示するファイル";
            Panel tabView = new Panel(); tabView.Dock = DockStyle.Fill; tabView.BackColor = Theme.Bg;
            tabView.Padding = new Padding(D(22), D(10), D(22), D(4));
            Panel host = new Panel(); host.BackColor = Theme.Card;
            GridHost[] gridHosts = new GridHost[4];
            for (int i = 0; i < 4; i++)
            {
                gridHosts[i] = new GridHost(allGrids[i]); gridHosts[i].Dock = DockStyle.Fill;
                host.Controls.Add(gridHosts[i]); gridHosts[i].Visible = i == 0;
            }
            tabView.Controls.Add(seg); tabView.Controls.Add(host);
            tabView.Layout += delegate
            {
                Rectangle c = tabView.DisplayRectangle;
                seg.Location = new Point(c.X + (c.Width - seg.Width) / 2, c.Y);
                int top2 = c.Y + seg.Height + D(6);
                host.SetBounds(c.X + D(10), top2, c.Width - D(20), c.Bottom - top2 - D(10));
            };
            tabView.Paint += delegate(object s2, PaintEventArgs e2)
            {
                Rectangle c = tabView.DisplayRectangle;
                RectangleF box = new RectangleF(c.X + 0.5f, c.Y + seg.Height / 2f, c.Width - 1.5f, c.Height - seg.Height / 2f - 1.5f);
                e2.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath p = Theme.Round(box, D(10)))
                {
                    using (SolidBrush b = new SolidBrush(Theme.Card)) e2.Graphics.FillPath(b, p);
                    using (Pen pen = new Pen(Theme.CardBorder)) e2.Graphics.DrawPath(pen, p);
                }
            };
            tabView.Resize += delegate { tabView.Invalidate(); };
            seg.SelectedChanged += delegate { for (int i = 0; i < 4; i++) gridHosts[i].Visible = i == seg.SelectedIndex; };

            // 検索欄の Enter は表へ移り、Esc は検索を消す（画面ごと閉じて、編集が消えないように）
            search.PreviewKeyDown += delegate(object s2, PreviewKeyDownEventArgs e2) { if (e2.KeyCode == Keys.Enter || (e2.KeyCode == Keys.Escape && search.Text.Length > 0)) e2.IsInputKey = true; };
            search.KeyDown += delegate(object s2, KeyEventArgs e2)
            {
                if (e2.KeyCode == Keys.Escape) search.Text = "";
                else if (e2.KeyCode == Keys.Enter) { DataGridView g = allGrids[seg.SelectedIndex]; g.Focus(); SelectValueCell(g); }
            };
            seg.SelectedChanged += delegate { SelectValueCell(allGrids[seg.SelectedIndex]); };
            dlg.Shown += delegate { SelectValueCell(allGrids[0]); allGrids[0].Focus(); };

            search.TextChanged += delegate
            {
                string q = search.Text.Trim();
                foreach (DataGridView g in allGrids)
                {
                    g.EndEdit();
                    g.CurrentCell = null;
                    foreach (DataGridViewRow r in g.Rows)
                    {
                        bool hit = q.Length == 0;
                        foreach (DataGridViewCell c in r.Cells)
                            if (!hit && Convert.ToString(c.Value).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) hit = true;
                        if (r.Visible != hit) r.Visible = hit;
                    }
                }
            };

            // ---- 下: 説明とボタン（キャンセル、反映=既定のボタン） ----
            TableLayoutPanel bottom = new TableLayoutPanel(); bottom.Dock = DockStyle.Bottom; bottom.AutoSize = true; bottom.BackColor = Theme.Bg;
            bottom.ColumnCount = 3; bottom.Padding = new Padding(D(22), D(8), D(18), D(16));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            Label hint = Theme.MakeLabel("反映したあと「保存」を押すとファイルに書き込みます。", Theme.Subheadline, Theme.Secondary, Theme.Bg);
            hint.Anchor = AnchorStyles.Left; hint.Margin = new Padding(0);
            AppleButton cancel = new AppleButton("キャンセル", ButtonKind.Secondary); cancel.DialogResult = DialogResult.Cancel;
            AppleButton ok = new AppleButton("反映", ButtonKind.Primary); ok.DialogResult = DialogResult.OK;
            bottom.Controls.Add(hint, 0, 0); bottom.Controls.Add(cancel, 1, 0); bottom.Controls.Add(ok, 2, 0);
            dlg.CancelButton = cancel;
            dlg.AcceptButton = ok;
            dlg.KeyDown += delegate(object s3, KeyEventArgs e3) { if (e3.Control && e3.KeyCode == Keys.F) { e3.SuppressKeyPress = true; search.Focus(); search.SelectAll(); } };

            dlg.Controls.Add(tabView); dlg.Controls.Add(bottom); dlg.Controls.Add(top);
            using (dlg)
            {
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            foreach (DataGridView g in allGrids) g.EndEdit();
            for (int i = 0; i < 3; i++)
            {
                foreach (DataGridViewRow r in grids[i].Rows)
                {
                    string key = Convert.ToString(r.Cells[0].Value);
                    string val = Convert.ToString(r.Cells[1].Value).Trim();
                    string fileVal = ((string[])r.Tag)[1];
                    FieldDef f = FindField(i, key);
                    if (f != null)
                    {
                        if (val != EffectiveValue(i, key, fileVal)) SetCtrlValue(f, f.Keys != null ? WithPart(f, GetCtrlValue(f), key, val) : val);
                        continue;
                    }
                    if (val == fileVal) pendingKeys[i].Remove(key);
                    else pendingKeys[i][key] = val;
                }
            }
            foreach (DataGridViewRow r in bg.Rows)
            {
                string orig = bindOriginal[r];
                string newLine = ConfigFile.MakeBindLine(orig, Convert.ToString(r.Cells[1].Value).Trim(), Convert.ToString(r.Cells[2].Value).Trim());
                if (newLine == orig) pendingBinds.Remove(orig);
                else pendingBinds[orig] = newLine;
            }
            }
            SyncKeyListsFromPending();
            UpdateChangedMarks();
        }

        // ---------------- 保存 ----------------
        static bool ApexRunning()
        {
            bool on = false;
            foreach (string n in new string[] { "r5apex", "r5apex_dx12" })
                foreach (Process p in Process.GetProcessesByName(n)) { on = true; p.Dispose(); }
            return on;
        }

        // Apex の 3 ファイルを保存する。保存できたら true
        bool SaveFiles()
        {
            if (invalidCount > 0)
            {
                AppleAlert.Inform(this, AlertIcon.Caution, "「" + firstInvalid + "」に数値を入力してください", "数値でない値は保存できません。");
                return false;
            }
            // 変更を集める
            bool[] dirty = new bool[3];
            List<string> summary = new List<string>();
            foreach (FieldDef f in fields)
            {
                if (!f.Ctrl.Enabled) continue;
                string v = GetCtrlValue(f);
                if (v == f.Original) continue;
                if (v.Replace("|", "").Length == 0 && f.Type != FieldType.Bool) { AppleAlert.Inform(this, AlertIcon.Caution, "「" + f.Label + "」が空です", "値を入力してから保存してください。"); return false; }
                dirty[f.File] = true;
            }
            string ck = customKey.Text.Trim(), cvv = customValue.Text.Trim();
            int cfi = CustomFileIndex;
            bool customDirty = ck.Length > 0 && cvv.Length > 0 && files[cfi].Loaded;
            if (customDirty) dirty[cfi] = true;

            for (int i = 0; i < 3; i++) if (pendingKeys[i].Count > 0 && files[i].Loaded) dirty[i] = true;
            if (pendingBinds.Count > 0 && files[1].Loaded) dirty[1] = true;
            if (!dirty[0] && !dirty[1] && !dirty[2]) { SetStatus("変更はありません", false); return true; }

            if (ApexRunning())
            {
                int r = AppleAlert.Show(this, AlertIcon.Caution, "Apex が起動しています。保存しますか？", "ゲームを終了するときに、設定が上書きされることがあります。",
                    new string[] { "キャンセル", "保存" }, 1, 0, -1);
                if (r != 1) return false;
            }

            // 書き込み前に元ファイルの変更を確認（ゲームなどが書き換えていないか）。変更は読み直した方に当て、途中でやめても画面側は変えない
            ConfigFile[] next = (ConfigFile[])files.Clone();
            for (int i = 0; i < 3; i++)
            {
                if (!dirty[i]) continue;
                ConfigFile fresh = new ConfigFile(files[i].Path, files[i].Kind);
                try { fresh.Load(); } catch (Exception ex) { AppleAlert.Inform(this, AlertIcon.Caution, FileNames[i] + " を読めませんでした", ex.Message); return false; }
                if (string.Join("\n", fresh.Lines.ToArray()) != string.Join("\n", files[i].Lines.ToArray()))
                {
                    int r = AppleAlert.Show(this, AlertIcon.Caution, FileNames[i] + " がほかのアプリで変更されています",
                        "このまま保存すると、このアプリで変えた項目だけを書き換え、それ以外の変更はそのまま残します。",
                        new string[] { "キャンセル", "保存" }, 1, 0, -1);
                    if (r != 1) return false;
                }
                next[i] = fresh;
            }

            // 値を反映
            foreach (FieldDef f in fields)
            {
                if (!f.Ctrl.Enabled || !dirty[f.File]) continue;
                string v = GetCtrlValue(f);
                if (v == f.Original) continue;
                if (f.Keys != null)
                {
                    string[] parts = v.Split('|');
                    for (int k = 0; k < f.Keys.Length && k < parts.Length; k++)
                        if (parts[k].Length > 0) next[f.File].Set(f.Keys[k], parts[k]);
                }
                else next[f.File].Set(f.Key, v);
                summary.Add(FileNames[f.File] + ": " + string.Join("/", f.AllKeys) + " = " + v);
                if (f.SyncKeys != null)
                    foreach (string sk in f.SyncKeys) next[f.File].Set(sk, v);
            }
            for (int i = 0; i < 3; i++)
            {
                if (!files[i].Loaded) continue;
                foreach (KeyValuePair<string, string> kv in pendingKeys[i])
                {
                    next[i].Set(kv.Key, kv.Value);
                    summary.Add(FileNames[i] + ": " + kv.Key + " = " + kv.Value);
                }
            }
            List<string> bindMiss = new List<string>();
            foreach (KeyValuePair<string, string> kv in pendingBinds)
            {
                if (next[1].ReplaceLine(kv.Key, kv.Value)) summary.Add("settings.cfg: " + kv.Value.Trim());
                else bindMiss.Add(kv.Key.Trim());
            }
            if (bindMiss.Count > 0)
            {
                AppleAlert.Inform(this, AlertIcon.Caution, "保存できなかったキー割り当てがあります", "ファイルが変更されていて、次の行が見つかりませんでした。\n" + string.Join("\n", bindMiss.GetRange(0, Math.Min(6, bindMiss.Count)).ToArray()) + (bindMiss.Count > 6 ? "\nほか " + (bindMiss.Count - 6) + " 件" : ""));
            }
            if (customDirty)
            {
                next[cfi].Set(ck, cvv);
                summary.Add(FileNames[cfi] + ": " + ck + " = " + cvv);
            }

            // バックアップ（3ファイルとも）
            string bkDir;
            try
            {
                bkDir = System.IO.Path.Combine(BackupRoot, DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                Directory.CreateDirectory(bkDir);
                for (int i = 0; i < 3; i++)
                    if (File.Exists(files[i].Path))
                        File.Copy(files[i].Path, System.IO.Path.Combine(bkDir, FileNames[i]), true);
                // 書き込み時の属性は付けない（復元時に困らないよう）
                foreach (string bf in Directory.GetFiles(bkDir)) File.SetAttributes(bf, FileAttributes.Normal);
            }
            catch (Exception ex)
            {
                AppleAlert.Inform(this, AlertIcon.Caution, "バックアップできなかったため、保存を中止しました", ex.Message);
                return false;
            }

            // 書き込み
            List<string> errors = new List<string>();
            bool[] failed = new bool[3];
            for (int i = 0; i < 3; i++)
            {
                if (!dirty[i]) continue;
                string err = WriteWithAttributes(next[i].Path, next[i].ToBytes());
                if (err != null) { errors.Add(FileNames[i] + ": " + err); failed[i] = true; }
            }

            if (errors.Count > 0) ReloadKeeping(failed); else ReloadAll();
            if (errors.Count > 0)
            {
                SetStatus("保存できなかったファイルがあります", true);
                AppleAlert.Inform(this, AlertIcon.Caution, "保存できなかったファイルがあります", string.Join("\n", errors.ToArray()) + "\n元のファイルはバックアップにあります。");
                return false;
            }
            SetStatus("保存しました（" + summary.Count + " 項目）。保存前のファイルはバックアップにあります", false);
            return true;
        }

        // 保存できなかったファイルの変更を残して、読み込み直す
        void ReloadKeeping(bool[] failed)
        {
            List<KeyValuePair<FieldDef, string>> values = new List<KeyValuePair<FieldDef, string>>();
            foreach (FieldDef f in fields)
                if (failed[f.File] && f.Ctrl.Enabled && GetCtrlValue(f) != f.Original) values.Add(new KeyValuePair<FieldDef, string>(f, GetCtrlValue(f)));
            Dictionary<string, string>[] keys = new Dictionary<string, string>[3];
            for (int i = 0; i < 3; i++) keys[i] = new Dictionary<string, string>(pendingKeys[i]);
            Dictionary<string, string> binds = new Dictionary<string, string>(pendingBinds);
            string custom = failed[CustomFileIndex] ? customValue.Text : "";
            ReloadAll();
            resSyncing = true;   // 幅と高さは、残しておいた値をそのまま入れる
            foreach (KeyValuePair<FieldDef, string> v in values) SetCtrlValue(v.Key, v.Value);
            resSyncing = false; DetectRatio();
            for (int i = 0; i < 3; i++) if (failed[i]) foreach (KeyValuePair<string, string> kv in keys[i]) pendingKeys[i][kv.Key] = kv.Value;
            if (failed[1]) foreach (KeyValuePair<string, string> kv in binds) pendingBinds[kv.Key] = kv.Value;
            customValue.Text = custom;
            SyncKeyListsFromPending();
            UpdateChangedMarks();
        }

        // 読み取り専用を外して書き込み、方針に従って属性を戻す。成功なら null
        string WriteWithAttributes(string path, byte[] data)
        {
            return WriteFile(path, data, RoPolicyIndex);
        }

        // policy: 0=元に戻す, 1=常に読み取り専用, 2=読み取り専用にしない
        public static string WriteFile(string path, byte[] data, int policy)
        {
            FileAttributes orig;
            byte[] old;
            try { orig = File.GetAttributes(path); old = File.ReadAllBytes(path); }
            catch (Exception ex) { return ex.Message; }
            bool wasRo = (orig & FileAttributes.ReadOnly) != 0;
            bool makeRo = policy == 0 ? wasRo : policy == 1;
            string tmp = path + ".asc_tmp";
            bool copying = false;
            try
            {
                if (wasRo) File.SetAttributes(path, orig & ~FileAttributes.ReadOnly);
                File.WriteAllBytes(tmp, data);
                copying = true;
                File.Copy(tmp, path, true);
                return null;
            }
            catch (Exception ex)
            {
                // 途中まで書いたかもしれないので、元の中身に戻す
                if (copying) try { if (!Same(File.ReadAllBytes(path), old)) File.WriteAllBytes(path, old); } catch { }
                return ex.Message;
            }
            finally
            {
                try { File.Delete(tmp); } catch { }
                try
                {
                    FileAttributes now = File.GetAttributes(path);
                    File.SetAttributes(path, makeRo ? (now | FileAttributes.ReadOnly) : (now & ~FileAttributes.ReadOnly));
                }
                catch { }
            }
        }

        public static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        void RestoreBackup()
        {
            if (HasUnsaved && AppleAlert.Show(this, AlertIcon.Caution, "保存していない変更を破棄して復元しますか？", "復元すると、画面で変更した内容は失われます。",
                new string[] { "キャンセル", "続ける" }, 0, 0, 1) != 1) return;
            Directory.CreateDirectory(BackupRoot);
            string from;
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "復元するバックアップのフォルダ（日時の名前のフォルダ）を選んでください";
                dlg.SelectedPath = BackupRoot;
                dlg.ShowNewFolderButton = false;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                from = dlg.SelectedPath;
            }
            List<string> found = new List<string>();
            for (int i = 0; i < 3; i++)
                if (File.Exists(System.IO.Path.Combine(from, FileNames[i]))) found.Add(FileNames[i]);
            string steamBk = System.IO.Path.Combine(from, SteamAccount.BackupName);
            bool hasSteam = steam != null && File.Exists(steamBk);
            if (hasSteam) found.Add("Steam の起動オプション");
            if (found.Count == 0) { AppleAlert.Inform(this, AlertIcon.App, "このフォルダにはバックアップがありません", "日時の名前が付いたフォルダを選んでください。"); return; }
            if (AppleAlert.Show(this, AlertIcon.Caution, string.Join("、", found.ToArray()) + " を復元しますか？", "今のファイルは、念のため別にバックアップします。",
                new string[] { "キャンセル", "復元" }, 1, 0, -1) != 1) return;

            string bkDir = System.IO.Path.Combine(BackupRoot, DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_復元前");
            List<string> errors = new List<string>();
            try
            {
                Directory.CreateDirectory(bkDir);
                for (int i = 0; i < 3; i++)
                    if (File.Exists(files[i].Path))
                        File.Copy(files[i].Path, System.IO.Path.Combine(bkDir, FileNames[i]), true);
                foreach (string bf in Directory.GetFiles(bkDir)) File.SetAttributes(bf, FileAttributes.Normal);
            }
            catch (Exception ex) { AppleAlert.Inform(this, AlertIcon.Caution, "バックアップできなかったため、復元を中止しました", ex.Message); return; }

            for (int i = 0; i < 3; i++)
            {
                string src = System.IO.Path.Combine(from, FileNames[i]);
                if (!File.Exists(src)) continue;
                string dst = files[i].Path, err;
                try
                {
                    // ファイルが消えているときは、作ってから書く
                    if (!File.Exists(dst)) { Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dst)); File.WriteAllBytes(dst, new byte[0]); }
                    err = WriteWithAttributes(dst, File.ReadAllBytes(src));
                }
                catch (Exception ex) { err = ex.Message; }
                if (err != null) errors.Add(FileNames[i] + ": " + err);
            }
            ReloadAll();
            if (errors.Count > 0) AppleAlert.Inform(this, AlertIcon.Caution, "復元できなかったファイルがあります", string.Join("\n", errors.ToArray()));
            else SetStatus("復元しました", false);
            if (hasSteam)
            {
                try { steamField.Box.Text = File.ReadAllText(steamBk, Encoding.UTF8); } catch { }
                if (SteamDirty) SetStatus("起動オプションを前の内容に戻しました。「保存」で書き込みます", false);
            }
        }

        // 場所を変えたので読み込み直す。やめたときは元の場所に戻す
        void PathChanged(int i)
        {
            if (ReloadWithConfirm()) SaveAppConfig();
            else pathBoxes[i].Text = files[i].Path;
        }

        void BrowseFile(int i)
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
            dlg.Title = FileNames[i] + " を選択";
            dlg.Filter = FileNames[i] + "|" + FileNames[i] + "|すべてのファイル|*.*";
            try { dlg.InitialDirectory = System.IO.Path.GetDirectoryName(pathBoxes[i].Text.Trim()); } catch { }
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            pathBoxes[i].Text = dlg.FileName;
            }
            PathChanged(i);
        }

        // ---------------- 更新 ----------------
        static string UpdateDir { get { return System.IO.Path.Combine(AppDataDir, "update"); } }
        UpdateInfo update;
        string stagedExe;       // 展開した新しい版（ダウンロード済みのとき）
        bool applyOnClose, updateShown;

        void OnUi(MethodInvoker f) { try { if (IsHandleCreated && !IsDisposed) BeginInvoke(f); } catch { } }

        // 起動のじゃまをしないように裏で調べる。ネットにつながらないときは何も出さない
        void CheckUpdate()
        {
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                Updater.CleanUp(UpdateDir);
                UpdateInfo u = null;
                try { u = Updater.Check(); } catch { }
                if (u != null) OnUi(delegate { update = u; SetUpdateButton(u.Version + " に更新", true); });
            });
        }

        void SetUpdateButton(string text, bool enabled)
        {
            updateShown = updateButton.Visible = true;
            updateButton.Text = text; updateButton.Enabled = enabled;
            updateButton.Width = Theme.MeasureMixed(text, updateButton.Font).Width + D(32);
            updateButton.Parent.PerformLayout();
            updateButton.Invalidate();
        }

        void UpdateClicked()
        {
            string exe = Application.ExecutablePath;
            if (!Updater.CanWrite(System.IO.Path.GetDirectoryName(exe)))
            {
                UpdateFailed("このアプリのフォルダに書き込めません。フォルダをデスクトップなどに移すと更新できます。");
                return;
            }
            if (AppleAlert.Show(this, AlertIcon.App, "バージョン " + update.Version + " に更新しますか？",
                (update.Notes.Length > 0 ? update.Notes + "\n" : "") + "ダウンロードしたあと、アプリを起動し直します。", new string[] { "あとで", "更新" }, 1, 0, -1) != 1) return;
            if (stagedExe != null && File.Exists(stagedExe)) { CloseToUpdate(); return; }
            SetUpdateButton("ダウンロード中…", false);
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    string staged = Updater.Download(update, UpdateDir, delegate(int pct) { OnUi(delegate { SetUpdateButton("ダウンロード中… " + pct + "%", false); }); });
                    OnUi(delegate { stagedExe = staged; SetUpdateButton(update.Version + " に更新", true); CloseToUpdate(); });
                }
                catch (Exception ex)
                {
                    string msg = ex.Message;
                    OnUi(delegate { SetUpdateButton(update.Version + " に更新", true); UpdateFailed(msg); });
                }
            });
        }

        // 閉じるときの「変更を保存しますか？」でキャンセルされたら、更新もやめる
        void CloseToUpdate()
        {
            applyOnClose = true;
            Close();
            if (!IsDisposed) applyOnClose = false;
        }

        void UpdateFailed(string msg)
        {
            if (AppleAlert.Show(IsDisposed ? null : this, AlertIcon.Caution, "更新できませんでした", msg, new string[] { "閉じる", "ページを開く" }, 0, 0, -1) == 1)
                try { Process.Start(Updater.ReleasesPage); } catch { }
        }

        // ---------------- Windows の警告を止める案内 ----------------
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern uint GetFileAttributes(string path);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ShellExecuteInfo
        {
            public int cbSize; public uint fMask; public IntPtr hwnd;
            public string lpVerb, lpFile, lpParameters, lpDirectory;
            public int nShow; public IntPtr hInstApp, lpIDList;
            public string lpClass; public IntPtr hkeyClass; public uint dwHotKey; public IntPtr hIcon, hProcess;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool ShellExecuteEx(ref ShellExecuteInfo info);

        // Windows が、ダウンロードしたファイルに付ける印（開くときの警告のもと）が付いているか。調べるだけで、外すのは本人がプロパティの画面で行う
        static bool Marked(string file)
        {
            try { return Environment.OSVersion.Platform == PlatformID.Win32NT && GetFileAttributes(file + ":Zone.Identifier") != 0xFFFFFFFF; }
            catch { return false; }
        }

        string guided = "";     // 案内を出した版
        void GuideUnblock(bool force)
        {
            string ver = Updater.Current.ToString();
            if (!force && (guided == ver || !Marked(Application.ExecutablePath))) return;
            guided = ver; SaveAppConfig();
            if (AppleAlert.Show(this, AlertIcon.App, "Windows の警告を止める方法",
                "1. 下の「プロパティを開く」を押す\n2. 「全般」の下の方にある「許可する」にチェックを入れる\n3. 「OK」を押す\n\nWindows は、ダウンロードしたアプリを開くときに警告を出すことがあります。このアプリに一度だけ設定すれば済みます。",
                new string[] { "閉じる", "プロパティを開く" }, 1, 0, -1) != 1) return;
            ShellExecuteInfo i = new ShellExecuteInfo();
            i.cbSize = Marshal.SizeOf(typeof(ShellExecuteInfo)); i.fMask = 0xC;   // SEE_MASK_INVOKEIDLIST
            i.hwnd = Handle; i.lpVerb = "properties"; i.lpFile = Application.ExecutablePath; i.nShow = 5;
            try { ShellExecuteEx(ref i); } catch { }
        }

        // ---------------- アプリ設定 ----------------
        void LoadAppConfig()
        {
            for (int i = 0; i < 3; i++) pathBoxes[i].Text = DefaultPath(i);
            try
            {
                if (!File.Exists(ConfigPath)) return;
                foreach (string line in File.ReadAllLines(ConfigPath, Encoding.UTF8))
                {
                    int p = line.IndexOf('=');
                    if (p < 0) continue;
                    string k = line.Substring(0, p), v = line.Substring(p + 1);
                    for (int i = 0; i < 3; i++) if (k == "path" + i && v.Length > 0) pathBoxes[i].Text = v;
                    int n;
                    if (k == "ropolicy" && int.TryParse(v, out n) && n >= 0 && n < 3) roPolicy.Value = n.ToString();
                    if (k == "guided") guided = v;
                    if (k == "window") RestoreWindow(v);
                }
            }
            catch { }
        }

        // 前回のウインドウの位置と大きさに戻す（画面外になる場合は戻さない）
        void RestoreWindow(string v)
        {
            string[] p = v.Split(',');
            int x, y, w, h, m;
            if (p.Length < 5 || !int.TryParse(p[0], out x) || !int.TryParse(p[1], out y) || !int.TryParse(p[2], out w) || !int.TryParse(p[3], out h) || !int.TryParse(p[4], out m)) return;
            Rectangle r = new Rectangle(x, y, Math.Max(w, MinimumSize.Width), Math.Max(h, MinimumSize.Height));
            bool visible = false;
            foreach (Screen sc in Screen.AllScreens) if (sc.WorkingArea.IntersectsWith(new Rectangle(r.X + 40, r.Y, Math.Max(1, r.Width - 80), D(40)))) visible = true;
            if (!visible) return;
            StartPosition = FormStartPosition.Manual;
            Bounds = r;
            if (m == 1) WindowState = FormWindowState.Maximized;
        }

        void SaveAppConfig()
        {
            try
            {
                Directory.CreateDirectory(AppDataDir);
                List<string> lines = new List<string>();
                for (int i = 0; i < 3; i++) lines.Add("path" + i + "=" + pathBoxes[i].Text.Trim());
                lines.Add("ropolicy=" + RoPolicyIndex);
                if (guided.Length > 0) lines.Add("guided=" + guided);
                Rectangle b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                lines.Add("window=" + b.X + "," + b.Y + "," + b.Width + "," + b.Height + "," + (WindowState == FormWindowState.Maximized ? 1 : 0));
                File.WriteAllLines(ConfigPath, lines.ToArray(), Encoding.UTF8);
            }
            catch { }
        }
    }

    // 起動時間の計測（環境変数 ASC_TRACE=1 のときだけ出力）
    public static class Perf
    {
        static readonly Stopwatch sw = Stopwatch.StartNew();
        static readonly bool on = Environment.GetEnvironmentVariable("ASC_TRACE") == "1";
        static long last;
        public static void Mark(string what)
        {
            long now = sw.ElapsedMilliseconds;
            if (!on) return;
            Console.Error.WriteLine("[perf] " + now.ToString().PadLeft(6) + " ms (+" + (now - last) + ") " + what);
            last = now;
        }
    }

    static class Program
    {
        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--selftest") { Environment.Exit(SelfTest.Run(args)); return; }
            if (args.Length > 2 && args[0] == "--apply-update")
            {
                Prepare();
                int pid; int.TryParse(args[2], out pid);
                Environment.Exit(Updater.Apply(args[1], pid, !(args.Length > 3 && args[3] == "--no-launch")));
                return;
            }
            if (args.Length > 1 && args[0] == "--make-icon")
            {
                // 開発用: アイコンの画像を書き出す
                foreach (int sz in new int[] { 16, 20, 24, 32, 40, 48, 64, 256 })
                    using (Bitmap bmp = new Bitmap(sz, sz))
                    {
                        using (Graphics g = Graphics.FromImage(bmp)) { g.Clear(Color.Transparent); Theme.DrawAppIcon(g, new Rectangle(0, 0, sz, sz)); }
                        bmp.Save(Path.Combine(args[1], "icon" + sz + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                    }
                return;
            }
            // 前回の起動で使った処理を覚えておき、次から別のコアで先に準備する（.NET の機能）
            try { Directory.CreateDirectory(MainForm.AppDataDir); System.Runtime.ProfileOptimization.SetProfileRoot(MainForm.AppDataDir); System.Runtime.ProfileOptimization.StartProfile("startup.profile"); } catch { }
            Prepare();
            Perf.Mark("main");
            Theme.Init();
            Perf.Mark("theme+fonts");
            Application.Run(new MainForm());
        }

        static void Prepare()
        {
            try { if (Environment.OSVersion.Platform == PlatformID.Win32NT) SetProcessDPIAware(); } catch { }
            try { using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) { Theme.Scale = g.DpiX / 96f; Theme.DpiY = g.DpiY; } } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
        }
    }

    // ファイルの読み書きの確認（--selftest <dir>）
    static class SelfTest
    {
        public static int Run(string[] args)
        {
            string dir = args.Length > 1 ? args[1] : ".";
            int fails = 0;
            ConfigFile v = new ConfigFile(Path.Combine(dir, "videoconfig.txt"), FileKind.Vdf); v.Load();
            ConfigFile s = new ConfigFile(Path.Combine(dir, "settings.cfg"), FileKind.Cfg); s.Load();
            byte[] vb = File.ReadAllBytes(v.Path), sb = File.ReadAllBytes(s.Path);
            if (!Same(v.ToBytes(), vb)) { Console.WriteLine("FAIL roundtrip video"); fails++; }
            if (!Same(s.ToBytes(), sb)) { Console.WriteLine("FAIL roundtrip settings"); fails++; }
            Console.WriteLine("stream_memory=" + v.Get("stream_memory") + " mouse_sensitivity=" + s.Get("mouse_sensitivity"));
            v.Set("stream_memory", "1000000"); v.Set("brand_new", "5");
            s.Set("mouse_sensitivity", "1.7"); s.Set("brand_new_cfg", "9");
            if (v.Get("stream_memory") != "1000000" || v.Get("brand_new") != "5") { Console.WriteLine("FAIL set video"); fails++; }
            if (s.Get("mouse_sensitivity") != "1.7" || s.Get("brand_new_cfg") != "9") { Console.WriteLine("FAIL set settings"); fails++; }
            string err = MainForm.WriteFile(v.Path, v.ToBytes(), 0);
            bool ro = (File.GetAttributes(v.Path) & FileAttributes.ReadOnly) != 0;
            Console.WriteLine("write err=" + (err ?? "none") + " readonly-after=" + ro);
            if (err != null || !ro) fails++;
            File.WriteAllBytes(Path.Combine(dir, "out_video.txt"), v.ToBytes());
            File.WriteAllBytes(Path.Combine(dir, "out_settings.cfg"), s.ToBytes());
            Console.WriteLine("keys video=" + v.ListKeys().Count + " settings=" + s.ListKeys().Count + " binds=" + s.BindLines().Count);
            string bl = s.BindLines()[0];
            string nl = ConfigFile.MakeBindLine(bl, "F3", "+jump");
            Console.WriteLine(bl + "  =>  " + nl);
            if (!s.ReplaceLine(bl, nl) || s.BindLines()[0] != "bind_US_standard \"F3\" \"+jump\" 0") { Console.WriteLine("FAIL bind"); fails++; }
            // 複数キーの選択肢の照合と、比率からの解像度計算
            if (!PopupButton.Match("1|*", "1|0") || !PopupButton.Match("0|1.75", "0|1.750000") || PopupButton.Match("0|1", "3|2")) { Console.WriteLine("FAIL match"); fails++; }
            if (!KeepsBytes()) { Console.WriteLine("FAIL bytes"); fails++; }
            if (!SteamAccount.SelfTest()) { Console.WriteLine("FAIL steam"); fails++; }
            if (MainForm.FovToScale(110) != 1.55 || MainForm.FovToScale(90) != 1.275 || MainForm.FovToScale(104) != 1.4675 || MainForm.ScaleToFov(1.55) != 110 || MainForm.ScaleToFov(1.0) != 70) { Console.WriteLine("FAIL fov"); fails++; }
            if (!LaunchOption.SelfTest()) { Console.WriteLine("FAIL launch options"); fails++; }
            if (!Updater.SelfTest()) { Console.WriteLine("FAIL update"); fails++; }
            if ((int)Math.Round(2160 * 5.0 / 4) != 2700 || (int)Math.Round(1920 * 9.0 / 16) != 1080) { Console.WriteLine("FAIL ratio"); fails++; }
            Console.WriteLine(fails == 0 ? "OK" : "FAILED " + fails);
            return fails;
        }
        // UTF-8 でない文字や混ざった改行があっても、変えた値のほかは 1 バイトも変わらない
        static bool KeepsBytes()
        {
            string f = Path.GetTempFileName();
            try
            {
                Encoding raw = Encoding.GetEncoding(28591);
                foreach (string t in new[] { "a \"1\"\r\nname \"\u0082\u00a0\"\r\nb \"2\"\r\n", "a \"1\"\r\nx \"3\"\nb \"2\"", "\u00ef\u00bb\u00bfa \"1\"\nb \"2\"\n", "" })
                {
                    File.WriteAllBytes(f, raw.GetBytes(t));
                    ConfigFile c = new ConfigFile(f, FileKind.Cfg); c.Load();
                    if (!Same(c.ToBytes(), raw.GetBytes(t))) return false;
                    if (t.Length == 0) continue;
                    if (c.Get("B") != "2" || c.Get("zz") != null) return false;
                    c.Set("b", "55");
                    if (c.Get("b") != "55" || raw.GetString(c.ToBytes()) != t.Replace("b \"2\"", "b \"55\"")) return false;
                    if (MainForm.WriteFile(f, c.ToBytes(), 1) != null || !Same(File.ReadAllBytes(f), c.ToBytes()) || File.Exists(f + ".asc_tmp")) return false;
                    if ((File.GetAttributes(f) & FileAttributes.ReadOnly) == 0) return false;
                    File.SetAttributes(f, FileAttributes.Normal);
                }
                return true;
            }
            finally { try { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); } catch { } }
        }
        static bool Same(byte[] a, byte[] b) { return MainForm.Same(a, b); }
    }
}
