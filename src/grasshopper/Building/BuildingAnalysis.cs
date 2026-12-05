using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Breakpoint.Collapse;
using Breakpoint.Structure;

namespace Breakpoint.Building
{
    public class BuildingModel
    {
        public List<Element> Elements = new List<Element>();
        public HashSet<int> Removed = new HashSet<int>();   // indices into Elements
        public double ImposedLoad = 3.0;                    // kN/m² on slabs and beams
        public double FinishesLoad = 1.0;                   // kN/m² on slabs and beams
        public Concrete Concrete = new Concrete("C30/37", 30.0);
        public double SlabRebarPercent = 0.5;
        public double ColumnRebarPercent = 1.0;
        public double Cover = 0.04;
        public double GridSpacing = 0.5;                    // plate analysis grid, m
        public double SupportSpacing = 1.0;                 // a wall supports a slab at points this far apart
        public double Tolerance = 0.03;                     // elements closer than this touch, m
    }

    public enum FailureMode
    {
        None,
        Bending,
        Punching,
        Crushing,
        Buckling,
        LosesSupport,
        Unstable
    }

    public class ElementResult
    {
        public int Index;
        public Element Element;
        public bool Removed, OnGround;

        // First analysis (with the removed elements gone): the heatmap.
        public double Util;
        public FailureMode Mode;            // governing check
        public SlabResult Field;            // plates: utilisation grid, local coordinates from (X0, Y0)
        public double Force;                // kN: axial force (posts) or total load (plates), design

        // Failure, if any: in which round of the progressive analysis, and how.
        public int Round = -1;
        public double FailUtil, FailTime = -1;
        public FailureMode FailMode;
        public SlabResult FailField;
        public Dictionary<int, double> FailPunching = new Dictionary<int, double>();   // contact -> util

        /// <summary>When it detaches from everything around it (lost its support, or tipped), or -1.</summary>
        public double FallTime = -1;

        public bool Fails
        {
            get { return Round >= 0; }
        }

        public bool FallsWhole
        {
            get { return FallTime >= 0; }
        }

        /// <summary>The element itself breaks (bending, punching, crushing, buckling), not only falls.</summary>
        public bool Breaks
        {
            get { return Fails && FailMode != FailureMode.LosesSupport && FailMode != FailureMode.Unstable; }
        }
    }

    public class BuildingResult
    {
        public List<ElementResult> Elements = new List<ElementResult>();
        public List<Contact> Contacts = new List<Contact>();
        public double GroundZ, TopZ;
        public int Rounds, FailCount;
        public double MaxUtil;
        public string Verdict = "";

        public bool Collapses
        {
            get { return FailCount > 0; }
        }
    }

    /// <summary>
    /// Gravity load path through any set of box-like elements, followed by
    /// simplified Eurocode 2 checks, repeated in rounds: elements that fail are taken
    /// out and the rest is analysed again, so failures can spread (progressive collapse).
    /// Loads go top-down: each element carries its own weight plus what rests on it,
    /// and hands it to the elements below. Plates (slabs, beams, blocks) are solved as
    /// grillages on point supports; posts (columns, walls) carry axial load.
    /// See docs/structural-method.md.
    /// </summary>
    public static class BuildingAnalysis
    {
        public const double RoundDelay = 0.6;        // s between rounds of failures in the animation
        public const double Unsupported = 10.0;      // utilisation shown when an element has nothing to stand on
        public const int MaxRounds = 8;

        private struct PointLoad
        {
            public Point2 At;
            public double F;
        }

        private class RoundResult
        {
            public double[] Util;
            public FailureMode[] Mode;
            public SlabResult[] Field;
            public double[] Force;
            public Dictionary<int, double>[] Punching;
        }

