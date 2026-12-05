using System;
using System.Drawing;

namespace Breakpoint.Util
{
    /// <summary>Utilisation (1.0 = 100 % of capacity) to colour.</summary>
    public static class Heatmap
    {
        private static readonly double[] Stops = { 0.0, 0.5, 0.8, 1.0, 1.5 };
        private static readonly Color[] Colors =
        {
            Color.FromArgb(40, 80, 200),     // blue: relaxed
            Color.FromArgb(50, 170, 90),     // green: comfortable
            Color.FromArgb(245, 200, 40),    // yellow: working hard
            Color.FromArgb(225, 45, 35),     // red: at capacity
            Color.FromArgb(110, 20, 90)      // purple: far beyond, fails
        };

        public static Color Of(double util)
        {
            if (double.IsNaN(util) || util <= Stops[0])
                return Colors[0];
            for (int i = 1; i < Stops.Length; i++)
            {
                if (util <= Stops[i])
                {
                    double f = (util - Stops[i - 1]) / (Stops[i] - Stops[i - 1]);
                    return Lerp(Colors[i - 1], Colors[i], f);
                }
            }
            return Colors[Colors.Length - 1];
        }

        private static Color Lerp(Color a, Color b, double f)
        {
            return Color.FromArgb(
                (int)Math.Round(a.R + (b.R - a.R) * f),
                (int)Math.Round(a.G + (b.G - a.G) * f),
                (int)Math.Round(a.B + (b.B - a.B) * f));
        }
    }
}
