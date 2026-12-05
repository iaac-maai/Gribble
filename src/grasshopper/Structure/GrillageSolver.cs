using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Breakpoint.Structure
{
    /// <summary>
    /// Linear-elastic grillage analysis of a slab on columns, followed by simplified
    /// Eurocode 2 checks. See docs/structural-method.md for the method and its limits.
    ///
    /// Unknowns per grid node: w (deflection, downward +), and the slopes dw/dx and
    /// dw/dy. Using slopes rather than rotations keeps every sign convention
    /// identical for both member directions.
    /// </summary>
    public static class GrillageSolver
    {
        // Poisson's ratio 0, as EC2 3.1.3(4) allows for cracked concrete. With nu = 0 the
        // grillage (bending E t³/12 and torsion G t³/6 per width, Hambly) stores exactly the
        // strain energy of a continuous plate; nu = 0.2 would leave bending and torsion inconsistent.
        public const double Poisson = 0.0;
        public const double ConcreteWeight = 25.0;     // kN/m³
        public const double GammaG = 1.35, GammaQ = 1.5;
        public const double Psi2 = 0.3;                // quasi-permanent share of the imposed load
        public const double CreepFactor = 3.0;         // long-term deflection = (1 + phi) x elastic, phi = 2
        public const double DeflectionRatio = 250.0;   // limit span / 250

        public static SlabResult Solve(SlabModel m)
        {
            Validate(m);
            SlabResult r = new SlabResult(
                GridLines(m.Lx, m.Columns.Select(p => p.X), m.GridSpacing),
                GridLines(m.Ly, m.Columns.Select(p => p.Y), m.GridSpacing));
            int nx = r.Nx, ny = r.Ny;

            // Solver node numbering runs along the shorter grid direction first,
            // which keeps the matrix band narrow.
            bool fastX = nx <= ny;
            Func<int, int, int> id = (i, j) => fastX ? j * (nx + 1) + i : i * (ny + 1) + j;
            int fast = fastX ? nx + 1 : ny + 1;
            int dofs = 3 * r.NodeCount;
            BandMatrix k = new BandMatrix(dofs, 3 * fast + 3);

            double t = m.Thickness, t3 = t * t * t;
            double E = m.Concrete.EcmMPa * 1000.0;               // kN/m²
            double G = E / (2.0 * (1.0 + Poisson));
            double eiPerWidth = E * t3 / 12.0;                   // kNm²/m
            double gjPerWidth = G * t3 / 6.0;                    // grillage torsion, Hambly

            // Members along X (bending uses dw/dx, torsion uses dw/dy) and along Y.
            for (int j = 0; j <= ny; j++)
            {
                double b = r.TributaryY(j);
                for (int i = 0; i < nx; i++)
                    AddMember(k, id(i, j), id(i + 1, j), r.Xs[i + 1] - r.Xs[i], eiPerWidth * b, gjPerWidth * b, 1, 2);
            }
            for (int i = 0; i <= nx; i++)
            {
                double b = r.TributaryX(i);
                for (int j = 0; j < ny; j++)
                    AddMember(k, id(i, j), id(i, j + 1), r.Ys[j + 1] - r.Ys[j], eiPerWidth * b, gjPerWidth * b, 2, 1);
            }

            // Columns: an axial spring, and rotational springs for a column fixed at its base.
            double a = m.ColumnSize, area = a * a, inertia = a * a * a * a / 12.0, h = m.ColumnHeight;
            double kAxial = E * area / h;
            double kRotation = m.FixedColumns ? 4.0 * E * inertia / h : 0.0;
            HashSet<int> used = new HashSet<int>();
            for (int c = 0; c < m.Columns.Count; c++)
            {
                ColumnResult col = new ColumnResult();
                col.Index = c;
                col.I = r.NearestX(m.Columns[c].X);
                col.J = r.NearestY(m.Columns[c].Y);
                col.X = r.Xs[col.I];
                col.Y = r.Ys[col.J];
                if (!used.Add(r.Node(col.I, col.J)))
                    throw new StructureException(string.Format(
                        "Column C{0} is at the same place as another column (closer than {1:0.00} m).",
                        c + 1, m.GridSpacing * MergeFraction));
                int d = 3 * id(col.I, col.J);
                k.Add(d, d, kAxial);
                k.Add(d + 1, d + 1, kRotation);
                k.Add(d + 2, d + 2, kRotation);
                r.Columns.Add(col);
            }

            // Uniform design load, lumped to the nodes by tributary area.
            double gk = ConcreteWeight * t + m.FinishesLoad;
            double qk = m.ImposedLoad;
            double qd = GammaG * gk + GammaQ * qk;
            double[] f = new double[dofs];
            for (int j = 0; j <= ny; j++)
                for (int i = 0; i <= nx; i++)
                {
                    double trib = r.TributaryX(i) * r.TributaryY(j);
                    f[3 * id(i, j)] = qd * trib;
                    r.TotalLoad += qd * trib;
                }

            if (k.Factor() >= 0)
                throw new StructureException(
                    "The structure is unstable: it needs at least 3 columns that are not in one line " +
                    "(or columns fixed into the slab).");
            double[] u = k.Solve(f);

            // Deflections. Service deflection: quasi-permanent load, long term (creep).
            double toService = (gk + Psi2 * qk) / qd * CreepFactor;
            for (int j = 0; j <= ny; j++)
                for (int i = 0; i <= nx; i++)
                {
                    double w = u[3 * id(i, j)];
                    r.DeflectionUls[r.Node(i, j)] = w;
                    r.Deflection[r.Node(i, j)] = w * toService;
                }

            SlabMoments(r, u, id, eiPerWidth, gjPerWidth);
            MomentsAtColumnFaces(m, r);
            CheckSlabBending(m, r);
            CheckColumns(m, r, u, id, kAxial, kRotation, qd);
            CheckDeflection(m, r);
            WriteVerdict(r);
            return r;
        }

        // ------------------------------------------------------------ assembly

        /// <summary>
        /// Grillage member between nodes a and b: Euler-Bernoulli bending on
        /// (w, slope along the member) and St Venant torsion on the other slope.
        /// </summary>
        public static void AddMember(BandMatrix k, int a, int b, double length, double ei, double gj,
                                      int bendSlope, int twistSlope)
        {
            double L = length, L2 = L * L, c = ei / (L2 * L);
            int[] dof = { 3 * a, 3 * a + bendSlope, 3 * b, 3 * b + bendSlope };
            double[,] kb =
            {
                { 12 * c, 6 * L * c, -12 * c, 6 * L * c },
                { 6 * L * c, 4 * L2 * c, -6 * L * c, 2 * L2 * c },
                { -12 * c, -6 * L * c, 12 * c, -6 * L * c },
                { 6 * L * c, 2 * L2 * c, -6 * L * c, 4 * L2 * c }
            };
            for (int p = 0; p < 4; p++)
                for (int q = 0; q <= p; q++)
                    k.Add(dof[p], dof[q], kb[p, q]);

            double kt = gj / L;
            int ta = 3 * a + twistSlope, tb = 3 * b + twistSlope;
            k.Add(ta, ta, kt);
            k.Add(tb, tb, kt);
            k.Add(tb, ta, -kt);
        }

        // ------------------------------------------------------------ moments

        /// <summary>
        /// Moments per unit width at the nodes, from the curvature at each member
        /// end (cubic Hermite shape), averaged over the members meeting at a node.
        /// With w downward, sagging moment m = -EI w''.
        /// </summary>
        public static void SlabMoments(SlabResult r, double[] u, Func<int, int, int> id, double ei, double gj)
        {
            int n = r.NodeCount;
            int[] cx = new int[n], cy = new int[n], ct = new int[n];
            for (int j = 0; j <= r.Ny; j++)
                for (int i = 0; i < r.Nx; i++)
                    MemberMoments(r, u, id(i, j), id(i + 1, j), r.Node(i, j), r.Node(i + 1, j), r.Xs[i + 1] - r.Xs[i], ei, gj, 1, 2,
                                  r.Mx, cx, ct);
            for (int i = 0; i <= r.Nx; i++)
                for (int j = 0; j < r.Ny; j++)
                    MemberMoments(r, u, id(i, j), id(i, j + 1), r.Node(i, j), r.Node(i, j + 1), r.Ys[j + 1] - r.Ys[j], ei, gj, 2, 1,
                                  r.My, cy, ct);
            for (int p = 0; p < n; p++)
            {
                if (cx[p] > 0) r.Mx[p] /= cx[p];
                if (cy[p] > 0) r.My[p] /= cy[p];
                if (ct[p] > 0) r.Mxy[p] /= ct[p];
                r.MDesign[p] = Math.Max(Math.Abs(r.Mx[p]), Math.Abs(r.My[p])) + Math.Abs(r.Mxy[p]);
            }
        }

        private static void MemberMoments(SlabResult r, double[] u, int sa, int sb, int na, int nb, double L,
                                          double ei, double gj, int bendSlope, int twistSlope,
                                          double[] moment, int[] count, int[] twistCount)
        {
            double w1 = u[3 * sa], t1 = u[3 * sa + bendSlope], w2 = u[3 * sb], t2 = u[3 * sb + bendSlope];
            double L2 = L * L;
            double curvatureA = (-6 * w1 - 4 * L * t1 + 6 * w2 - 2 * L * t2) / L2;
            double curvatureB = (6 * w1 + 2 * L * t1 - 6 * w2 + 4 * L * t2) / L2;
            moment[na] += -ei * curvatureA;
            moment[nb] += -ei * curvatureB;
            count[na]++;
            count[nb]++;

            double twist = Math.Abs(gj * (u[3 * sb + twistSlope] - u[3 * sa + twistSlope]) / L);
            r.Mxy[na] += twist;
            r.Mxy[nb] += twist;
            twistCount[na]++;
            twistCount[nb]++;
        }

        /// <summary>
        /// A point support gives a theoretical moment spike at the column centre that
        /// does not exist in reality (the column has a size). As in design practice,
        /// nodes inside a column's footprint take the highest moment just outside
        /// its face instead.
        /// </summary>
        private static void MomentsAtColumnFaces(SlabModel m, SlabResult r)
        {
            double half = m.ColumnSize / 2.0 + 1e-9;
            foreach (ColumnResult c in r.Columns)
            {
                double ring = 0.0;
                List<int> inside = new List<int>();
                for (int j = 0; j <= r.Ny; j++)
                    for (int i = 0; i <= r.Nx; i++)
                    {
                        double dx = Math.Abs(r.Xs[i] - c.X), dy = Math.Abs(r.Ys[j] - c.Y);
                        if (dx <= half && dy <= half)
                            inside.Add(r.Node(i, j));
                        else if (dx <= half + r.TributaryX(i) * 2 && dy <= half + r.TributaryY(j) * 2)
                            ring = Math.Max(ring, r.MDesign[r.Node(i, j)]);
                    }
                foreach (int p in inside)
                    r.MDesign[p] = ring;
            }
        }

        // ------------------------------------------------------------ checks

        private static double EffectiveDepth(SlabModel m)
        {
            return m.Thickness - m.Cover;
        }

        /// <summary>Bending capacity per metre width, rectangular stress block (EC2 3.1.7).</summary>
        public static double SlabMomentCapacity(SlabModel m)
        {
            double d = EffectiveDepth(m);
            double As = m.SlabRebarPercent / 100.0 * d;                // m²/m
            double fyd = Steel.FydMPa * 1000.0, fcd = m.Concrete.FcdMPa * 1000.0;
            double x = As * fyd / (0.8 * fcd);                         // neutral axis depth
            double z = Math.Max(d - 0.4 * x, 0.5 * d);
            return As * fyd * z;                                       // kNm/m
        }

        private static void CheckSlabBending(SlabModel m, SlabResult r)
        {
            r.MomentCapacity = SlabMomentCapacity(m);
            for (int p = 0; p < r.NodeCount; p++)
            {
                r.Util[p] = r.MDesign[p] / r.MomentCapacity;
                r.MaxSlabBendingUtil = Math.Max(r.MaxSlabBendingUtil, r.Util[p]);
            }
        }

        private static void CheckColumns(SlabModel m, SlabResult r, double[] u, Func<int, int, int> id,
                                         double kAxial, double kRotation, double qd)
        {
            double a = m.ColumnSize, area = a * a, inertia = a * a * a * a / 12.0;
            double d = EffectiveDepth(m);
            double fcd = m.Concrete.FcdMPa * 1000.0, fyd = Steel.FydMPa * 1000.0;
            double E = m.Concrete.EcmMPa * 1000.0;
            double rhoC = m.ColumnRebarPercent / 100.0;

            // Punching shear resistance without shear reinforcement (EC2 6.4.4).
            double dMm = d * 1000.0;
            double kSize = Math.Min(2.0, 1.0 + Math.Sqrt(200.0 / dMm));
            double rhoL = Math.Min(0.02, m.SlabRebarPercent / 100.0);
            double vRdc = Math.Max(0.18 / 1.5 * kSize * Math.Pow(100.0 * rhoL * m.Concrete.Fck, 1.0 / 3.0),
                                   0.035 * Math.Pow(kSize, 1.5) * Math.Sqrt(m.Concrete.Fck));   // MPa

            foreach (ColumnResult c in r.Columns)
            {
                int s = 3 * id(c.I, c.J);
                c.Force = kAxial * u[s];
                c.Moment = kRotation * Math.Sqrt(u[s + 1] * u[s + 1] + u[s + 2] * u[s + 2]);
                r.SumReactions += c.Force;

                // Compression with bending. Symmetric bars (half on each face, 15 % of the
                // width from the face), both yielding, rectangular stress block (EC2 3.1.7):
                //   N = 0.8 x b fcd   ->   M_Rd(N) = N (h/2 - 0.4 x) + As/2 fyd (h - 2 d')
                // Some compression raises the bending capacity; near N_Rd it drops to zero.
                double n = Math.Max(0.0, c.Force);
                c.ForceCapacity = area * (fcd + rhoC * fyd);
                c.MomentCapacity = ColumnMomentCapacity(n, c.ForceCapacity, a, fcd, rhoC * area * fyd);
                c.UtilCompression = n >= c.ForceCapacity
                    ? n / c.ForceCapacity
                    : Math.Max(n / c.ForceCapacity, c.Moment / c.MomentCapacity);

                // Buckling: Euler load with a reduced (cracked, long-term) stiffness 0.3 Ecm I, l0 = height.
                c.BucklingLoad = Math.PI * Math.PI * 0.3 * E * inertia / (m.ColumnHeight * m.ColumnHeight);
                c.UtilBuckling = Math.Max(0.0, c.Force) / c.BucklingLoad;

                // Punching: control perimeter at 2d from the column face, cut by slab edges.
                double reach = a / 2.0 + 2.0 * d;
                bool nearX = Math.Min(c.X, m.Lx - c.X) < reach;
                bool nearY = Math.Min(c.Y, m.Ly - c.Y) < reach;
                double u1, beta;
                if (nearX && nearY)
                {
                    c.Position = ColumnPosition.Corner;
                    u1 = 2 * a + Math.PI * d;
                    beta = 1.5;
                }
                else if (nearX || nearY)
                {
                    c.Position = ColumnPosition.Edge;
                    u1 = 3 * a + 2 * Math.PI * d;
                    beta = 1.4;
                }
                else
                {
                    c.Position = ColumnPosition.Interior;
                    u1 = 4 * a + 4 * Math.PI * d;
                    beta = 1.15;
                }
                double vEd = beta * Math.Max(0.0, c.Force) / (u1 * d) / 1000.0;   // MPa
                c.UtilPunching = vEd / vRdc;

                r.MaxColumnUtil = Math.Max(r.MaxColumnUtil, c.Util);
                r.MaxPunchingUtil = Math.Max(r.MaxPunchingUtil, c.UtilPunching);

                // Show punching on the slab, within the control perimeter.
                for (int j = 0; j <= r.Ny; j++)
                    for (int i = 0; i <= r.Nx; i++)
                    {
                        double dx = r.Xs[i] - c.X, dy = r.Ys[j] - c.Y;
                        if (dx * dx + dy * dy <= reach * reach)
                        {
                            int p = r.Node(i, j);
                            r.Util[p] = Math.Max(r.Util[p], c.UtilPunching);
                        }
                    }
            }
        }

        /// <summary>
        /// Simplified N-M interaction of a square column with symmetric bars (half on each
        /// face, 15 % of the width from the face). Up to the balanced load both bar layers
        /// yield: N = 0.8 x b fcd and M = N (h/2 - 0.4 x) + As/2 fyd (h - 2 d'). Above it,
        /// the capacity falls linearly to zero at N_Rd.
        /// </summary>
        public static double ColumnMomentCapacity(double n, double nRd, double a, double fcd, double steelForce)
        {
            double steelCouple = 0.5 * steelForce * (a - 2 * 0.15 * a);
            double nBalanced = 0.8 * (0.6 * 0.85 * a) * a * fcd;   // x = 0.6 d, d = 0.85 h
            Func<double, double> bothYield = N => N * (a / 2 - 0.4 * N / (0.8 * a * fcd)) + steelCouple;
            if (n <= nBalanced)
                return bothYield(n);
            if (n >= nRd)
                return 0.0;
            return bothYield(nBalanced) * (nRd - n) / (nRd - nBalanced);
        }

        private static void CheckDeflection(SlabModel m, SlabResult r)
        {
            double max = 0;
            foreach (double w in r.Deflection)
                max = Math.Max(max, Math.Abs(w));
            r.MaxDeflection = max;
            r.Span = EstimateSpan(m, r);
            r.DeflectionLimit = r.Span / DeflectionRatio;
        }

        /// <summary>Largest distance between column lines, or twice a cantilever.</summary>
        public static double EstimateSpan(SlabModel m, SlabResult r)
        {
            double span = Math.Max(SpanAlong(r.Columns.Select(c => c.X), m.Lx),
                                   SpanAlong(r.Columns.Select(c => c.Y), m.Ly));
            return Math.Max(span, 1e-3);
        }

        private static double SpanAlong(IEnumerable<double> positions, double length)
        {
            List<double> lines = positions.OrderBy(v => v).ToList();
            double span = 2.0 * Math.Max(lines[0], length - lines[lines.Count - 1]);
            for (int i = 1; i < lines.Count; i++)
                span = Math.Max(span, lines[i] - lines[i - 1]);
            return span;
        }

        // ------------------------------------------------------------ verdict

        private static void WriteVerdict(SlabResult r)
        {
            ColumnResult worstColumn = r.Columns.OrderByDescending(c => c.Util).First();
            ColumnResult worstPunching = r.Columns.OrderByDescending(c => c.UtilPunching).First();

            r.MaxUtil = Math.Max(r.MaxSlabBendingUtil, Math.Max(r.MaxColumnUtil, r.MaxPunchingUtil));
            string failure, check;
            if (r.MaxUtil == r.MaxColumnUtil)
            {
                failure = string.Format("Column {0} {1}", worstColumn.Name, worstColumn.Buckles ? "buckles" : "is crushed");
                check = string.Format("column {0}, {1}", worstColumn.Name, worstColumn.Buckles ? "buckling" : "compression + bending");
            }
            else if (r.MaxUtil == r.MaxPunchingUtil)
            {
                failure = string.Format("Slab punches through around column {0}", worstPunching.Name);
                check = string.Format("punching shear at column {0}", worstPunching.Name);
            }
            else
            {
                failure = "Slab breaks in bending";
                check = "slab bending";
            }
            r.Governing = r.Fails ? failure : check;

            CultureInfo ci = CultureInfo.InvariantCulture;
            StringBuilder sb = new StringBuilder();
            if (r.Fails)
                sb.AppendLine(string.Format(ci, "FAILS: {0} ({1} of capacity)", failure, Percent(r.MaxUtil)));
            else
                sb.AppendLine(string.Format(ci, "OK: highest utilisation {0} ({1})", Percent(r.MaxUtil), check));
            sb.AppendLine(string.Format(ci, "Slab bending      {0,5}", Percent(r.MaxSlabBendingUtil)));
            sb.AppendLine(string.Format(ci, "Punching shear    {0,5}  (column {1})", Percent(r.MaxPunchingUtil), worstPunching.Name));
            sb.AppendLine(string.Format(ci, "Columns           {0,5}  (column {1}, {2})", Percent(r.MaxColumnUtil),
                                        worstColumn.Name, worstColumn.Buckles ? "buckling" : "compression + bending"));
            sb.AppendLine(string.Format(ci, "Deflection        {0:0.0} cm  (limit {1:0.0} cm = span {2:0.0} m / 250){3}",
                                        r.MaxDeflection * 100, r.DeflectionLimit * 100, r.Span,
                                        r.TooFlexible ? "  TOO FLEXIBLE" : ""));
            sb.Append("Colours: blue < 50% < green < 80% < yellow < 100% = red < purple (fails)");
            r.Verdict = sb.ToString();
        }

        /// <summary>"87%"; far beyond capacity the exact number means nothing, so ">500%".</summary>
        public static string Percent(double util)
        {
            return util > 5.0 ? ">500%" : string.Format(CultureInfo.InvariantCulture, "{0:0}%", util * 100);
        }

        // ------------------------------------------------------------ helpers

        private static void Validate(SlabModel m)
        {
            if (m.Lx <= 0 || m.Ly <= 0)
                throw new StructureException("The slab outline has no size.");
            if (m.Thickness < 0.05 || m.Thickness > 2.0)
                throw new StructureException("Slab thickness must be between 0.05 and 2 m (input is in metres).");
            if (m.ColumnSize < 0.05 || m.ColumnSize > 3.0)
                throw new StructureException("Column size must be between 0.05 and 3 m (input is in metres).");
            if (m.ColumnHeight < 0.5 || m.ColumnHeight > 50)
                throw new StructureException("Column height must be between 0.5 and 50 m (input is in metres).");
            if (m.ImposedLoad < 0)
                throw new StructureException("The load cannot be negative.");
            if (m.Columns.Count == 0)
                throw new StructureException("There are no columns.");
            if (m.Thickness <= m.Cover + 0.01)
                throw new StructureException("The slab is too thin for its reinforcement cover.");
            foreach (Point2 p in m.Columns)
                if (p.X < -1e-6 || p.Y < -1e-6 || p.X > m.Lx + 1e-6 || p.Y > m.Ly + 1e-6)
                    throw new StructureException("A column point lies outside the slab outline.");
        }

        /// <summary>
        /// Grid lines across one side of the slab: the edges, a line through every
        /// column, and evenly spaced lines in between (about `spacing` apart, never
        /// closer than MergeFraction x spacing), so columns sit exactly on nodes.
        /// </summary>
        public static double[] GridLines(double length, IEnumerable<double> columns, double spacing)
        {
            int cells = Math.Max(MinCells, Math.Min(MaxCells, (int)Math.Round(length / spacing)));
            spacing = length / cells;
            double merge = spacing * MergeFraction;

            List<double> fixedLines = new List<double> { 0.0, length };
            foreach (double c in columns)
                fixedLines.Add(Math.Max(0.0, Math.Min(length, c)));
            fixedLines.Sort();
            List<double> anchors = new List<double>();
            foreach (double v in fixedLines)
                if (anchors.Count == 0 || v - anchors[anchors.Count - 1] > 1e-9)
                    anchors.Add(v);

            // Fill each gap between anchors with equal cells close to the target spacing.
            List<double> lines = new List<double> { anchors[0] };
            double last = anchors[0];
            for (int g = 1; g < anchors.Count; g++)
            {
                double gap = anchors[g] - last;
                if (gap < merge && g < anchors.Count - 1)
                    continue;   // a column within merge distance of the previous line: snap to it
                int n = Math.Max(1, (int)Math.Round(gap / spacing));
                for (int s = 1; s <= n; s++)
                    lines.Add(last + gap * s / n);
                last = anchors[g];
            }
            lines[lines.Count - 1] = length;
            return lines.ToArray();
        }

        public const double MergeFraction = 0.4;
        private const int MinCells = 4, MaxCells = 48;
    }
}