        public static BuildingResult Analyse(BuildingModel m)
        {
            if (m.Elements.Count == 0)
                throw new StructureException("No elements: connect solids (Breps, boxes, extrusions or closed meshes).");
            foreach (Element e in m.Elements)
            {
                if (e.Lx < 0.02 || e.Ly < 0.02 || e.Height < 0.02)
                    throw new StructureException(string.Format(
                        "Element #{0} is thinner than 2 cm. Model elements as solids, in metres or another unit Rhino knows.", e.Id));
                e.Classify();
            }

            BuildingResult result = new BuildingResult();
            result.GroundZ = m.Elements.Min(e => e.Z0);
            result.TopZ = m.Elements.Max(e => e.Z1);
            result.Contacts = FindContacts(m.Elements, m.Tolerance);
            for (int i = 0; i < m.Elements.Count; i++)
            {
                ElementResult er = new ElementResult();
                er.Index = i;
                er.Element = m.Elements[i];
                er.Removed = m.Removed.Contains(i);
                er.OnGround = m.Elements[i].Z0 <= result.GroundZ + m.Tolerance;
                result.Elements.Add(er);
            }

            bool[] alive = new bool[m.Elements.Count];
            HashSet<int> cut = new HashSet<int>();      // contacts that no longer carry anything
            for (int i = 0; i < alive.Length; i++)
                alive[i] = !m.Removed.Contains(i);

            for (int round = 0; round < MaxRounds; round++)
            {
                RoundResult rr = AnalyseRound(m, result, alive, cut, round == 0);
                List<int> failing = new List<int>(), falling = new List<int>();
                for (int i = 0; i < alive.Length; i++)
                {
                    if (!alive[i])
                        continue;
                    ElementResult er = result.Elements[i];
                    if (round == 0)
                    {
                        er.Util = rr.Util[i];
                        er.Mode = rr.Mode[i];
                        er.Field = rr.Field[i];
                        er.Force = rr.Force[i];
                    }
                    if (rr.Util[i] > 1.0 && !er.Fails)
                        failing.Add(i);
                    else if (er.Fails && Whole(rr.Mode[i]))
                        falling.Add(i);         // broke earlier, now nothing holds it up either
                }
                if (failing.Count == 0 && falling.Count == 0)
                    break;
                result.Rounds = round + 1;
                foreach (int i in failing)
                {
                    ElementResult er = result.Elements[i];
                    er.Round = round;
                    er.FailUtil = rr.Util[i];
                    er.FailMode = rr.Mode[i];
                    er.FailField = rr.Field[i] ?? er.Field;
                    er.FailPunching = rr.Punching[i];
                    er.FailTime = round * RoundDelay + (Whole(er.FailMode) ? 0.05 : CollapsePlan.BreakAfter(er.FailUtil));
                    if (Whole(er.FailMode))
                        er.FallTime = er.FailTime;
                    // A crushed or buckled post carries nothing any more, and an element with nothing
                    // to stand on falls as a whole. A slab that breaks in bending or punching breaks
                    // locally: it keeps carrying load elsewhere, and the physics shows what follows.
                    if (er.Element.IsPost || er.FallsWhole)
                        alive[i] = false;
                    result.FailCount++;
                }
                foreach (int i in falling)
                {
                    result.Elements[i].FallTime = round * RoundDelay + 0.05;
                    alive[i] = false;
                }
                foreach (int i in failing)
                    CutBrokenContacts(m, result, i, cut);
            }

            result.MaxUtil = result.Elements.Where(e => !e.Removed).Select(e => e.Util).DefaultIfEmpty(0).Max();
            result.Verdict = Verdict(m, result);
            return result;
        }

        private static bool Whole(FailureMode mode)
        {
            return mode == FailureMode.LosesSupport || mode == FailureMode.Unstable;
        }

        // ------------------------------------------------------------ contacts

        public static List<Contact> FindContacts(List<Element> els, double tol)
        {
            List<Contact> contacts = new List<Contact>();
            for (int i = 0; i < els.Count; i++)
                for (int j = i + 1; j < els.Count; j++)
                {
                    Contact c = Touch(els, i, j, tol);
                    if (c != null)
                        contacts.Add(c);
                }
            return contacts;
        }

        /// <summary>
        /// How two elements touch, or null. The lower one (lower underside) carries the
        /// upper one if the upper rests on its top, or if the lower one is a post that
        /// runs past the upper one's underside (a beam framing into a column, a slab cast
        /// between walls). Elements side by side at the same level are only glued.
        /// </summary>
        public static Contact Touch(List<Element> els, int i, int j, double tol)
        {
            return Touch(els[i], els[j], i, j, tol);
        }

