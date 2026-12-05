using System;
using System.Collections.Generic;
using System.Drawing;
using Breakpoint.Collapse;
using Breakpoint.Structure;
using Breakpoint.Util;
using Grasshopper.Kernel;
using Newtonsoft.Json.Linq;
using Rhino;
using Rhino.Geometry;

namespace Breakpoint.Components
{
    /// <summary>
    /// Structural heatmap of a slab on columns, and an animated collapse when it is
    /// overloaded. The analysis runs in Grasshopper; the collapse is simulated by a
    /// hidden Blender, which is only started when Collapse is switched on.
    /// </summary>
    public class BreakpointComponent : GH_Component
    {
        private const double CollapseSeconds = 4.0;
        private const int CollapseSamples = 72;

        // Collapses are simulated in Blender on a background thread, so Rhino never freezes.
        private readonly SimulationCache _simulations;

        public BreakpointComponent()
            : base("Breakpoint", "Breakpoint",
                   "Heatmap of how hard a concrete slab and its columns are working, " +
                   "and an animated collapse when they are overloaded.",
                   "Breakpoint", "Structure")
        {
            _simulations = new SimulationCache(() => RhinoApp.InvokeOnUiThread(new Action(Refresh)));
        }

        public override Guid ComponentGuid
        {
            get { return new Guid("8a2f6c1d-4e93-4b07-b5d8-1c7e3f90a6b2"); }
        }

        public override GH_Exposure Exposure
        {
            get { return GH_Exposure.primary; }
        }

        protected override Bitmap Icon
        {
            get { return Icons.Component(); }
        }

        protected override void RegisterInputParams(GH_InputParamManager p)
        {
            p.AddCurveParameter("Outline", "O",
                "Slab outline: a horizontal rectangle at the underside of the slab (= top of the columns)", GH_ParamAccess.item);
            p.AddNumberParameter("Thickness", "T", "Slab thickness in metres", GH_ParamAccess.item, 0.30);
            p.AddPointParameter("Columns", "C", "Column centres (optional). If empty, Count columns are placed evenly", GH_ParamAccess.list);
            p[2].Optional = true;
            p.AddIntegerParameter("Count", "N", "Number of columns to place when no points are given: 4, 6, 8, 9 ...", GH_ParamAccess.item, 4);
            p.AddNumberParameter("Size", "S", "Column width in metres (square columns)", GH_ParamAccess.item, 0.30);
            p.AddNumberParameter("Height", "H", "Column height in metres", GH_ParamAccess.item, 3.0);
            p.AddNumberParameter("Load", "L",
                "Imposed load in kN/m² (people, furniture): 2 home, 3 office, 5 crowd/assembly, 7.5 storage. " +
                "Self-weight is added automatically", GH_ParamAccess.item, 3.0);
            p.AddTextParameter("Concrete", "Cc", "Concrete class: C25/30, C30/37, C40/50 ...", GH_ParamAccess.item, "C30/37");
            p.AddNumberParameter("Rebar", "R", "Slab reinforcement in % of the section: 0.3 light, 0.5 typical, 1.0 heavy", GH_ParamAccess.item, 0.5);
            p.AddBooleanParameter("Collapse", "X", "Show the failure: simulate how the overloaded structure breaks (uses Blender)", GH_ParamAccess.item, false);
            p.AddNumberParameter("Scrub", "t", "Play the collapse: 0 = start, 1 = end (4 s)", GH_ParamAccess.item, 1.0);
        }

        protected override void RegisterOutputParams(GH_OutputParamManager p)
        {
            p.AddMeshParameter("Slab", "Sl", "Slab coloured by utilisation (empty while Collapse is on)", GH_ParamAccess.item);
            p.AddMeshParameter("Columns", "Co", "Columns coloured by utilisation (empty while Collapse is on)", GH_ParamAccess.list);
            p.AddMeshParameter("Pieces", "P", "The broken structure at the Scrub time (only while Collapse is on)", GH_ParamAccess.list);
            p.AddNumberParameter("Slab %", "S%", "Highest slab utilisation (bending or punching), % of capacity", GH_ParamAccess.item);
            p.AddNumberParameter("Columns %", "C%", "Utilisation of each column, % of capacity", GH_ParamAccess.list);
            p.AddNumberParameter("Deflection", "D", "Largest long-term slab deflection in cm", GH_ParamAccess.item);
            p.AddTextParameter("Verdict", "V", "What passes, what fails and why", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess da)
        {
            Curve outline = null;
            List<Point3d> points = new List<Point3d>();
            double thickness = 0.30, size = 0.30, height = 3.0, load = 3.0, rebar = 0.5, scrub = 1.0;
            int count = 4;
            string concrete = "C30/37";
            bool collapse = false;
            if (!da.GetData(0, ref outline))
                return;
            da.GetData(1, ref thickness);
            da.GetDataList(2, points);
            da.GetData(3, ref count);
            da.GetData(4, ref size);
            da.GetData(5, ref height);
            da.GetData(6, ref load);
            da.GetData(7, ref concrete);
            da.GetData(8, ref rebar);
            da.GetData(9, ref collapse);
            da.GetData(10, ref scrub);

            double scale = UnitScale();
            Plane plane;
            double lx, ly;
            string frameWarning;
            if (!SlabFrame(outline, scale, out plane, out lx, out ly, out frameWarning))
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, frameWarning);
                return;
            }
            if (frameWarning != null)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, frameWarning);

