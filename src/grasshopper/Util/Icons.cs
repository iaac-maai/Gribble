using System.Drawing;
using System.Drawing.Drawing2D;

namespace Breakpoint.Util
{
    /// <summary>Icons drawn in code, so the plugin needs no image files.</summary>
    public static class Icons
    {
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