        public static Contact Touch(Element a, Element b, int i, int j, double tol)
        {
            if (a.Z0 > b.Z1 + tol || b.Z0 > a.Z1 + tol)
                return null;
            List<Point2> region = Plan.Clip(a.Footprint(tol), b.Footprint(tol));
            if (region.Count < 3 || Plan.Area(region) < 1e-6)
                return null;
            List<Point2> overlap = Plan.Clip(a.Footprint(0), b.Footprint(0));
            double area = overlap.Count >= 3 ? Plan.Area(overlap) : 0.0;

            Contact c = new Contact();
            c.Region = region;
            c.Area = Math.Max(area, Plan.Area(region));
            bool aLower = a.Z0 <= b.Z0;
            c.Lower = aLower ? i : j;
            c.Upper = aLower ? j : i;
            Element lower = aLower ? a : b, upper = aLower ? b : a;
            if (upper.Z0 - lower.Z0 <= tol)
            {
                c.Supports = false;
                c.Z = (Math.Max(a.Z0, b.Z0) + Math.Min(a.Z1, b.Z1)) / 2;
            }
            else if (lower.Z1 <= upper.Z0 + tol)
            {
                c.Supports = true;      // resting on top
                c.Z = upper.Z0;
            }
            else
            {
                c.Supports = lower.IsPost;
                c.Z = c.Supports ? upper.Z0 : (upper.Z0 + Math.Min(lower.Z1, upper.Z1)) / 2;
            }
            return c;
        }

        // ------------------------------------------------------------ one round

        /// <summary>
        /// A slab broken in bending no longer carries what stands on the broken part, and
        /// punching tears it off the column below: those contacts stop carrying load.
        /// </summary>
        private static void CutBrokenContacts(BuildingModel m, BuildingResult res, int index, HashSet<int> cut)
        {
            ElementResult er = res.Elements[index];
            if (er.Element.IsPost || !er.Breaks || er.FailField == null)
                return;
            Element e = er.Element;
            for (int c = 0; c < res.Contacts.Count; c++)
            {
                Contact ct = res.Contacts[c];
                if (!ct.Supports)
                    continue;
                double punching;
                if (ct.Upper == index && er.FailPunching.TryGetValue(c, out punching) && punching > 1.0)
                    cut.Add(c);
                if (ct.Lower != index)
                    continue;
                double x0 = double.MaxValue, x1 = double.MinValue, y0 = double.MaxValue, y1 = double.MinValue;
                foreach (Point2 p in ct.Region)
                {
                    Point2 l = e.ToLocal(p);
                    x0 = Math.Min(x0, l.X); x1 = Math.Max(x1, l.X);
                    y0 = Math.Min(y0, l.Y); y1 = Math.Max(y1, l.Y);
                }
                if (BuildingCollapse.FieldUtil(er.FailField, e, x0, x1, y0, y1, 0.0) > 1.0)
                    cut.Add(c);
            }
        }

        private static RoundResult AnalyseRound(BuildingModel m, BuildingResult res, bool[] alive, HashSet<int> cut, bool record)
        {
            List<Element> els = m.Elements;
            int n = els.Count;
            RoundResult rr = new RoundResult();
            rr.Util = new double[n];
            rr.Mode = new FailureMode[n];
            rr.Field = new SlabResult[n];
            rr.Force = new double[n];
            rr.Punching = new Dictionary<int, double>[n];
            List<PointLoad>[] incoming = new List<PointLoad>[n];
            List<int>[] supports = new List<int>[n];
            for (int i = 0; i < n; i++)
            {
                incoming[i] = new List<PointLoad>();
                supports[i] = new List<int>();
                rr.Punching[i] = new Dictionary<int, double>();
            }
            for (int c = 0; c < res.Contacts.Count; c++)
            {
                Contact ct = res.Contacts[c];
                if (ct.Supports && alive[ct.Lower] && alive[ct.Upper] && !cut.Contains(c))
                    supports[ct.Upper].Add(c);
                if (record)
                    ct.Force = 0;
            }

            // Top-down: every element is solved after everything resting on it.
            List<int> order = Enumerable.Range(0, n).Where(i => alive[i])
                .OrderByDescending(i => els[i].Z0).ThenByDescending(i => els[i].Z1).ToList();
            foreach (int i in order)
            {
                Element e = els[i];
                bool onGround = res.Elements[i].OnGround;
                if (!onGround && supports[i].Count == 0)
                {
                    rr.Util[i] = Unsupported;
                    rr.Mode[i] = FailureMode.LosesSupport;
                    continue;
                }
                if (e.IsPost)
                {
                    double N = GrillageSolver.GammaG * GrillageSolver.ConcreteWeight * e.Volume + incoming[i].Sum(p => p.F);
                    rr.Force[i] = N;
                    CheckPost(m, e, N, out rr.Util[i], out rr.Mode[i]);
                    if (onGround)
                        continue;
                    double total = supports[i].Sum(c => res.Contacts[c].Area);
                    foreach (int c in supports[i])
                    {
                        Contact ct = res.Contacts[c];
                        double share = N * ct.Area / total;
                        List<Point2> pts = Plan.Sample(ct.Region, Smaller(els, ct), m.SupportSpacing);
                        foreach (Point2 p in pts)
                            incoming[ct.Lower].Add(new PointLoad { At = p, F = share / pts.Count });
                        if (record)
                            ct.Force += share;
                    }
                }
                else if (onGround)
                {
                    // Bearing on the ground over its whole underside.
                    rr.Force[i] = GrillageSolver.GammaG * GrillageSolver.ConcreteWeight * e.Volume + incoming[i].Sum(p => p.F);
                }
                else
                {
                    SolvePlate(m, res, i, supports[i], incoming, rr, record);
                }
            }
            return rr;
        }

