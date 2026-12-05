using System.Collections.Generic;

namespace Breakpoint.Structure
{
    public struct Point2
    {
        public double X, Y;

        public Point2(double x, double y)
        {
            X = x;
            Y = y;
        }
    }

    /// <summary>
    /// A flat rectangular concrete slab on square columns. All values in metres,
    /// kN and kN/m². The slab's local origin is one corner, X along Lx, Y along Ly;
    /// z = 0 is the slab underside (top of the columns).
    /// </summary>
    public class SlabModel
    {
        public double Lx = 8.0;
        public double Ly = 6.0;
        public double Thickness = 0.30;
        public List<Point2> Columns = new List<Point2>();
        public double ColumnSize = 0.30;            // square column width
        public double ColumnHeight = 3.0;
        public double ImposedLoad = 3.0;            // kN/m², variable (people, furniture)
        public double FinishesLoad = 1.0;           // kN/m², permanent (floor build-up, partitions)
        public Concrete Concrete = new Concrete("C30/37", 30.0);
        public double SlabRebarPercent = 0.5;       // tension reinforcement ratio, each direction
        public double ColumnRebarPercent = 1.0;     // total longitudinal reinforcement ratio
        public double Cover = 0.04;                 // slab surface to reinforcement centre
        public double GridSpacing = 0.25;           // target grillage spacing
        public bool FixedColumns = true;            // columns cast monolithic with slab, fixed at base

        /// <summary>Evenly spread columns: 4 = 2x2, 6 = 3x2, 8 = 4x2, 9 = 3x3 ... flush with the slab edges.</summary>
        public void PlaceColumns(int count)
        {
            Columns.Clear();
            if (count < 1)
                return;
            int rows, perRow;
            int root = (int)System.Math.Round(System.Math.Sqrt(count));
            if (root * root == count)
            {
                rows = root;
                perRow = root;
            }
            else
            {
                rows = 2;
                perRow = (count + 1) / 2;
            }
            bool alongX = Lx >= Ly;   // more columns along the long side
            int nU = alongX ? perRow : rows, nV = alongX ? rows : perRow;
            double half = ColumnSize / 2.0;
            int placed = 0;
            for (int v = 0; v < nV && placed < count; v++)
            {
                for (int u = 0; u < nU && placed < count; u++)
                {
                    double x = nU == 1 ? Lx / 2 : half + u * (Lx - 2 * half) / (nU - 1);
                    double y = nV == 1 ? Ly / 2 : half + v * (Ly - 2 * half) / (nV - 1);
                    Columns.Add(new Point2(x, y));
                    placed++;
                }
            }
        }
    }

    public enum ColumnPosition
    {
        Interior,
        Edge,
        Corner
    }

    public class ColumnResult
    {
        public int Index;
        public double X, Y;                 // snapped to the analysis grid
        public int I, J;                    // grid node
        public ColumnPosition Position;
        public double Force;                // kN, design axial force (ULS)
        public double Moment;               // kNm, design moment at the column top
        public double ForceCapacity, MomentCapacity, BucklingLoad;   // kN, kNm, kN
        public double UtilCompression;      // N/N_Rd + M/M_Rd
        public double UtilBuckling;         // N/N_cr
        public double UtilPunching;         // v_Ed / v_Rd,c of the slab around this column

        /// <summary>The column itself (punching is a slab failure).</summary>
        public double Util
        {
            get { return System.Math.Max(UtilCompression, UtilBuckling); }
        }

        public bool Buckles
        {
            get { return UtilBuckling >= UtilCompression; }
        }

        public string Name
        {
            get { return "C" + (Index + 1); }
        }
    }

    /// <summary>Analysis results. Node arrays are row-major: index = j * (Nx + 1) + i.</summary>
    public class SlabResult
    {
        public readonly int Nx, Ny;             // cells in each direction
        public readonly double[] Xs, Ys;        // grid line positions (non-uniform: lines pass through every column)
        public double[] Deflection;         // m, downward, long-term service (for display)
        public double[] DeflectionUls;      // m, downward, design load, short-term (raw solver output)
        public double[] Mx, My, Mxy;        // kNm/m, design moments per unit width (sagging +)
        public double[] MDesign;            // kNm/m, Wood-Armer style: max(|mx|,|my|) + |mxy|
        public double[] Util;               // slab utilisation per node: bending, and punching near columns
        public double MomentCapacity;       // kNm/m
        public List<ColumnResult> Columns = new List<ColumnResult>();
        public double TotalLoad;            // kN, design load on the whole slab
        public double SumReactions;         // kN
        public double MaxDeflection, DeflectionLimit, Span;   // m
        public double MaxSlabBendingUtil, MaxPunchingUtil, MaxColumnUtil, MaxUtil;
        public string Governing = "";
        public string Verdict = "";

        public SlabResult(double[] xs, double[] ys)
        {
            Xs = xs;
            Ys = ys;
            Nx = xs.Length - 1;
            Ny = ys.Length - 1;
            int n = (Nx + 1) * (Ny + 1);
            Deflection = new double[n];
            DeflectionUls = new double[n];
            Mx = new double[n];
            My = new double[n];
            Mxy = new double[n];
            MDesign = new double[n];
            Util = new double[n];
        }

        public int NodeCount
        {
            get { return (Nx + 1) * (Ny + 1); }
        }

        public int Node(int i, int j)
        {
            return j * (Nx + 1) + i;
        }

        /// <summary>Width of slab that grid line x = Xs[i] represents (half of each neighbouring cell).</summary>
        public double TributaryX(int i)
        {
            return Tributary(Xs, i);
        }

        public double TributaryY(int j)
        {
            return Tributary(Ys, j);
        }

        private static double Tributary(double[] lines, int i)
        {
            double before = i > 0 ? lines[i] - lines[i - 1] : 0.0;
            double after = i < lines.Length - 1 ? lines[i + 1] - lines[i] : 0.0;
            return (before + after) / 2.0;
        }

        public int NearestX(double x)
        {
            return Nearest(Xs, x);
        }

        public int NearestY(double y)
        {
            return Nearest(Ys, y);
        }

        private static int Nearest(double[] lines, double v)
        {
            int best = 0;
            for (int i = 1; i < lines.Length; i++)
                if (System.Math.Abs(lines[i] - v) < System.Math.Abs(lines[best] - v))
                    best = i;
            return best;
        }

        public bool Fails
        {
            get { return MaxUtil > 1.0; }
        }

        public bool TooFlexible
        {
            get { return MaxDeflection > DeflectionLimit; }
        }
    }
}
