using System.Drawing;
using System.Drawing.Drawing2D;

namespace Termite.Util
{
    /// <summary>Icons drawn in code, so the plugin needs no image files.</summary>
    public static class Icons
    {
        private static readonly Color Shell = Color.FromArgb(58, 40, 28);       // termite brown
        private static readonly Color Rim = Color.FromArgb(30, 20, 14);

        /// <summary>The Termite logo, size x size: a termite seen from above, its body banded by the heatmap.</summary>
        public static Bitmap Logo(int size)
        {
            Bitmap bmp = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                DrawTermite(g, 0, 0, size, size >= 48);
            }
            return bmp;
        }

        /// <summary>
        /// Draws the termite in the box (x, y, s, s), head up. Coordinates below are in a 100 x 100 space.
        /// With detail off (small icons) the thin parts are drawn thicker and the beads are left out.
        /// </summary>
        public static void DrawTermite(Graphics g, float x, float y, float s, bool detail)
        {
            GraphicsState saved = g.Save();
            g.TranslateTransform(x, y);
            g.ScaleTransform(s / 100f, s / 100f);
            float thin = detail ? 3.2f : 6f;

            using (Pen leg = new Pen(Shell, thin))
            {
                leg.StartCap = LineCap.Round;
                leg.EndCap = LineCap.Round;
                leg.LineJoin = LineJoin.Round;
                foreach (int side in new[] { -1, 1 })
                {
                    // legs: from the thorax, bent at the knee
                    g.DrawLines(leg, Mirror(side, new[] { new PointF(44, 34), new PointF(30, 28), new PointF(23, 17) }));
                    g.DrawLines(leg, Mirror(side, new[] { new PointF(43, 40), new PointF(27, 42), new PointF(17, 50) }));
                    g.DrawLines(leg, Mirror(side, new[] { new PointF(44, 46), new PointF(31, 56), new PointF(25, 70) }));
                    // antennae
                    g.DrawLines(leg, Mirror(side, new[] { new PointF(44, 16), new PointF(36, 9), new PointF(26, 6) }));
                }
            }
            if (detail)
                using (SolidBrush bead = new SolidBrush(Shell))
                    foreach (int side in new[] { -1, 1 })
                        foreach (PointF p in Mirror(side, new[] { new PointF(40, 12), new PointF(34, 8.5f), new PointF(29, 7) }))
                            g.FillEllipse(bead, p.X - 2.4f, p.Y - 2.4f, 4.8f, 4.8f);

            // mandibles: two curved blades crossing at the front
            using (Pen jaw = new Pen(Rim, detail ? 4f : 6f))
            {
                jaw.StartCap = LineCap.Round;
                jaw.EndCap = LineCap.Round;
                g.DrawBezier(jaw, 44, 13, 38, 6, 41, 0, 47.5f, 1.5f);
                g.DrawBezier(jaw, 56, 13, 62, 6, 59, 0, 52.5f, 1.5f);
            }

            // abdomen: segments coloured cool (tail) to hot (waist), like the heatmap
            RectangleF belly = new RectangleF(32, 44, 36, 52);
            using (GraphicsPath shape = new GraphicsPath())
            {
                shape.AddEllipse(belly);
                GraphicsState inner = g.Save();
                g.SetClip(shape);
                int bands = detail ? 6 : 4;
                float h = belly.Height / bands;
                for (int i = 0; i < bands; i++)
                {
                    double heat = 1.2 - 1.0 * i / (bands - 1);       // top band hottest
                    using (SolidBrush b = new SolidBrush(Heatmap.Of(heat)))
                        g.FillRectangle(b, belly.X, belly.Y + i * h - 0.5f, belly.Width, h + 1f);
                    if (detail && i > 0)
                        using (Pen seam = new Pen(Color.FromArgb(90, Rim), 1.6f))
                            g.DrawLine(seam, belly.X, belly.Y + i * h, belly.Right, belly.Y + i * h);
                }
                g.Restore(inner);
                using (Pen rim = new Pen(Rim, detail ? 2.5f : 4f))
                    g.DrawPath(rim, shape);
            }

            // thorax and head
            using (SolidBrush body = new SolidBrush(Shell))
            using (Pen rim = new Pen(Rim, detail ? 2.5f : 4f))
            {
                g.FillEllipse(body, 40, 31, 20, 16);
                g.DrawEllipse(rim, 40, 31, 20, 16);
                g.FillEllipse(body, 37, 10, 26, 24);
                g.DrawEllipse(rim, 37, 10, 26, 24);
            }
            if (detail)
                using (SolidBrush shine = new SolidBrush(Color.FromArgb(70, 255, 255, 255)))
                    g.FillEllipse(shine, 43, 14, 8, 6);
            g.Restore(saved);
        }