        private static Element Smaller(List<Element> els, Contact c)
        {
            Element a = els[c.Lower], b = els[c.Upper];
            return a.Lx * a.Ly <= b.Lx * b.Ly ? a : b;
        }

        /// <summary>Axial compression and buckling of a column or wall (l0 = height, 0.3 Ecm I).</summary>
        private static void CheckPost(BuildingModel m, Element e, double N, out double util, out FailureMode mode)
        {
            double fcd = m.Concrete.FcdMPa * 1000.0, fyd = Steel.FydMPa * 1000.0, E = m.Concrete.EcmMPa * 1000.0;
            double a = Math.Min(e.Lx, e.Ly), b = Math.Max(e.Lx, e.Ly);
            double area = e.Lx * e.Ly * e.Fill;
            double nRd = area * (fcd + m.ColumnRebarPercent / 100.0 * fyd);
            double inertia = b * a * a * a / 12.0 * e.Fill;
            double nCr = Math.PI * Math.PI * 0.3 * E * inertia / (e.Height * e.Height);
            double uc = N / nRd, ub = N / nCr;
            util = Math.Max(uc, ub);
            mode = ub > uc ? FailureMode.Buckling : FailureMode.Crushing;
        }

        // ------------------------------------------------------------ plates

        private class SupportPoint
        {
            public double X, Y;             // local, from (X0, Y0)
            public Point2 World;
            public int Contact, Node;
            public double K, KRot, Half;
        }