            // Slab-local metres <-> document.
            Transform toDoc = Transform.PlaneToPlane(Plane.WorldXY, plane) * Transform.Scale(Point3d.Origin, 1.0 / scale);
            Transform toLocal;
            toDoc.TryGetInverse(out toLocal);

            SlabModel model = new SlabModel();
            model.Lx = lx;
            model.Ly = ly;
            model.Thickness = thickness;
            model.ColumnSize = size;
            model.ColumnHeight = height;
            model.ImposedLoad = load;
            model.SlabRebarPercent = rebar;
            SlabResult result;
            try
            {
                model.Concrete = Concrete.Parse(concrete);
                if (points.Count > 0)
                {
                    foreach (Point3d pt in points)
                    {
                        Point3d local = pt;
                        local.Transform(toLocal);
                        model.Columns.Add(new Point2(local.X, local.Y));
                    }
                }
                else
                {
                    model.PlaceColumns(count);
                }
                result = GrillageSolver.Solve(model);
            }
            catch (StructureException ex)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, ex.Message);
                da.SetData(6, ex.Message);
                return;
            }

            AddRuntimeMessage(result.Fails ? GH_RuntimeMessageLevel.Warning : GH_RuntimeMessageLevel.Remark,
                              result.Verdict.Split('\n')[0]);

            List<double> columnPercent = new List<double>();
            foreach (ColumnResult c in result.Columns)
                columnPercent.Add(Math.Round(c.Util * 100.0, 1));
            da.SetData(3, Math.Round(Math.Max(result.MaxSlabBendingUtil, result.MaxPunchingUtil) * 100.0, 1));
            da.SetDataList(4, columnPercent);
            da.SetData(5, Math.Round(result.MaxDeflection * 100.0, 2));

            if (!collapse)
            {
                da.SetData(0, Transformed(SlabMesh(model, result), toDoc));
                List<Mesh> columns = new List<Mesh>();
                foreach (ColumnResult c in result.Columns)
                    columns.Add(Transformed(BoxMesh(c.X - size / 2, c.X + size / 2, c.Y - size / 2, c.Y + size / 2,
                                                    -height, 0.0, Heatmap.Of(c.Util)), toDoc));
                da.SetDataList(1, columns);
                da.SetData(6, result.Verdict);
                return;
            }

            // ---- Collapse ----
            CollapsePlan plan = CollapsePlan.Build(model, result);
            Transform[] motion = null;
            string collapseStatus;
            if (plan.FailingJoints == 0)
            {
                collapseStatus = "Nothing is overloaded, so nothing breaks: the structure stands.";
            }
            else
            {
                JObject message = plan.ToMessage(CollapseSeconds, CollapseSamples);
                List<Transform[]> frames;
                List<double> times;
                string error;
                if (_simulations.Get(message, out frames, out times, out error) != SimulationCache.State.Ready)
                    frames = null;
                if (error != null)
                {
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Error, error);
                    da.SetData(6, error + "\n\n" + result.Verdict);
                    return;
                }
                if (frames != null)
                {
                    int index = (int)Math.Round(Math.Max(0.0, Math.Min(1.0, scrub)) * (frames.Count - 1));
                    motion = frames[index];
                    collapseStatus = string.Format("Collapse at t = {0:0.00} s of {1:0} s  ({2} joints break)",
                                                   times[index], CollapseSeconds, plan.FailingJoints);
                }
                else
                {
                    collapseStatus = "Simulating the collapse in Blender... (Rhino stays usable; the pieces move when it is ready)";
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, "Simulating the collapse in the background...");
                }
            }

            List<Mesh> pieces = new List<Mesh>();
            for (int i = 0; i < plan.Pieces.Count; i++)
            {
                CollapsePlan.Piece p = plan.Pieces[i];
                Mesh mesh = BoxMesh(p.X0, p.X1, p.Y0, p.Y1, p.Z0, p.Z1, Heatmap.Of(p.Util));
                if (motion != null)
                    mesh.Transform(motion[i]);
                pieces.Add(Transformed(mesh, toDoc));
            }
            da.SetDataList(2, pieces);
            da.SetData(6, collapseStatus + "\n\n" + result.Verdict);
        }

        /// <summary>UI thread: re-run this component so it picks up the finished simulation.</summary>
        private void Refresh()
        {
            GH_Document doc = OnPingDocument();
            if (doc != null)
                doc.ScheduleSolution(10, d => ExpireSolution(false));
        }

        // ------------------------------------------------------------ geometry

        private static double UnitScale()
        {
            RhinoDoc doc = RhinoDoc.ActiveDoc;
            return doc == null ? 1.0 : RhinoMath.UnitScale(doc.ModelUnitSystem, UnitSystem.Meters);
        }

        /// <summary>
        /// Plane and size (metres) of the slab from its outline: a rectangle gives its own
        /// orientation; any other closed planar curve falls back to its bounding box.
        /// </summary>
        private static bool SlabFrame(Curve outline, double scale, out Plane plane, out double lx, out double ly,
                                      out string message)
        {
            plane = Plane.WorldXY;
            lx = ly = 0;
            message = null;
            Plane curvePlane;
            if (outline == null || !outline.IsClosed || !outline.TryGetPlane(out curvePlane))
            {
                message = "The outline must be a closed, flat curve (a rectangle).";
                return false;
            }
            if (Math.Abs(curvePlane.ZAxis.Z) < 0.999)
            {
                message = "The outline must be horizontal: gravity acts straight down.";
                return false;
            }

            Polyline pl;
            if (outline.TryGetPolyline(out pl) && pl.IsClosed && pl.Count == 5)
            {
                Vector3d vx = pl[1] - pl[0], vy = pl[3] - pl[0];
                if (Math.Abs(vx * vy) < 1e-3 * vx.Length * vy.Length)
                {
                    if (Vector3d.CrossProduct(vx, vy).Z < 0)
                    {
                        Vector3d swap = vx;
                        vx = vy;
                        vy = swap;
                    }
                    plane = new Plane(pl[0], vx, vy);
                    lx = vx.Length * scale;
                    ly = vy.Length * scale;
                    return true;
                }
            }

            BoundingBox box = outline.GetBoundingBox(true);
            plane = new Plane(box.Min, Vector3d.XAxis, Vector3d.YAxis);
            lx = (box.Max.X - box.Min.X) * scale;
            ly = (box.Max.Y - box.Min.Y) * scale;
            message = "The outline is not a rectangle: its bounding box is used as the slab.";
            return lx > 0 && ly > 0;
        }

        /// <summary>Slab as a solid mesh whose vertex colours follow the utilisation grid.</summary>
        private static Mesh SlabMesh(SlabModel m, SlabResult r)
        {
            Mesh mesh = new Mesh();
            int nx = r.Nx + 1, ny = r.Ny + 1, layer = nx * ny;
            foreach (double z in new[] { m.Thickness, 0.0 })
                for (int j = 0; j < ny; j++)
                    for (int i = 0; i < nx; i++)
                    {
                        mesh.Vertices.Add(r.Xs[i], r.Ys[j], z);
                        mesh.VertexColors.Add(Heatmap.Of(r.Util[r.Node(i, j)]));
                    }
            for (int j = 0; j < r.Ny; j++)
                for (int i = 0; i < r.Nx; i++)
                {
                    int a = j * nx + i, b = a + 1, c = a + 1 + nx, d = a + nx;
                    mesh.Faces.AddFace(a, b, c, d);                                  // top
                    mesh.Faces.AddFace(layer + a, layer + d, layer + c, layer + b);  // underside
                }
            for (int i = 0; i < r.Nx; i++)
            {
                SideFace(mesh, i, i + 1, layer);                                         // y = 0
                SideFace(mesh, r.Ny * nx + i + 1, r.Ny * nx + i, layer);                  // y = Ly
            }
            for (int j = 0; j < r.Ny; j++)
            {
                SideFace(mesh, (j + 1) * nx, j * nx, layer);                              // x = 0
                SideFace(mesh, j * nx + r.Nx, (j + 1) * nx + r.Nx, layer);                // x = Lx
            }
            mesh.Normals.ComputeNormals();
            mesh.Compact();
            return mesh;
        }

        private static void SideFace(Mesh mesh, int topA, int topB, int layer)
        {
            mesh.Faces.AddFace(topA, layer + topA, layer + topB, topB);
        }

        private static Mesh BoxMesh(double x0, double x1, double y0, double y1, double z0, double z1, Color color)
        {
            Mesh mesh = Mesh.CreateFromBox(new BoundingBox(x0, y0, z0, x1, y1, z1), 1, 1, 1);
            mesh.VertexColors.CreateMonotoneMesh(color);
            return mesh;
        }

        private static Mesh Transformed(Mesh mesh, Transform xform)
        {
            mesh.Transform(xform);
            return mesh;
        }
    }
}