        private static PointF[] Mirror(int side, PointF[] points)
        {
            PointF[] result = new PointF[points.Length];
            for (int i = 0; i < points.Length; i++)
                result[i] = side < 0 ? points[i] : new PointF(100 - points[i].X, points[i].Y);
            return result;
        }

        /// <summary>24x24: a slab on two columns, coloured blue to red, with a crack.</summary>
        public static Bitmap Component()
        {
            Bitmap bmp = new Bitmap(24, 24);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (LinearGradientBrush slab = new LinearGradientBrush(
                    new Rectangle(1, 5, 22, 5), Heatmap.Of(0.2), Heatmap.Of(1.2), LinearGradientMode.Horizontal))
                    g.FillRectangle(slab, 1, 5, 22, 5);
                using (SolidBrush cool = new SolidBrush(Heatmap.Of(0.3)))
                using (SolidBrush hot = new SolidBrush(Heatmap.Of(1.1)))
                {
                    g.FillRectangle(cool, 3, 10, 4, 12);
                    g.FillPolygon(hot, new[] { new Point(17, 10), new Point(21, 10), new Point(22, 15),
                                               new Point(20, 22), new Point(16, 22), new Point(18, 15) });
                }
                using (Pen crack = new Pen(Color.White, 1.2f))
                    g.DrawLines(crack, new[] { new Point(15, 5), new Point(13, 7), new Point(15, 8), new Point(14, 10) });
                using (Pen ground = new Pen(Color.FromArgb(60, 60, 60), 1.5f))
                    g.DrawLine(ground, 0, 23, 24, 23);
            }
            return bmp;
        }

        /// <summary>24x24: a three-storey frame, cool at the top, hot at the bottom, one column gone.</summary>
        public static Bitmap Building()
        {
            Bitmap bmp = new Bitmap(24, 24);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                double[] heat = { 1.2, 0.85, 0.4 };       // floors from the bottom up
                for (int f = 0; f < 3; f++)
                {
                    int y = 16 - f * 7;
                    using (SolidBrush b = new SolidBrush(Heatmap.Of(heat[f])))
                    {
                        g.FillRectangle(b, 1, y, 22, 2);
                        g.FillRectangle(b, 2, y + 2, 3, 5);
                        if (f > 0)
                            g.FillRectangle(b, 10, y + 2, 3, 5);
                        g.FillRectangle(b, 19, y + 2, 3, 5);
                    }
                }
                using (Pen gone = new Pen(Color.FromArgb(120, 120, 120), 1f))
                {
                    gone.DashStyle = DashStyle.Dot;
                    g.DrawRectangle(gone, 10, 18, 3, 4);
                }
                using (Pen ground = new Pen(Color.FromArgb(60, 60, 60), 1.5f))
                    g.DrawLine(ground, 0, 23, 24, 23);
            }
            return bmp;
        }

        /// <summary>24x24: a grey frame drawn as lines, the building before analysis.</summary>
        public static Bitmap Frame()
        {
            Bitmap bmp = new Bitmap(24, 24);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (SolidBrush slab = new SolidBrush(Color.FromArgb(150, 150, 150)))
                using (SolidBrush column = new SolidBrush(Color.FromArgb(90, 90, 90)))
                {
                    for (int f = 0; f < 3; f++)
                    {
                        int y = 16 - f * 7;
                        g.FillRectangle(slab, 1, y, 22, 2);
                        foreach (int x in new[] { 2, 10, 19 })
                            g.FillRectangle(column, x, y + 2, 3, 5);
                    }
                }
                using (Pen accent = new Pen(Heatmap.Of(0.3), 1.5f))
                    g.DrawLine(accent, 0, 23, 24, 23);
            }
            return bmp;
        }
    }
}