        /// <summary>
        /// Grillage of a slab, beam or block on point supports where it rests on, or frames
        /// into, the elements below; loaded by its own weight, finishes and imposed load
        /// (slabs and beams) and the point loads of what stands on it.
        /// </summary>
        private static void SolvePlate(BuildingModel m, BuildingResult res, int index, List<int> supportContacts,
                                       List<PointLoad>[] incoming, RoundResult rr, bool record)
        {
            List<Element> els = m.Elements;
            Element e = els[index];
            double lx = e.Lx, ly = e.Ly, t = e.Height;
            double E = m.Concrete.EcmMPa * 1000.0;

            List<SupportPoint> sp = new List<SupportPoint>();
            foreach (int c in supportContacts)
            {
                Contact ct = res.Contacts[c];
                Element s = els[ct.Lower];
                List<Point2> pts = Plan.Sample(ct.Region, Smaller(els, ct), m.SupportSpacing);
                double share = Math.Max(ct.Area / pts.Count, 0.01);
                double h = Math.Max(0.5, s.Height);         // spring length: the supporting element's height
                double side = Math.Sqrt(share);
                foreach (Point2 w in pts)
                {
                    Point2 l = e.ToLocal(w);
                    SupportPoint p = new SupportPoint();
                    p.World = w;
                    p.X = Math.Max(0, Math.Min(lx, l.X - e.X0));
                    p.Y = Math.Max(0, Math.Min(ly, l.Y - e.Y0));
                    p.Contact = c;
                    p.K = E * share / h;
                    p.KRot = 4.0 * E * side * side * side * side / 12.0 / h;
                    p.Half = side / 2.0;
                    sp.Add(p);
                }
            }

            SlabResult r = new SlabResult(
                GrillageSolver.GridLines(lx, sp.Select(p => p.X), m.GridSpacing),
                GrillageSolver.GridLines(ly, sp.Select(p => p.Y), m.GridSpacing));
            int nx = r.Nx, ny = r.Ny;
            bool fastX = nx <= ny;
            Func<int, int, int> id = (i, j) => fastX ? j * (nx + 1) + i : i * (ny + 1) + j;
            int fast = fastX ? nx + 1 : ny + 1;
            int dofs = 3 * r.NodeCount;
            BandMatrix k = new BandMatrix(dofs, 3 * fast + 3);

            double t3 = t * t * t;
            double eiW = E * t3 / 12.0, gjW = E / 2.0 * t3 / 6.0;
            for (int j = 0; j <= ny; j++)
            {
                double b = r.TributaryY(j);
                for (int i = 0; i < nx; i++)
                    GrillageSolver.AddMember(k, id(i, j), id(i + 1, j), r.Xs[i + 1] - r.Xs[i], eiW * b, gjW * b, 1, 2);
            }
            for (int i = 0; i <= nx; i++)
            {
                double b = r.TributaryX(i);
                for (int j = 0; j < ny; j++)
                    GrillageSolver.AddMember(k, id(i, j), id(i, j + 1), r.Ys[j + 1] - r.Ys[j], eiW * b, gjW * b, 2, 1);
            }
            foreach (SupportPoint p in sp)
            {
                int ii = r.NearestX(p.X), jj = r.NearestY(p.Y);
                p.Node = r.Node(ii, jj);
                int dof = 3 * id(ii, jj);
                k.Add(dof, dof, p.K);
                k.Add(dof + 1, dof + 1, p.KRot);
                k.Add(dof + 2, dof + 2, p.KRot);
            }

            bool floor = e.Kind == ElementKind.Slab || e.Kind == ElementKind.Beam;
            double gk = GrillageSolver.ConcreteWeight * t * e.Fill + (floor ? m.FinishesLoad : 0.0);
            double qd = GrillageSolver.GammaG * gk + (floor ? GrillageSolver.GammaQ * m.ImposedLoad : 0.0);
            double[] f = new double[dofs];
            double total = 0;
            for (int j = 0; j <= ny; j++)
                for (int i = 0; i <= nx; i++)
                {
                    double load = qd * r.TributaryX(i) * r.TributaryY(j);
                    f[3 * id(i, j)] += load;
                    total += load;
                }
            foreach (PointLoad pl in incoming[index])
            {
                Point2 l = e.ToLocal(pl.At);
                int ii = r.NearestX(l.X - e.X0), jj = r.NearestY(l.Y - e.Y0);
                f[3 * id(ii, jj)] += pl.F;
                total += pl.F;
            }
            rr.Force[index] = total;

            if (k.Factor() >= 0)
            {
                rr.Util[index] = Unsupported;
                rr.Mode[index] = FailureMode.Unstable;
                return;
            }
            double[] u = k.Solve(f);
            GrillageSolver.SlabMoments(r, u, id, eiW, gjW);

            // Reactions go down to the supporting elements as point loads.
            Dictionary<int, double> contactForce = new Dictionary<int, double>();
            foreach (SupportPoint p in sp)
            {
                int ii = p.Node % (nx + 1), jj = p.Node / (nx + 1);
                double reaction = Math.Max(0.0, p.K * u[3 * id(ii, jj)]);
                Contact ct = res.Contacts[p.Contact];
                incoming[ct.Lower].Add(new PointLoad { At = p.World, F = reaction });
                double sum;
                contactForce.TryGetValue(p.Contact, out sum);
                contactForce[p.Contact] = sum + reaction;
                if (record)
                    ct.Force += reaction;
            }

            // Moments at the support faces rather than the theoretical peak on the point support.
            foreach (SupportPoint p in sp)
            {
                int ci = p.Node % (nx + 1), cj = p.Node / (nx + 1);
                double half = p.Half + 1e-9, ring = 0;
                List<int> inside = new List<int>();
                for (int j = 0; j <= ny; j++)
                    for (int i = 0; i <= nx; i++)
                    {
                        double dx = Math.Abs(r.Xs[i] - r.Xs[ci]), dy = Math.Abs(r.Ys[j] - r.Ys[cj]);
                        if (dx <= half && dy <= half)
                            inside.Add(r.Node(i, j));
                        else if (dx <= half + r.TributaryX(i) * 2 && dy <= half + r.TributaryY(j) * 2)
                            ring = Math.Max(ring, r.MDesign[r.Node(i, j)]);
                    }
                foreach (int q in inside)
                    r.MDesign[q] = ring;
            }

            // Bending: capacity per metre width with the slab reinforcement ratio.
            double d = t - m.Cover > 0.5 * t ? t - m.Cover : 0.5 * t;
            double fyd = Steel.FydMPa * 1000.0, fcd = m.Concrete.FcdMPa * 1000.0;
            double As = m.SlabRebarPercent / 100.0 * d;
            double x = As * fyd / (0.8 * fcd);
            double mRd = As * fyd * Math.Max(d - 0.4 * x, 0.5 * d);
            r.MomentCapacity = mRd;
            double bending = 0;
            for (int q = 0; q < r.NodeCount; q++)
            {
                r.Util[q] = r.MDesign[q] / mRd;
                bending = Math.Max(bending, r.Util[q]);
            }

            // Punching around columns (EC2 6.4, no shear reinforcement).
            double punching = 0;
            double dMm = d * 1000.0;
            double kSize = Math.Min(2.0, 1.0 + Math.Sqrt(200.0 / dMm));
            double rhoL = Math.Min(0.02, m.SlabRebarPercent / 100.0);
            double vRdc = Math.Max(0.18 / 1.5 * kSize * Math.Pow(100.0 * rhoL * m.Concrete.Fck, 1.0 / 3.0),
                                   0.035 * Math.Pow(kSize, 1.5) * Math.Sqrt(m.Concrete.Fck));
            foreach (KeyValuePair<int, double> cf in contactForce)
            {
                Contact ct = res.Contacts[cf.Key];
                if (els[ct.Lower].Kind != ElementKind.Column || e.Kind == ElementKind.Block)
                    continue;
                double a = Math.Sqrt(ct.Area);
                Point2 centre = e.ToLocal(Plan.Centroid(ct.Region));
                double cx = centre.X - e.X0, cy = centre.Y - e.Y0;
                double reach = a / 2.0 + 2.0 * d;
                bool nearX = Math.Min(cx, lx - cx) < reach, nearY = Math.Min(cy, ly - cy) < reach;
                double u1, beta;
                if (nearX && nearY) { u1 = 2 * a + Math.PI * d; beta = 1.5; }
                else if (nearX || nearY) { u1 = 3 * a + 2 * Math.PI * d; beta = 1.4; }
                else { u1 = 4 * a + 4 * Math.PI * d; beta = 1.15; }
                // Net punching force (EC2 6.4.3): load from a column standing right on top
                // goes straight through into the column below and does not punch the slab.
                double through = 0;
                foreach (PointLoad pl in incoming[index])
                    if (Plan.Inside(ct.Region, pl.At))
                        through += pl.F;
                double util = beta * Math.Max(0.0, cf.Value - through) / (u1 * d) / 1000.0 / vRdc;
                rr.Punching[index][cf.Key] = util;
                punching = Math.Max(punching, util);
                for (int j = 0; j <= ny; j++)
                    for (int i = 0; i <= nx; i++)
                    {
                        double dx = r.Xs[i] - cx, dy = r.Ys[j] - cy;
                        if (dx * dx + dy * dy <= reach * reach)
                        {
                            int q = r.Node(i, j);
                            r.Util[q] = Math.Max(r.Util[q], util);
                        }
                    }
            }

            r.MaxSlabBendingUtil = bending;
            r.MaxPunchingUtil = punching;
            r.MaxUtil = Math.Max(bending, punching);
            rr.Field[index] = r;
            rr.Util[index] = r.MaxUtil;
            rr.Mode[index] = punching > bending ? FailureMode.Punching : FailureMode.Bending;
        }

