using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace RadioStudio
{
    /// <summary>לוח "מתנגן עכשיו": שם, אמן, זמן, פס התקדמות ומדי עוצמה — ציור ישיר, בלי רכיבים כבדים.</summary>
    class NowPanel : Control
    {
        public string Station = "", Title = "", Artist = "", NextUp = "";
        public double Pos, Dur; public float L, R; public bool OnAir, Paused;
        float holdL, holdR;
        public Image Cover;                       // כריכת השיר או לוגו התחנה
        public event Action<double> SeekRequested;
        readonly Font fBig, fMid, fSmall, fClock;
        Rectangle bar;

        public NowPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            fBig = new Font("Segoe UI", 20f, FontStyle.Bold); fMid = new Font("Segoe UI", 12f);
            fSmall = new Font("Segoe UI", 9.5f); fClock = new Font("Segoe UI", 26f, FontStyle.Bold);
            Height = 150; BackColor = Color.FromArgb(16, 26, 48);
        }

        public void Meter(float l, float r)
        {
            holdL = Math.Max(l, holdL * 0.82f); holdR = Math.Max(r, holdR * 0.82f);
            L = holdL; R = holdR;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (Dur > 0 && bar.Width > 0 && e.Y >= bar.Top - 8 && e.Y <= bar.Bottom + 8 && e.X >= bar.Left && e.X <= bar.Right)
            {
                double f = 1.0 - (e.X - bar.Left) / (double)bar.Width;      // RTL: מתקדם מימין לשמאל
                var h = SeekRequested; if (h != null) h(f * Dur);
            }
        }

        static float Db(float v) { if (v <= 0.00001f) return 0; double db = 20 * Math.Log10(v); return (float)Math.Max(0, Math.Min(1, (db + 48) / 48)); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(BackColor);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            int w = Width, h = Height, pad = 18;
            var rtl = new StringFormat(StringFormatFlags.DirectionRightToLeft | StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter, Alignment = StringAlignment.Near };
            var ltr = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Near };
            int clockW = 210;
            // צד שמאל: שעון "נותר"
            string rem = Dur > 0 ? "-" + Store.Fmt(Math.Max(0, Dur - Pos)) : "--:--";
            using (var b = new SolidBrush(Dur > 0 && Dur - Pos < 10 ? Color.FromArgb(255, 120, 110) : Color.White))
                g.DrawString(rem, fClock, b, new RectangleF(pad, 14, clockW, 50), ltr);
            using (var b = new SolidBrush(Color.FromArgb(150, 175, 215)))
                g.DrawString(Dur > 0 ? Store.Fmt(Pos) + " / " + Store.Fmt(Dur) : "", fSmall, b, new RectangleF(pad + 4, 62, clockW, 20), ltr);
            // מדי עוצמה
            int mx = pad + 4, my = 88, mw = clockW - 30, mh = 7;
            DrawMeter(g, mx, my, mw, mh, Db(L)); DrawMeter(g, mx, my + 11, mw, mh, Db(R));
            // צד ימין: טקסטים
            int cw = 0;
            if (Cover != null)
            {
                cw = 108; var cr = new Rectangle(w - pad - cw, 12, cw, cw);
                try
                {
                    double sc = Math.Min(cw / (double)Cover.Width, cw / (double)Cover.Height); int iw = (int)(Cover.Width * sc), ih = (int)(Cover.Height * sc);
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(Cover, cr.X + (cw - iw) / 2, cr.Y + (cw - ih) / 2, iw, ih);
                    using (var p = new Pen(Color.FromArgb(60, 84, 130))) g.DrawRectangle(p, cr);
                }
                catch { }
                cw += 14;
            }
            var tr = new RectangleF(pad + clockW + 10, 0, w - clockW - pad * 2 - 10 - cw, h);
            using (var b = new SolidBrush(OnAir ? Color.FromArgb(255, 95, 95) : Color.FromArgb(130, 150, 185)))
                g.DrawString((OnAir ? (Paused ? "⏸ מושהה" : "● באוויר") : "○ לא משדר") + "   ·   " + Station, fSmall, b, new RectangleF(tr.X, 12, tr.Width, 20), rtl);
            using (var b = new SolidBrush(Color.White))
                g.DrawString(string.IsNullOrEmpty(Title) ? "אין שידור פעיל" : Title, fBig, b, new RectangleF(tr.X, 32, tr.Width, 40), rtl);
            using (var b = new SolidBrush(Color.FromArgb(175, 195, 230)))
                g.DrawString(Artist ?? "", fMid, b, new RectangleF(tr.X, 72, tr.Width, 24), rtl);
            using (var b = new SolidBrush(Color.FromArgb(130, 155, 200)))
                g.DrawString(string.IsNullOrEmpty(NextUp) ? "" : "הבא: " + NextUp, fSmall, b, new RectangleF(tr.X, 98, tr.Width, 20), rtl);
            // פס התקדמות
            bar = new Rectangle(pad, h - 22, w - pad * 2, 8);
            using (var b = new SolidBrush(Color.FromArgb(40, 58, 96))) g.FillRectangle(b, bar);
            if (Dur > 0)
            {
                int fw = (int)(bar.Width * Math.Max(0, Math.Min(1, Pos / Dur)));
                using (var b = new SolidBrush(Color.FromArgb(70, 140, 255))) g.FillRectangle(b, bar.Right - fw, bar.Top, fw, bar.Height);
            }
        }

        static void DrawMeter(Graphics g, int x, int y, int w, int h, float v)
        {
            using (var b = new SolidBrush(Color.FromArgb(40, 58, 96))) g.FillRectangle(b, x, y, w, h);
            int fw = (int)(w * v); if (fw <= 0) return;
            int green = (int)(w * 0.72f), yellow = (int)(w * 0.90f);
            using (var b = new SolidBrush(Color.FromArgb(45, 200, 120))) g.FillRectangle(b, x, y, Math.Min(fw, green), h);
            if (fw > green) using (var b = new SolidBrush(Color.FromArgb(235, 185, 40))) g.FillRectangle(b, x + green, y, Math.Min(fw, yellow) - green, h);
            if (fw > yellow) using (var b = new SolidBrush(Color.FromArgb(235, 80, 70))) g.FillRectangle(b, x + yellow, y, fw - yellow, h);
        }
    }
}
