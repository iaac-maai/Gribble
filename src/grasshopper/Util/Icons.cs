using System.Drawing;
using System.Drawing.Drawing2D;

namespace Gribble.Util
{
    /// <summary>Icons drawn in code, so the plugin needs no image files.</summary>
    public static class Icons
    {
        private static readonly Color Shell = Color.FromArgb(58, 40, 28);       // shell brown
        private static readonly Color Rim = Color.FromArgb(30, 20, 14);

        /// <summary>The Gribble logo, size x size: a gribble seen from above, its segmented back banded by the heatmap.</summary>
        public static Bitmap Logo(int size)
        {
            Bitmap bmp = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                DrawGribble(g, 0, 0, size, size >= 48);
            }
            return bmp;
        }

        /// <summary>
        /// Draws the gribble in the box (x, y, s, s), head up: a small marine isopod seen from above,
        /// its segmented back banded by the heatmap. Coordinates below are in a 100 x 100 space.
        /// With detail off (small icons) the thin parts are drawn thicker and fewer segments are shown.
        /// </summary>
        public static void DrawGribble(Graphics g, float x, float y, float s, bool detail)
        {
            GraphicsState saved = g.Save();
            g.TranslateTransform(x, y);
            g.ScaleTransform(s / 100f, s / 100f);
            float thin = detail ? 3.4f : 6.5f;

            // seven pairs of short legs along the sides
            using (Pen leg = new Pen(Shell, thin))
            {
                leg.StartCap = LineCap.Round;
                leg.EndCap = LineCap.Round;
                int legs = detail ? 7 : 4;
                foreach (int side in new[] { -1, 1 })
                    for (int i = 0; i < legs; i++)
                    {
                        float y0 = 28 + i * (detail ? 8.6f : 15f);
                        float tilt = (i - (legs - 1) / 2f) * (detail ? 2.2f : 3.5f);
                        g.DrawLines(leg, Mirror(side, new[] { new PointF(34, y0), new PointF(25, y0 + tilt - 2), new PointF(20, y0 + tilt + 2) }));
                    }
                // antennae: a long and a short pair
                foreach (int side in new[] { -1, 1 })
                {
                    g.DrawLines(leg, Mirror(side, new[] { new PointF(44, 11), new PointF(36, 4), new PointF(27, 2) }));
                    if (detail)
                        g.DrawLines(leg, Mirror(side, new[] { new PointF(46, 10), new PointF(42, 3) }));
                }
                // tail forks (uropods)
                foreach (int side in new[] { -1, 1 })
                    g.DrawLines(leg, Mirror(side, new[] { new PointF(44, 88), new PointF(40, 97) }));
            }

            // the back: an oval capsule, banded hot (head end) to cool (tail)
            RectangleF back = new RectangleF(31, 20, 38, 70);
            using (GraphicsPath shape = new GraphicsPath())
            {
                float r = 17;
                shape.AddArc(back.X, back.Y, 2 * r, 2 * r, 180, 90);
                shape.AddArc(back.Right - 2 * r, back.Y, 2 * r, 2 * r, 270, 90);
                shape.AddArc(back.Right - 2 * r, back.Bottom - 2 * r, 2 * r, 2 * r, 0, 90);
                shape.AddArc(back.X, back.Bottom - 2 * r, 2 * r, 2 * r, 90, 90);
                shape.CloseFigure();
                GraphicsState inner = g.Save();
                g.SetClip(shape);
                int bands = detail ? 8 : 4;
                float h = back.Height / bands;
                for (int i = 0; i < bands; i++)
                {
                    double heat = 1.2 - 1.0 * i / (bands - 1);
                    using (SolidBrush b = new SolidBrush(Heatmap.Of(heat)))
                        g.FillRectangle(b, back.X, back.Y + i * h - 0.5f, back.Width, h + 1f);
                    if (i > 0)
                        using (Pen seam = new Pen(Color.FromArgb(detail ? 110 : 80, Rim), detail ? 1.8f : 2.5f))
                            g.DrawBezier(seam, back.X, back.Y + i * h - 1.5f, back.X + 12, back.Y + i * h + 1.5f,
                                         back.Right - 12, back.Y + i * h + 1.5f, back.Right, back.Y + i * h - 1.5f);
                }
                if (detail)
                    using (SolidBrush shine = new SolidBrush(Color.FromArgb(55, 255, 255, 255)))
                        g.FillEllipse(shine, 38, 26, 8, 40);
                g.Restore(inner);
                using (Pen rim = new Pen(Rim, detail ? 2.5f : 4f))
                    g.DrawPath(rim, shape);
            }

            // head with two eyes
            using (SolidBrush body = new SolidBrush(Shell))
            using (Pen rim = new Pen(Rim, detail ? 2.5f : 4f))
            {
                g.FillEllipse(body, 37, 8, 26, 17);
                g.DrawEllipse(rim, 37, 8, 26, 17);
            }
            if (detail)
                using (SolidBrush eye = new SolidBrush(Color.FromArgb(15, 10, 8)))
                {
                    g.FillEllipse(eye, 40.5f, 12.5f, 5, 5);
                    g.FillEllipse(eye, 54.5f, 12.5f, 5, 5);
                }
            g.Restore(saved);
        }

        private static PointF[] Mirror(int side, PointF[] points)
        {
            PointF[] result = new PointF[points.Length];
            for (int i = 0; i < points.Length; i++)
                result[i] = side < 0 ? points[i] : new PointF(100 - points[i].X, points[i].Y);
            return result;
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
