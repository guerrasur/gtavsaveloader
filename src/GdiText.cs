using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Saveloader
{
    // Font spec in logical pixels.
    class TF
    {
        public readonly float Px; public readonly bool Bold;
        public TF(float px, bool bold) { Px = px; Bold = bold; }
    }

    // GDI text: renders CFF-flavoured OpenType (Chalet.otf), which GDI+ cannot.
    // The font is embedded in the exe (resource Chalet.otf) and loaded privately; a Chalet.otf next to the exe takes precedence.
    static class GdiText
    {
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern int AddFontResourceEx(string file, uint fl, IntPtr res);
        [DllImport("gdi32.dll")] static extern IntPtr AddFontMemResourceEx(IntPtr font, uint size, IntPtr pdv, ref uint count);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr CreateFont(int h, int w, int esc, int orient, int weight, uint italic, uint underline, uint strike,
            uint charset, uint outPrec, uint clipPrec, uint quality, uint pitch, string face);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern int SetBkMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] static extern int SetTextColor(IntPtr dc, int color);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern int GetTextFace(IntPtr dc, int n, StringBuilder face);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int DrawText(IntPtr dc, string s, int n, ref RECT r, uint fmt);
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }

        const uint DT_CENTER = 0x1, DT_RIGHT = 0x2, DT_VCENTER = 0x4, DT_WORDBREAK = 0x10, DT_SINGLELINE = 0x20,
                   DT_CALCRECT = 0x400, DT_NOPREFIX = 0x800, DT_END_ELLIPSIS = 0x8000;

        static string face = "Segoe UI";
        static bool chalet;
        static readonly Dictionary<string, IntPtr> cache = new Dictionary<string, IntPtr>();

        public static void Init(string fontPath)
        {
            if ((File.Exists(fontPath) && AddFontResourceEx(fontPath, 0x10 /* FR_PRIVATE */, IntPtr.Zero) > 0) || LoadEmbedded())
            {
                face = "Chalet LondonNineteenSixty";
                chalet = true;
            }
        }

        static bool LoadEmbedded()
        {
            try
            {
                using (var s = typeof(GdiText).Assembly.GetManifestResourceStream("Chalet.otf"))
                {
                    if (s == null) return false;
                    var data = new byte[s.Length];
                    int read = 0;
                    while (read < data.Length) { int n = s.Read(data, read, data.Length - read); if (n <= 0) break; read += n; }
                    // GDI copies the font; the buffer stays allocated for the life of the process anyway.
                    IntPtr mem = Marshal.AllocCoTaskMem(read);
                    Marshal.Copy(data, 0, mem, read);
                    uint count = 0;
                    return AddFontMemResourceEx(mem, (uint)read, IntPtr.Zero, ref count) != IntPtr.Zero && count > 0;
                }
            }
            catch { return false; }
        }

        // Verify on first use that GDI really resolved the face; otherwise fall back.
        static bool verified;
        static void Verify(IntPtr dc)
        {
            if (verified) return;
            verified = true;
            if (!chalet) return;
            IntPtr f = CreateFont(-16, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, face);
            IntPtr old = SelectObject(dc, f);
            var sb = new StringBuilder(64);
            GetTextFace(dc, 64, sb);
            SelectObject(dc, old);
            if (!sb.ToString().StartsWith("Chalet", StringComparison.OrdinalIgnoreCase)) { face = "Segoe UI"; chalet = false; }
        }

        static IntPtr Get(TF f, float scale)
        {
            // Chalet has a single weight (as in the game), so "bold" only applies to the fallback.
            int h = (int)Math.Round(f.Px * scale * (chalet ? 1.08f : 1f));
            int weight = f.Bold && !chalet ? 600 : 400;
            string key = face + "|" + h + "|" + weight;
            IntPtr hf;
            if (!cache.TryGetValue(key, out hf))
            {
                hf = CreateFont(-h, 0, 0, 0, weight, 0, 0, 0, 1 /* DEFAULT_CHARSET */, 0, 0, 5 /* CLEARTYPE */, 0, face);
                cache[key] = hf;
            }
            return hf;
        }

        // Device offset of the logical origin (the centred panel), in physical pixels.
        public static PointF Origin;

        static RECT Phys(RectangleF r, float s)
        {
            return new RECT { L = (int)Math.Round(r.Left * s + Origin.X), T = (int)Math.Round(r.Top * s + Origin.Y),
                              R = (int)Math.Round(r.Right * s + Origin.X), B = (int)Math.Round(r.Bottom * s + Origin.Y) };
        }

        public static void Draw(Graphics g, float scale, string text, TF f, Color c, RectangleF r, StringAlignment align, bool wrap)
        {
            IntPtr dc = g.GetHdc();
            try
            {
                Verify(dc);
                IntPtr old = SelectObject(dc, Get(f, scale));
                SetBkMode(dc, 1 /* TRANSPARENT */);
                SetTextColor(dc, c.R | (c.G << 8) | (c.B << 16));
                RECT rc = Phys(r, scale);
                uint fmt = DT_NOPREFIX | (align == StringAlignment.Center ? DT_CENTER : align == StringAlignment.Far ? DT_RIGHT : 0);
                fmt |= wrap ? DT_WORDBREAK : DT_SINGLELINE | DT_VCENTER | DT_END_ELLIPSIS;
                DrawText(dc, text, -1, ref rc, fmt);
                SelectObject(dc, old);
            }
            finally { g.ReleaseHdc(dc); }
        }

        // Width in logical pixels of single-line text.
        public static float Width(Graphics g, float scale, string text, TF f)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            IntPtr dc = g.GetHdc();
            try
            {
                Verify(dc);
                IntPtr old = SelectObject(dc, Get(f, scale));
                RECT rc = new RECT();
                DrawText(dc, text, -1, ref rc, DT_CALCRECT | DT_SINGLELINE | DT_NOPREFIX);
                SelectObject(dc, old);
                return rc.R / scale;
            }
            finally { g.ReleaseHdc(dc); }
        }

        // Height in logical pixels of wrapped, centered text.
        public static float Measure(Graphics g, float scale, string text, TF f, float width)
        {
            IntPtr dc = g.GetHdc();
            try
            {
                Verify(dc);
                IntPtr old = SelectObject(dc, Get(f, scale));
                RECT rc = new RECT { L = 0, T = 0, R = (int)(width * scale), B = 0 };
                DrawText(dc, text, -1, ref rc, DT_CALCRECT | DT_WORDBREAK | DT_CENTER | DT_NOPREFIX);
                SelectObject(dc, old);
                return rc.B / scale;
            }
            finally { g.ReleaseHdc(dc); }
        }
    }
}
