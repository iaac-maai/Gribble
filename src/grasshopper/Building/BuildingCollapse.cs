using System;
using System.Collections.Generic;
using System.Linq;
using Breakpoint.Collapse;
using Breakpoint.Structure;
using Breakpoint.Util;
using Newtonsoft.Json.Linq;

namespace Breakpoint.Building
{
    /// <summary>
    /// Breakable model of a building for Blender. Every element still standing is
    /// cut into chunks (slabs into tiles, columns and walls into segments), glued by
    /// joints: inside an element, between touching elements and to the ground.
    /// The progressive analysis decides which joints let go and when; every other
    /// joint holds its share of the static load and only snaps when hit much harder
    /// than that. Coordinates: world metres.
    /// </summary>
    public class BuildingCollapse
    {
        public const int DefaultMaxPieces = 200;
        public const double Density = 2500.0;               // kg/m³

        public class Piece
        {
            public int Element;                             // index into the model's elements
            public double X0, X1, Y0, Y1, Z0, Z1;           // in the element's local frame
            public double Angle;
            public double Util;
            public double Mass;                             // kg
        }

        public class Joint
        {
            public int A, B;                                // piece indices; B = -1 is the ground
            public double X, Y, Z;
            public double BreakTime = CollapsePlan.OnImpact;
            public double Strength;                         // kN, design load the joint carries when intact
        }

        public readonly List<Piece> Pieces = new List<Piece>();
        public readonly List<Joint> Joints = new List<Joint>();
        public double FloorZ, Seconds, ChunkSize;
        public int FailingJoints;
        public List<int>[] PiecesOf;                        // per element

        public static BuildingCollapse Build(BuildingModel m, BuildingResult r, int maxPieces)
        {
            BuildingCollapse plan = new BuildingCollapse();
            plan.FloorZ = r.GroundZ;
            List<Element> els = m.Elements;
            plan.PiecesOf = new List<int>[els.Count];
            for (int i = 0; i < els.Count; i++)
                plan.PiecesOf[i] = new List<int>();

            // Chunk size: as fine as the piece budget allows (simulation time grows with pieces).
            double s = 0.6;
            while (plan.Count(m, r, s) > maxPieces && s < 50)
                s *= 1.15;
            plan.ChunkSize = s;

            List<Element> chunkBoxes = new List<Element>();
            int[,,] dummy;
            for (int i = 0; i < els.Count; i++)
            {
                if (r.Elements[i].Removed)
                    continue;
                plan.Cut(m, r, i, s, chunkBoxes, out dummy);
            }

            // Glue between touching elements.
            double tol = m.Tolerance;
            for (int c = 0; c < r.Contacts.Count; c++)
            {
                Contact ct = r.Contacts[c];
                ElementResult lo = r.Elements[ct.Lower], up = r.Elements[ct.Upper];
                if (lo.Removed || up.Removed)
                    continue;
                double breakTime = CollapsePlan.OnImpact;
                if (lo.FallsWhole)
                    breakTime = lo.FallTime;
                if (up.FallsWhole)
                    breakTime = Earliest(breakTime, up.FallTime);
                double punching;
                if (ct.Supports && up.Fails && up.FailMode == FailureMode.Punching &&
                    up.FailPunching.TryGetValue(c, out punching) && punching > 1.0)
                    breakTime = Earliest(breakTime, up.Round * BuildingAnalysis.RoundDelay + CollapsePlan.BreakAfter(punching));

                List<Joint> found = new List<Joint>();
                foreach (int pa in plan.PiecesOf[ct.Lower])
                    foreach (int pb in plan.PiecesOf[ct.Upper])
                    {
                        Contact touch = BuildingAnalysis.Touch(chunkBoxes[pa], chunkBoxes[pb], pa, pb, tol);
                        if (touch == null)
                            continue;
                        Point2 at = Plan.Centroid(touch.Region);
                        Joint j = new Joint();
                        j.A = pa;
                        j.B = pb;
                        j.X = at.X;
                        j.Y = at.Y;
                        j.Z = touch.Z;
                        j.BreakTime = breakTime;
                        found.Add(j);
                    }
                foreach (Joint j in found)
                {
                    j.Strength = ct.Force / found.Count;
                    plan.Add(j);
                }
            }

            // Ground: what stands on the ground is anchored unless it fails.
            for (int i = 0; i < els.Count; i++)
            {
                ElementResult er = r.Elements[i];
                if (er.Removed || !er.OnGround)
                    continue;
                List<int> bottom = plan.PiecesOf[i].Where(p => plan.Pieces[p].Z0 <= els[i].Z0 + 1e-6).ToList();
                foreach (int p in bottom)
                {
                    Piece piece = plan.Pieces[p];
                    Point2 at = els[i].ToWorld((piece.X0 + piece.X1) / 2, (piece.Y0 + piece.Y1) / 2);
                    Joint j = new Joint();
                    j.A = p;
                    j.B = -1;
                    j.X = at.X;
                    j.Y = at.Y;
                    j.Z = piece.Z0;
                    j.BreakTime = er.Fails ? er.FailTime + 0.15 : CollapsePlan.Never;
                    j.Strength = er.Force / bottom.Count;
                    plan.Add(j);
                }
            }

            double lastFailure = r.Elements.Where(e => e.Fails).Select(e => e.FailTime).DefaultIfEmpty(0).Max();
            double fall = Math.Sqrt(2.0 * Math.Max(1.0, r.TopZ - r.GroundZ) / 9.81);
            plan.Seconds = Math.Max(3.0, Math.Min(10.0, lastFailure + 1.3 * fall + 1.5));
            return plan;
        }