        // ------------------------------------------------------------ verdict

        public static string Describe(FailureMode mode)
        {
            switch (mode)
            {
                case FailureMode.Bending: return "breaks in bending";
                case FailureMode.Punching: return "punches through at a column";
                case FailureMode.Crushing: return "is crushed";
                case FailureMode.Buckling: return "buckles";
                case FailureMode.LosesSupport: return "loses its support";
                case FailureMode.Unstable: return "tips over (supports in one line)";
                default: return "holds";
            }
        }

        public static string Check(FailureMode mode)
        {
            switch (mode)
            {
                case FailureMode.Bending: return "bending";
                case FailureMode.Punching: return "punching";
                case FailureMode.Crushing: return "compression";
                case FailureMode.Buckling: return "buckling";
                case FailureMode.LosesSupport: return "no support";
                case FailureMode.Unstable: return "unstable";
                default: return "on the ground";
            }
        }

        /// <summary>One line per element, for the Info output.</summary>
        public static string Info(ElementResult er)
        {
            Element e = er.Element;
            string size = string.Format(CultureInfo.InvariantCulture, "{0:0.##} x {1:0.##} x {2:0.##} m",
                                        Math.Min(e.Lx, e.Ly), Math.Max(e.Lx, e.Ly), e.Height);
            if (er.Removed)
                return string.Format("{0} ({1}): removed", e.Name, size);
            string line = string.Format(CultureInfo.InvariantCulture, "{0} ({1}): {2} {3}",
                                        e.Name, size, GrillageSolver.Percent(er.Util), Check(er.Mode));
            if (er.Fails)
                line += string.Format(CultureInfo.InvariantCulture, "; FAILS in round {0} at {1:0.0} s: {2}",
                                      er.Round + 1, er.FailTime, Describe(er.FailMode));
            if (er.Breaks && er.FallsWhole)
                line += string.Format(CultureInfo.InvariantCulture, ", then loses its support at {0:0.0} s", er.FallTime);
            return line;
        }

