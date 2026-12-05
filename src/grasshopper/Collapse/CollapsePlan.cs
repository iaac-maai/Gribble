using System;
using System.Collections.Generic;
using Breakpoint.Structure;
using Newtonsoft.Json.Linq;

namespace Breakpoint.Collapse
{
    /// <summary>
    /// Turns analysis results into a breakable model for Blender: the slab is cut
    /// into tiles and each column into segments, glued by joints. Joints where the
    /// analysis says the structure is overloaded are scheduled to break (the worse
    /// the overload, the sooner); all other joints only break if something hits
    /// them hard enough. Grasshopper decides what fails; Blender only simulates
    /// how the pieces fall. Coordinates: slab-local metres, z = 0 at the slab underside.
    /// </summary>
    public class CollapsePlan
    {
        public const double Never = -2.0;       // joint never breaks (column bases that are not failing)
        public const double OnImpact = -1.0;    // joint breaks only under a hard impact
        public const double MaxSlabTiles = 80.0;

        public class Piece
        {
            public double X0, X1, Y0, Y1, Z0, Z1;
            public double Util;
            public string Label;
        }

        public class Joint
        {
            public int A, B;                    // piece indices; B = -1 is the ground
            public double X, Y, Z;
            public double BreakTime = OnImpact;
        }

        public readonly List<Piece> Pieces = new List<Piece>();
        public readonly List<Joint> Joints = new List<Joint>();
        public double FloorZ;
        public int FailingJoints;

        public static CollapsePlan Build(SlabModel m, SlabResult r)
        {
            CollapsePlan plan = new CollapsePlan();
            plan.FloorZ = -m.ColumnHeight;
            double t = m.Thickness;

            // Slab tiles following the analysis grid: about a metre across on small slabs, larger on
            // big ones so the whole slab stays around 80 tiles (simulation time grows faster than
            // the number of pieces).
            double target = Math.Max(0.5, Math.Max(Math.Min(1.2, Math.Min(m.Lx, m.Ly) / 6.0),
                                                   Math.Sqrt(m.Lx * m.Ly / MaxSlabTiles)));
            List<int> bx = Boundaries(r.Xs, target), by = Boundaries(r.Ys, target);
            int px = bx.Count - 1, py = by.Count - 1;
            int[,] tile = new int[px, py];
            for (int q = 0; q < py; q++)
                for (int p = 0; p < px; p++)
                {
                    Piece piece = new Piece();
                    piece.X0 = r.Xs[bx[p]];
                    piece.X1 = r.Xs[bx[p + 1]];
                    piece.Y0 = r.Ys[by[q]];
                    piece.Y1 = r.Ys[by[q + 1]];
                    piece.Z0 = 0.0;
                    piece.Z1 = t;
                    piece.Util = MaxUtil(r, bx[p], bx[p + 1], by[q], by[q + 1]);
                    piece.Label = "slab";
                    tile[p, q] = plan.Pieces.Count;
                    plan.Pieces.Add(piece);
                }

            // Slab joints: break where the slab is overloaded along the shared edge.
            for (int q = 0; q < py; q++)
                for (int p = 0; p + 1 < px; p++)
                {
                    double util = MaxUtil(r, bx[p + 1], bx[p + 1], by[q], by[q + 1]);
                    plan.Add(tile[p, q], tile[p + 1, q], r.Xs[bx[p + 1]], (r.Ys[by[q]] + r.Ys[by[q + 1]]) / 2, t / 2,
                             util > 1.0 ? BreakAfter(util) : OnImpact);
                }
            for (int q = 0; q + 1 < py; q++)
                for (int p = 0; p < px; p++)
                {
                    double util = MaxUtil(r, bx[p], bx[p + 1], by[q + 1], by[q + 1]);
                    plan.Add(tile[p, q], tile[p, q + 1], (r.Xs[bx[p]] + r.Xs[bx[p + 1]]) / 2, r.Ys[by[q + 1]], t / 2,
                             util > 1.0 ? BreakAfter(util) : OnImpact);
                }

            // Columns: 4 segments each, glued to each other, the ground and the slab tiles above.
            const int segments = 4;
            double a = m.ColumnSize, h = m.ColumnHeight / segments;
            foreach (ColumnResult c in r.Columns)
            {
                bool fails = c.Util > 1.0;
                double columnBreak = BreakAfter(c.Util);
                int first = plan.Pieces.Count;
                for (int s = 0; s < segments; s++)
                {
                    Piece piece = new Piece();
                    piece.X0 = c.X - a / 2;
                    piece.X1 = c.X + a / 2;
                    piece.Y0 = c.Y - a / 2;
                    piece.Y1 = c.Y + a / 2;
                    piece.Z0 = -m.ColumnHeight + s * h;
                    piece.Z1 = piece.Z0 + h;
                    piece.Util = s == segments - 1 ? Math.Max(c.Util, c.UtilPunching) : c.Util;
                    piece.Label = c.Name;
                    plan.Pieces.Add(piece);
                }
                for (int s = 0; s + 1 < segments; s++)
                {
                    // A buckling column kinks at mid-height; a crushed one breaks everywhere.
                    bool breaks = fails && (!c.Buckles || s == segments / 2 - 1);
                    plan.Add(first + s, first + s + 1, c.X, c.Y, -m.ColumnHeight + (s + 1) * h,
                             breaks ? columnBreak : OnImpact);
                }
                plan.Add(first, -1, c.X, c.Y, -m.ColumnHeight, fails ? columnBreak + 0.15 : Never);

                // Column head to every slab tile over the column; punching tears the slab off it.
                double punch = c.UtilPunching > 1.0 ? BreakAfter(c.UtilPunching) : OnImpact;
                HashSet<int> above = new HashSet<int>();
                for (int q = 0; q < py; q++)
                    for (int p = 0; p < px; p++)
                    {
                        Piece s = plan.Pieces[tile[p, q]];
                        if (s.X0 < c.X + a / 2 && s.X1 > c.X - a / 2 && s.Y0 < c.Y + a / 2 && s.Y1 > c.Y - a / 2)
                            above.Add(tile[p, q]);
                    }
                foreach (int s in above)
                {
                    Piece slabTile = plan.Pieces[s];
                    double jx = Math.Max(slabTile.X0, Math.Min(slabTile.X1, c.X));
                    double jy = Math.Max(slabTile.Y0, Math.Min(slabTile.Y1, c.Y));
                    plan.Add(first + segments - 1, s, jx, jy, 0.0, punch);
                }
            }
            return plan;
        }