        private static double Earliest(double current, double t)
        {
            return current < 0 ? t : Math.Min(current, t);
        }

        // ------------------------------------------------------------ chunks

        private static void Divisions(Element e, double s, out int nx, out int ny, out int nz)
        {
            if (e.IsPost)
            {
                nz = Math.Max(2, Math.Min(6, (int)Math.Round(e.Height / s)));
                nx = e.Lx >= e.Ly ? Math.Max(1, (int)Math.Round(e.Lx / s)) : 1;
                ny = e.Ly > e.Lx ? Math.Max(1, (int)Math.Round(e.Ly / s)) : 1;
            }
            else
            {
                nx = Math.Max(1, (int)Math.Round(e.Lx / s));
                ny = Math.Max(1, (int)Math.Round(e.Ly / s));
                nz = 1;
            }
        }

        private int Count(BuildingModel m, BuildingResult r, double s)
        {
            int total = 0;
            for (int i = 0; i < m.Elements.Count; i++)
            {
                if (r.Elements[i].Removed)
                    continue;
                int nx, ny, nz;
                Divisions(m.Elements[i], s, out nx, out ny, out nz);
                total += nx * ny * nz;
            }
            return total;
        }

        private void Cut(BuildingModel m, BuildingResult r, int index, double s, List<Element> boxes, out int[,,] grid)
        {
            Element e = m.Elements[index];
            ElementResult er = r.Elements[index];
            int nx, ny, nz;
            Divisions(e, s, out nx, out ny, out nz);
            grid = new int[nx, ny, nz];
            double dx = e.Lx / nx, dy = e.Ly / ny, dz = e.Height / nz;
            for (int k = 0; k < nz; k++)
                for (int j = 0; j < ny; j++)
                    for (int i = 0; i < nx; i++)
                    {
                        Piece p = new Piece();
                        p.Element = index;
                        p.Angle = e.Angle;
                        p.X0 = e.X0 + i * dx;
                        p.X1 = p.X0 + dx;
                        p.Y0 = e.Y0 + j * dy;
                        p.Y1 = p.Y0 + dy;
                        p.Z0 = e.Z0 + k * dz;
                        p.Z1 = p.Z0 + dz;
                        p.Mass = Density * dx * dy * dz * e.Fill;
                        p.Util = er.Field != null ? FieldUtil(er.Field, e, p.X0, p.X1, p.Y0, p.Y1, 0) : er.Util;
                        grid[i, j, k] = Pieces.Count;
                        PiecesOf[index].Add(Pieces.Count);
                        Pieces.Add(p);

                        Element box = new Element();
                        box.Id = e.Id;
                        box.Angle = e.Angle;
                        box.Kind = e.Kind;
                        box.X0 = p.X0; box.X1 = p.X1; box.Y0 = p.Y0; box.Y1 = p.Y1; box.Z0 = p.Z0; box.Z1 = p.Z1;
                        boxes.Add(box);
                    }

            // Joints inside the element.
            bool breaks = er.Breaks;
            SlabResult field = er.FailField ?? er.Field;
            double reach = 0.6 * m.GridSpacing;
            for (int k = 0; k < nz; k++)
                for (int j = 0; j < ny; j++)
                    for (int i = 0; i < nx; i++)
                    {
                        int here = grid[i, j, k];
                        Piece p = Pieces[here];
                        double xm = (p.X0 + p.X1) / 2, ym = (p.Y0 + p.Y1) / 2, zm = (p.Z0 + p.Z1) / 2;
                        if (i + 1 < nx)
                            AddInside(e, er, here, grid[i + 1, j, k], p.X1, ym, zm,
                                      breaks && Splits(e, er, field, p.X1, p.X1, p.Y0, p.Y1, reach, k, nz), field, p.X1, p.X1, p.Y0, p.Y1, reach, nx * ny);
                        if (j + 1 < ny)
                            AddInside(e, er, here, grid[i, j + 1, k], xm, p.Y1, zm,
                                      breaks && Splits(e, er, field, p.X0, p.X1, p.Y1, p.Y1, reach, k, nz), field, p.X0, p.X1, p.Y1, p.Y1, reach, nx * ny);
                        if (k + 1 < nz)
                        {
                            // Up a column or wall: a buckling post kinks at mid-height, a crushed one breaks everywhere.
                            bool kink = breaks && (er.FailMode == FailureMode.Crushing ||
                                                   (er.FailMode == FailureMode.Buckling && k == nz / 2 - 1));
                            Joint jt = Inside(e, here, grid[i, j, k + 1], xm, ym, p.Z1);
                            jt.BreakTime = kink ? er.FailTime : CollapsePlan.OnImpact;
                            jt.Strength = er.Force / (nx * ny);
                            Add(jt);
                        }
                    }
        }