        private static string Verdict(BuildingModel m, BuildingResult r)
        {
            CultureInfo ci = CultureInfo.InvariantCulture;
            StringBuilder sb = new StringBuilder();
            List<ElementResult> standing = r.Elements.Where(e => !e.Removed).ToList();
            ElementResult worst = standing.OrderByDescending(e => e.Util).FirstOrDefault();
            if (!r.Collapses)
            {
                sb.AppendLine(worst == null ? "Nothing left standing." : string.Format(ci,
                    "STANDS: highest utilisation {0} ({1}, {2})", GrillageSolver.Percent(worst.Util), worst.Element.Name, Check(worst.Mode)));
            }
            else
            {
                sb.AppendLine(string.Format(ci, "COLLAPSES: {0} of {1} elements fail, in {2} round{3}",
                                            r.FailCount, standing.Count, r.Rounds, r.Rounds == 1 ? "" : "s"));
            }
            if (m.Removed.Count > 0)
                sb.AppendLine("Removed: " + string.Join(", ", r.Elements.Where(e => e.Removed).Select(e => e.Element.Name)));
            for (int round = 0; round < r.Rounds; round++)
            {
                List<ElementResult> f = r.Elements.Where(e => e.Round == round).OrderBy(e => e.FailTime).ToList();
                IEnumerable<string> names = f.Take(8).Select(e => string.Format(ci, "{0} {1} ({2})",
                    e.Element.Name, Describe(e.FailMode), GrillageSolver.Percent(e.FailUtil)));
                sb.AppendLine(string.Format(ci, "Round {0}: {1}{2}", round + 1, string.Join("; ", names),
                                            f.Count > 8 ? string.Format("; and {0} more", f.Count - 8) : ""));
            }
            foreach (ElementKind kind in Enum.GetValues(typeof(ElementKind)))
            {
                List<ElementResult> of = standing.Where(e => e.Element.Kind == kind).ToList();
                if (of.Count == 0)
                    continue;
                ElementResult w = of.OrderByDescending(e => e.Util).First();
                sb.AppendLine(string.Format(ci, "{0,-8} x{1,-3} highest {2,5} ({3})", kind.ToString().ToLowerInvariant() + "s",
                                            of.Count, GrillageSolver.Percent(w.Util), w.Element.Name));
            }
            sb.Append("Colours: blue < 50% < green < 80% < yellow < 100% = red < purple (fails)");
            return sb.ToString();
        }
    }
}