        /// <summary>Seconds after the start at which an overloaded joint lets go: 1.0 s at 100 %, 0.2 s from 150 %.</summary>
        public static double BreakAfter(double util)
        {
            double u = Math.Max(1.0, Math.Min(1.5, util));
            return 0.2 + (1.5 - u) * 1.6;
        }

        private void Add(int a, int b, double x, double y, double z, double breakTime)
        {
            Joint j = new Joint();
            j.A = a;
            j.B = b;
            j.X = x;
            j.Y = y;
            j.Z = z;
            j.BreakTime = breakTime;
            Joints.Add(j);
            if (breakTime >= 0)
                FailingJoints++;
        }

        /// <summary>Grid line indices that cut the slab into tiles of about `target` metres.</summary>
        private static List<int> Boundaries(double[] lines, double target)
        {
            List<int> b = new List<int> { 0 };
            for (int i = 1; i < lines.Length; i++)
                if (lines[i] - lines[b[b.Count - 1]] >= target - 1e-9 || i == lines.Length - 1)
                    b.Add(i);
            // A sliver at the end joins its neighbour.
            if (b.Count > 2 && lines[b[b.Count - 1]] - lines[b[b.Count - 2]] < 0.4 * target)
                b.RemoveAt(b.Count - 2);
            return b;
        }

        private static double MaxUtil(SlabResult r, int i0, int i1, int j0, int j1)
        {
            double u = 0;
            for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                    u = Math.Max(u, r.Util[r.Node(i, j)]);
            return u;
        }

        public JObject ToMessage(double seconds, int samples)
        {
            JArray pieces = new JArray();
            foreach (Piece p in Pieces)
            {
                JObject o = new JObject();
                o["box"] = new JArray(Round(p.X0), Round(p.X1), Round(p.Y0), Round(p.Y1), Round(p.Z0), Round(p.Z1));
                pieces.Add(o);
            }
            JArray joints = new JArray();
            foreach (Joint j in Joints)
            {
                JObject o = new JObject();
                o["a"] = j.A;
                o["b"] = j.B;
                o["at"] = new JArray(Round(j.X), Round(j.Y), Round(j.Z));
                o["break"] = Math.Round(j.BreakTime, 3);
                joints.Add(o);
            }
            JObject msg = new JObject();
            msg["type"] = "collapse";
            msg["pieces"] = pieces;
            msg["joints"] = joints;
            msg["floor"] = FloorZ;
            msg["time"] = seconds;
            msg["samples"] = samples;
            return msg;
        }

        private static double Round(double v)
        {
            return Math.Round(v, 5);
        }
    }
}