        /// <summary>A post's vertical faces split only when it is crushed; a plate's where its field exceeds capacity.</summary>
        private static bool Splits(Element e, ElementResult er, SlabResult field, double x0, double x1, double y0, double y1,
                                   double reach, int k, int nz)
        {
            if (e.IsPost)
                return er.FailMode == FailureMode.Crushing;
            return field != null && FieldUtil(field, e, x0, x1, y0, y1, reach) > 1.0;
        }

        private void AddInside(Element e, ElementResult er, int a, int b, double x, double y, double z, bool breaks,
                               SlabResult field, double x0, double x1, double y0, double y1, double reach, int perLayer)
        {
            Joint j = Inside(e, a, b, x, y, z);
            if (breaks)
            {
                double util = e.IsPost || field == null ? er.FailUtil : FieldUtil(field, e, x0, x1, y0, y1, reach);
                j.BreakTime = e.IsPost ? er.FailTime : er.Round * BuildingAnalysis.RoundDelay + CollapsePlan.BreakAfter(util);
            }
            Add(j);
        }

        private Joint Inside(Element e, int a, int b, double x, double y, double z)
        {
            Point2 w = e.ToWorld(x, y);
            Joint j = new Joint();
            j.A = a;
            j.B = b;
            j.X = w.X;
            j.Y = w.Y;
            j.Z = z;
            return j;
        }

        /// <summary>Highest field utilisation within a local rectangle (grown by reach), or at the nearest node.</summary>
        public static double FieldUtil(SlabResult f, Element e, double x0, double x1, double y0, double y1, double reach)
        {
            double u = -1;
            for (int j = 0; j <= f.Ny; j++)
            {
                double y = f.Ys[j] + e.Y0;
                if (y < y0 - reach - 1e-9 || y > y1 + reach + 1e-9)
                    continue;
                for (int i = 0; i <= f.Nx; i++)
                {
                    double x = f.Xs[i] + e.X0;
                    if (x >= x0 - reach - 1e-9 && x <= x1 + reach + 1e-9)
                        u = Math.Max(u, f.Util[f.Node(i, j)]);
                }
            }
            if (u >= 0)
                return u;
            return f.Util[f.Node(f.NearestX((x0 + x1) / 2 - e.X0), f.NearestY((y0 + y1) / 2 - e.Y0))];
        }

        /// <summary>Utilisation at a local point (for colouring display meshes).</summary>
        public static double FieldAt(SlabResult f, Element e, double x, double y)
        {
            return f.Util[f.Node(f.NearestX(x - e.X0), f.NearestY(y - e.Y0))];
        }

        private void Add(Joint j)
        {
            Joints.Add(j);
            if (j.BreakTime >= 0)
                FailingJoints++;
        }

        // ------------------------------------------------------------ message

        public JObject ToMessage(int samples)
        {
            JArray pieces = new JArray();
            foreach (Piece p in Pieces)
            {
                JObject o = new JObject();
                o["box"] = new JArray(R(p.X0), R(p.X1), R(p.Y0), R(p.Y1), R(p.Z0), R(p.Z1));
                if (p.Angle != 0)
                    o["rot"] = Math.Round(p.Angle, 7);
                o["mass"] = Math.Round(p.Mass, 2);
                System.Drawing.Color c = Heatmap.Of(p.Util);
                o["color"] = new JArray(c.R, c.G, c.B);      // only used when saved as a .blend
                pieces.Add(o);
            }
            JArray joints = new JArray();
            foreach (Joint j in Joints)
            {
                JObject o = new JObject();
                o["a"] = j.A;
                o["b"] = j.B;
                o["at"] = new JArray(R(j.X), R(j.Y), R(j.Z));
                o["break"] = Math.Round(j.BreakTime, 3);
                // Blender has only the concrete's weight (no imposed load, no safety factor).
                if (j.Strength > 0)
                    o["strength"] = Math.Round(j.Strength * 1000.0 / GrillageSolver.GammaG, 1);   // N
                joints.Add(o);
            }
            JObject msg = new JObject();
            msg["type"] = "collapse";
            msg["pieces"] = pieces;
            msg["joints"] = joints;
            msg["floor"] = FloorZ;
            msg["time"] = Seconds;
            msg["samples"] = samples;
            return msg;
        }

        private static double R(double v)
        {
            return Math.Round(v, 5);
        }
    }
}
