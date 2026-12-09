using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Gribble.Building;
using Gribble.Collapse;
using Gribble.Engine;
using Gribble.Structure;
using Gribble.Util;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Rhino;
using Rhino.Display;
using Rhino.Geometry;

namespace Gribble.Components
{
    /// <summary>
    /// Any building made of solids: recognises columns, walls, slabs, beams and blocks,
    /// follows the load down to the ground, colours every element by how hard it works,
    /// and lets the building fall (Blender) when something is removed or overloaded.
    /// </summary>
    public class BuildingComponent : GH_Component
    {
        private const int Samples = 120;
        private const double BoxLike = 0.97;      // solids filling this much of their box are drawn as boxes

        private readonly SimulationCache _simulations;

        // Viewport extras: element numbers, removed elements as ghosts (document units).
        private readonly List<TextDot> _labels = new List<TextDot>();
        private readonly List<Mesh> _ghosts = new List<Mesh>();

        // Open in Blender: once per collapse result, in the background.
        private readonly object _exportLock = new object();
        private string _exportKey, _exportStatus;
        private bool _exporting, _exportFailed;

        // Live Blender: the last scene sent (pieces, with or without the collapse motion).
        private string _liveKey;
        private bool _livePlaying;    // Blender is playing this building by itself

        // Play: the collapse animates by itself in the Rhino viewport.
        private readonly System.Diagnostics.Stopwatch _clock = new System.Diagnostics.Stopwatch();

        // Display pieces are expensive for non-box solids: keep them for the current plan.
        private string _piecesKey;
        private List<Mesh> _pieceMeshes;

        public BuildingComponent()
            : base("Gribble Building", "Building",
                   "Drop in a whole building made of solids. Gribble recognises columns, walls, slabs and beams, " +
                   "colours each by how hard it works, and lets the building collapse when you remove or overload something.",
                   "Gribble", "Structure")
        {
            _simulations = new SimulationCache(() => RhinoApp.InvokeOnUiThread(new Action(Refresh)));
            LiveLink.Changed += () => RhinoApp.InvokeOnUiThread(new Action(Refresh));
        }

        public override Guid ComponentGuid
        {
            get { return new Guid("5d1e7b42-9c3a-4f6e-8b21-7a4c0e9d3f58"); }
        }

        public override GH_Exposure Exposure
        {
            get { return GH_Exposure.primary; }
        }

        protected override Bitmap Icon
        {
            get { return Icons.Building(); }
        }

        protected override void RegisterInputParams(GH_InputParamManager p)
        {
            p.AddGeometryParameter("Building", "B",
                "The building as solids, one per element: Breps, boxes, extrusions or closed meshes. " +
                "Columns, walls, slabs, beams and blocks are recognised from their proportions", GH_ParamAccess.list);
            p.AddIntegerParameter("Remove", "R",
                "Numbers of the elements to take out (shown in the viewport): what happens if this column goes? -1 = none",
                GH_ParamAccess.list);
            p[1].Optional = true;
            p.AddNumberParameter("Load", "L",
                "Imposed load on every floor in kN/m²: 2 home, 3 office, 5 crowd, 7.5 storage. Self-weight is added automatically",
                GH_ParamAccess.item, 3.0);
            p.AddTextParameter("Concrete", "Cc", "Concrete class: C25/30, C30/37, C40/50 ...", GH_ParamAccess.item, "C30/37");
            p.AddNumberParameter("Rebar", "Rb", "Slab and beam reinforcement in % of the section: 0.3 light, 0.5 typical, 1.0 heavy",
                                 GH_ParamAccess.item, 0.5);
            p.AddBooleanParameter("Collapse", "X", "Let it fall: simulate the collapse in Blender", GH_ParamAccess.item, false);
            p.AddNumberParameter("Scrub", "t", "Play the collapse: 0 = start, 1 = end", GH_ParamAccess.item, 1.0);
            p.AddBooleanParameter("Labels", "N", "Show element numbers in the viewport (to pick what to remove)", GH_ParamAccess.item, true);
            p.AddIntegerParameter("Detail", "D",
                "Most pieces in the collapse: more looks better, simulates slower (100 fast, 200 default, 500 slow)",
                GH_ParamAccess.item, BuildingCollapse.DefaultMaxPieces);
            p.AddBooleanParameter("Play", "Pl",
                "Play the collapse in the Rhino viewport by itself, in a loop (instead of dragging Scrub). Needs Collapse on",
                GH_ParamAccess.item, false);
            p.AddBooleanParameter("Open in Blender", "Bl",
                "Save the collapse as a .blend file (in Documents, Gribble folder) and open it in Blender: " +
                "play, orbit and render it there. Needs Collapse on", GH_ParamAccess.item, false);
            p.AddBooleanParameter("Live Blender", "Lv",
                "Mirror this in a live Blender window: the coloured building, and the collapse in sync with " +
                "Scrub and Play. Control it here, watch (and render) it there", GH_ParamAccess.item, false);
        }

        protected override void RegisterOutputParams(GH_OutputParamManager p)
        {
            p.AddMeshParameter("Elements", "E", "Each element coloured by utilisation (empty while Collapse is on)", GH_ParamAccess.list);
            p.AddMeshParameter("Pieces", "P", "The falling building at the Scrub time (only while Collapse is on)", GH_ParamAccess.list);
            p.AddNumberParameter("Util %", "U", "Utilisation of each element, % of capacity (0 for removed ones)", GH_ParamAccess.list);
            p.AddTextParameter("Kind", "K", "What each element was recognised as: column, wall, slab, beam or block", GH_ParamAccess.list);
            p.AddTextParameter("Info", "I", "One line per element: size, utilisation, check, and when it fails", GH_ParamAccess.list);
            p.AddTextParameter("Verdict", "V", "Does it stand? What fails, in which order", GH_ParamAccess.item);
        }

        protected override void BeforeSolveInstance()
        {
            _labels.Clear();
            _ghosts.Clear();
            base.BeforeSolveInstance();
        }

        protected override void SolveInstance(IGH_DataAccess da)
        {
            List<IGH_GeometricGoo> goos = new List<IGH_GeometricGoo>();
            List<int> remove = new List<int>();
            double load = 3.0, rebar = 0.5, scrub = 1.0;
            string concrete = "C30/37";
            bool collapse = false, labels = true, play = false, openInBlender = false, live = false;
            int detail = BuildingCollapse.DefaultMaxPieces;
            if (!da.GetDataList(0, goos))
                return;
            da.GetDataList(1, remove);
            da.GetData(2, ref load);
            da.GetData(3, ref concrete);
            da.GetData(4, ref rebar);
            da.GetData(5, ref collapse);
            da.GetData(6, ref scrub);
            da.GetData(7, ref labels);
            da.GetData(8, ref detail);
            da.GetData(9, ref play);
            da.GetData(10, ref openInBlender);
            da.GetData(11, ref live);
            if (!live && _liveKey != null)
            {
                LiveLink.Remove(LiveId);
                _liveKey = null;
                _livePlaying = false;
            }
            if (!play)
                _clock.Reset();
            detail = Math.Max(30, Math.Min(2000, detail));

            // Everything is analysed in metres; Rhino units are converted both ways.
            double scale = UnitScale();
            Transform toDoc = Transform.Scale(Point3d.Origin, 1.0 / scale);

            BuildingModel model = new BuildingModel();
            List<Mesh> meshes = new List<Mesh>();
            int open = 0;
            for (int i = 0; i < goos.Count; i++)
            {
                bool closed;
                double volume;
                Mesh mesh = ToMesh(goos[i], scale, out closed, out volume);
                if (mesh == null || mesh.Vertices.Count < 4)
                {
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Error, string.Format(
                        "Element {0} is not a solid (Brep, box, extrusion or mesh).", i));
                    return;
                }
                if (!closed)
                    open++;
                Element e = OrientedBox(mesh);
                e.Id = i;
                double box = e.Lx * e.Ly * e.Height;
                e.Fill = closed && volume > 0 && box > 0 ? Math.Max(0.05, Math.Min(1.0, volume / box)) : 1.0;
                model.Elements.Add(e);
                meshes.Add(mesh);
            }
            if (open > 0)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, string.Format(
                    "{0} element(s) are not closed solids: their bounding boxes are used.", open));
            foreach (int r in remove)
            {
                if (r < 0)
                    continue;           // -1 on a slider = remove nothing
                if (r < model.Elements.Count)
                    model.Removed.Add(r);
                else
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, string.Format("There is no element {0} to remove.", r));
            }
            model.ImposedLoad = load;
            model.SlabRebarPercent = rebar;

            BuildingResult result;
            try
            {
                if (load < 0)
                    throw new StructureException("The load cannot be negative.");
                if (rebar <= 0)
                    throw new StructureException("Rebar must be above 0 %.");
                model.Concrete = Concrete.Parse(concrete);
                result = BuildingAnalysis.Analyse(model);
            }
            catch (StructureException ex)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, ex.Message);
                da.SetData(5, ex.Message);
                return;
            }

            AddRuntimeMessage(result.Collapses ? GH_RuntimeMessageLevel.Warning : GH_RuntimeMessageLevel.Remark,
                              result.Verdict.Split('\n')[0]);
            da.SetDataList(2, result.Elements.Select(er => er.Removed ? 0.0 : Math.Round(er.Util * 100.0, 1)));
            da.SetDataList(3, model.Elements.Select(e => e.KindName));
            da.SetDataList(4, result.Elements.Select(er => BuildingAnalysis.Info(er)));

            for (int i = 0; i < model.Elements.Count; i++)
            {
                if (result.Elements[i].Removed)
                    _ghosts.Add(Transformed(meshes[i].DuplicateMesh(), toDoc));
                else if (labels && !collapse)
                    _labels.Add(Label(model.Elements[i], toDoc));
            }

            if ((openInBlender || play) && !collapse)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, "Switch Collapse on to play the collapse or open it in Blender.");
            if (openInBlender && collapse && !result.Collapses)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, "Nothing falls, so there is no collapse to open in Blender.");

            // Live Blender, building at rest (no collapse to show).
            if (live && (!collapse || !result.Collapses))
                {
                BuildingCollapse rest = BuildingCollapse.Build(model, result, detail);
                LiveUpdate(rest, rest.ToMessage(Samples), null, null, 0.0, false);
            }

            if (!collapse)
            {
                List<Mesh> coloured = new List<Mesh>();
                for (int i = 0; i < model.Elements.Count; i++)
                    if (!result.Elements[i].Removed)
                        coloured.Add(Transformed(Heatmesh(model.Elements[i], result.Elements[i], meshes[i]), toDoc));
                da.SetDataList(0, coloured);
                da.SetData(5, result.Verdict);
                return;
            }

            // ---- Collapse ----
            if (!result.Collapses)
            {
                List<Mesh> standing = new List<Mesh>();
                for (int i = 0; i < model.Elements.Count; i++)
                    if (!result.Elements[i].Removed)
                        standing.Add(Transformed(Heatmesh(model.Elements[i], result.Elements[i], meshes[i]), toDoc));
                da.SetDataList(1, standing);
                da.SetData(5, "Nothing fails, so nothing falls: the building stands.\n\n" + result.Verdict);
                return;
            }

            BuildingCollapse plan = BuildingCollapse.Build(model, result, detail);
            JObject message = plan.ToMessage(Samples);
            List<Transform[]> frames;
            List<double> times;
            string error;
            SimulationCache.State state = _simulations.Get(message, out frames, out times, out error);
            if (state == SimulationCache.State.Failed)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, error);
                da.SetData(5, error + "\n\n" + result.Verdict);
                return;
            }

            string exportLine = openInBlender ? OpenInBlender(message) : null;

            List<Mesh> shapes = PieceMeshes(model, plan, meshes, SimulationCache.Hash(message.ToString(Formatting.None)));
            Transform[] motion = null;
            string status;
            if (state == SimulationCache.State.Ready)
            {
                double length = times[times.Count - 1];
                double time;
                if (play)
                {
                    // Real time, looping straight back to the start; redraw about 25 times a second.
                    if (!_clock.IsRunning)
                        _clock.Start();
                    time = length > 0 ? _clock.Elapsed.TotalSeconds % length : 0.0;
                    GH_Document doc = OnPingDocument();
                    if (doc != null)
                        doc.ScheduleSolution(40, d => ExpireSolution(false));
                }
                else
                    time = Math.Max(0.0, Math.Min(1.0, scrub)) * length;
                motion = MotionAt(frames, times, time);
                if (live)
                    LiveUpdate(plan, message, frames, times, time, play);
                status = string.Format("Collapse at t = {0:0.00} s of {1:0.0} s  ({2} pieces, {3} joints break on schedule)",
                                       time, plan.Seconds, plan.Pieces.Count, plan.FailingJoints);
            }
            else
            {
                status = string.Format("Simulating the collapse in Blender ({0} pieces)... Rhino stays usable; " +
                                       "the pieces move when it is ready.", plan.Pieces.Count);
                AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, "Simulating the collapse in the background...");
                if (live)
                    LiveUpdate(plan, message, null, null, 0.0, false);
            }

            List<Mesh> pieces = new List<Mesh>();
            for (int i = 0; i < shapes.Count; i++)
            {
                Mesh m = shapes[i].DuplicateMesh();
                if (motion != null)
                    m.Transform(motion[i]);
                m.Transform(toDoc);
                pieces.Add(m);
            }
            da.SetDataList(1, pieces);
            if (exportLine != null)
                status += "\n" + exportLine;
            da.SetData(5, status + "\n\n" + result.Verdict);
        }

        /// <summary>This component's building in the live Blender window (each component has its own).</summary>
        private string LiveId
        {
            get { return InstanceGuid.ToString("N"); }
        }

        public override void RemovedFromDocument(GH_Document document)
        {
            if (_liveKey != null)
                LiveLink.Remove(LiveId);
            _liveKey = null;
            _livePlaying = false;
            base.RemovedFromDocument(document);
        }

        /// <summary>
        /// Every piece's motion at a time (seconds), blended between the two nearest simulated
        /// samples, so playback is smooth however few samples there are.
        /// </summary>
        private static Transform[] MotionAt(List<Transform[]> frames, List<double> times, double time)
        {
            int k = 0;
            while (k + 1 < times.Count && times[k + 1] <= time)
                k++;
            if (k + 1 >= frames.Count || times[k + 1] <= times[k])
                return frames[Math.Min(k, frames.Count - 1)];
            double f = (time - times[k]) / (times[k + 1] - times[k]);
            if (f < 1e-4)
                return frames[k];
            Transform[] a = frames[k], b = frames[k + 1];
            Transform[] motion = new Transform[a.Length];
            for (int i = 0; i < a.Length; i++)
            {
                Transform m = Transform.Identity;
                for (int r = 0; r < 3; r++)
                    for (int c = 0; c < 4; c++)
                        m[r, c] = a[i][r, c] + f * (b[i][r, c] - a[i][r, c]);
                motion[i] = m;
            }
            return motion;
        }

        /// <summary>
        /// Mirrors the pieces (and the collapse motion, once simulated) in the live Blender
        /// window. The scene is sent only when it changes. While Play is on, Blender plays the
        /// collapse by itself (smooth, real time); otherwise the Scrub time is sent on every solution.
        /// </summary>
        private void LiveUpdate(BuildingCollapse plan, JObject msg, List<Transform[]> frames, List<double> times,
                                double time, bool play)
        {
            bool moving = frames != null;
            string key = SimulationCache.Hash(msg["pieces"].ToString(Formatting.None)) + (moving ? "|collapse" : "|rest");
            if (key != _liveKey)
            {
                JObject scene = new JObject();
                scene["pieces"] = msg["pieces"];
                scene["floor"] = msg["floor"];
                if (moving)
                {
                    JArray rows = new JArray();
                    foreach (Transform[] frame in frames)
                    {
                        JArray row = new JArray();
                        foreach (Transform t in frame)
                            for (int r = 0; r < 3; r++)
                                for (int c = 0; c < 4; c++)
                                    row.Add(Math.Round(t[r, c], 5));
                        rows.Add(row);
                    }
                    scene["frames"] = rows;
                    scene["times"] = new JArray(times);
                }
                LiveLink.SendScene(LiveId, scene);
                _liveKey = key;
            }
            bool playing = moving && play;
            if (playing != _livePlaying)
            {
                LiveLink.SendPlay(LiveId, playing);
                _livePlaying = playing;
            }
            if (moving && !playing)
                LiveLink.SendFrame(LiveId, time);
            string status = LiveLink.Status;
            AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, status.Length > 0 ? status : "Sending to the live Blender window...");
        }

        /// <summary>Saves and opens this collapse in Blender, once per result. Returns a status line.</summary>
        private string OpenInBlender(JObject message)
        {
            string key = SimulationCache.Hash(message.ToString(Formatting.None));
            lock (_exportLock)
            {
                if (key != _exportKey && !_exporting)
                {
                    _exporting = true;
                    _exportFailed = false;
                    _exportKey = key;
                    _exportStatus = "Saving the collapse for Blender (it opens by itself when ready)...";
                    BlenderExport.Open(message, (text, ok) =>
                    {
                        lock (_exportLock)
                        {
                            _exportStatus = text;
                            _exportFailed = !ok;
                            _exporting = false;
                        }
                        RhinoApp.InvokeOnUiThread(new Action(Refresh));
                    });
                }
                AddRuntimeMessage(_exportFailed ? GH_RuntimeMessageLevel.Error : GH_RuntimeMessageLevel.Remark, _exportStatus);
                return _exportStatus;
            }
        }

        /// <summary>UI thread: re-run this component so it picks up the finished simulation.</summary>
        private void Refresh()
        {
            GH_Document doc = OnPingDocument();
            if (doc != null)
                doc.ScheduleSolution(10, d => ExpireSolution(false));
        }

        // ------------------------------------------------------------ viewport

        public override void DrawViewportWires(IGH_PreviewArgs args)
        {
            base.DrawViewportWires(args);
            if (Hidden || Locked)
                return;
            foreach (Mesh g in _ghosts)
                args.Display.DrawMeshWires(g, Color.FromArgb(150, 150, 150));
            foreach (TextDot dot in _labels)
                args.Display.DrawDot(dot.Point, dot.Text, Color.FromArgb(30, 30, 30), Color.White);
        }

        public override BoundingBox ClippingBox
        {
            get
            {
                BoundingBox box = base.ClippingBox;
                foreach (Mesh g in _ghosts)
                    box.Union(g.GetBoundingBox(false));
                return box;
            }
        }

        private static TextDot Label(Element e, Transform toDoc)
        {
            Point2 c = e.ToWorld((e.X0 + e.X1) / 2, (e.Y0 + e.Y1) / 2);
            Point3d p = new Point3d(c.X, c.Y, e.IsPost ? (e.Z0 + e.Z1) / 2 : e.Z1);
            p.Transform(toDoc);
            return new TextDot(e.Id.ToString(), p);
        }

        // ------------------------------------------------------------ geometry in

        private static double UnitScale()
        {
            RhinoDoc doc = RhinoDoc.ActiveDoc;
            return doc == null ? 1.0 : RhinoMath.UnitScale(doc.ModelUnitSystem, UnitSystem.Meters);
        }

        /// <summary>Any solid as a mesh in metres, whether it is closed, and its volume (m³).</summary>
        private static Mesh ToMesh(IGH_GeometricGoo goo, double scale, out bool closed, out double volume)
        {
            closed = false;
            volume = 0;
            if (goo == null)
                return null;
            Brep brep = null;
            Mesh mesh = null;
            GH_Box ghBox = goo as GH_Box;
            if (ghBox != null)
                brep = ghBox.Value.ToBrep();
            else
            {
                GeometryBase g = GH_Convert.ToGeometryBase(goo);
                if (g is Brep) brep = (Brep)g;
                else if (g is Extrusion) brep = ((Extrusion)g).ToBrep();
                else if (g is Surface) brep = ((Surface)g).ToBrep();
                else if (g is Mesh) mesh = ((Mesh)g).DuplicateMesh();
                else if (g is SubD) brep = ((SubD)g).ToBrep(SubDToBrepOptions.Default);
            }

            Transform toMetres = Transform.Scale(Point3d.Origin, scale);
            if (brep != null)
            {
                brep = brep.DuplicateBrep();
                brep.Transform(toMetres);
                closed = brep.IsSolid;
                if (closed)
                    volume = Math.Abs(brep.GetVolume());
                MeshingParameters mp = new MeshingParameters();
                mp.SimplePlanes = false;
                mp.MaximumEdgeLength = 0.5;     // fine enough for a smooth heatmap
                mp.MinimumEdgeLength = 0.0001;
                mp.GridAspectRatio = 6;
                Mesh[] parts = Mesh.CreateFromBrep(brep, mp);
                if (parts == null || parts.Length == 0)
                    return null;
                mesh = new Mesh();
                foreach (Mesh part in parts)
                    mesh.Append(part);
            }
            else if (mesh != null)
            {
                mesh.Transform(toMetres);
                closed = mesh.IsClosed;
                if (closed)
                    volume = Math.Abs(mesh.Volume());
            }
            else
            {
                return null;
            }
            mesh.Normals.ComputeNormals();
            return mesh;
        }

        /// <summary>
        /// The smallest box around the mesh that stands upright (gravity stays vertical):
        /// try every turn about the vertical axis, keep the smallest plan area.
        /// </summary>
        private static Element OrientedBox(Mesh mesh)
        {
            Point3d[] pts = mesh.Vertices.ToPoint3dArray();
            Func<double, double> area = a =>
            {
                double c = Math.Cos(a), s = Math.Sin(a);
                double x0 = double.MaxValue, x1 = double.MinValue, y0 = double.MaxValue, y1 = double.MinValue;
                foreach (Point3d p in pts)
                {
                    double x = p.X * c + p.Y * s, y = -p.X * s + p.Y * c;
                    x0 = Math.Min(x0, x); x1 = Math.Max(x1, x);
                    y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
                }
                return (x1 - x0) * (y1 - y0);
            };
            double best = 0, bestArea = area(0) * (1 - 1e-9);   // prefer the world axes on ties
            for (int deg = 1; deg < 90; deg++)
            {
                double a = deg * Math.PI / 180.0, v = area(a);
                if (v < bestArea) { bestArea = v; best = a; }
            }
            double centre = best;
            for (int k = -20; k <= 20; k++)
            {
                double a = centre + k * 0.05 * Math.PI / 180.0, v = area(a);
                if (v < bestArea) { bestArea = v; best = a; }
            }

            Element e = new Element();
            e.Angle = best;
            e.X0 = e.Y0 = e.Z0 = double.MaxValue;
            e.X1 = e.Y1 = e.Z1 = double.MinValue;
            foreach (Point3d p in pts)
            {
                Point2 l = e.ToLocal(new Point2(p.X, p.Y));
                e.X0 = Math.Min(e.X0, l.X); e.X1 = Math.Max(e.X1, l.X);
                e.Y0 = Math.Min(e.Y0, l.Y); e.Y1 = Math.Max(e.Y1, l.Y);
                e.Z0 = Math.Min(e.Z0, p.Z); e.Z1 = Math.Max(e.Z1, p.Z);
            }
            return e;
        }

        // ------------------------------------------------------------ geometry out

        private static Transform Rotation(Element e)
        {
            return Transform.Rotation(e.Angle, Vector3d.ZAxis, Point3d.Origin);
        }

        /// <summary>The element coloured by its utilisation: a grid box for box-like slabs, else its own mesh.</summary>
        private static Mesh Heatmesh(Element e, ElementResult er, Mesh source)
        {
            if (er.Field == null)
            {
                Mesh plain = e.Fill >= BoxLike ? LocalBox(e.X0, e.X1, e.Y0, e.Y1, e.Z0, e.Z1, Rotation(e)) : source.DuplicateMesh();
                plain.VertexColors.CreateMonotoneMesh(Heatmap.Of(er.Util));
                return plain;
            }
            if (e.Fill >= BoxLike)
                return GridBox(e, er.Field);
            Mesh m = source.DuplicateMesh();
            m.VertexColors.Clear();
            foreach (Point3f v in m.Vertices)
            {
                Point2 l = e.ToLocal(new Point2(v.X, v.Y));
                m.VertexColors.Add(Heatmap.Of(BuildingCollapse.FieldAt(er.Field, e, l.X, l.Y)));
            }
            return m;
        }

        /// <summary>Plate as a box whose top and underside follow the utilisation grid.</summary>
        private static Mesh GridBox(Element e, SlabResult r)
        {
            Mesh mesh = new Mesh();
            int nx = r.Nx + 1, ny = r.Ny + 1, layer = nx * ny;
            foreach (double z in new[] { e.Z1, e.Z0 })
                for (int j = 0; j < ny; j++)
                    for (int i = 0; i < nx; i++)
                    {
                        mesh.Vertices.Add(e.X0 + r.Xs[i], e.Y0 + r.Ys[j], z);
                        mesh.VertexColors.Add(Heatmap.Of(r.Util[r.Node(i, j)]));
                    }
            for (int j = 0; j < r.Ny; j++)
                for (int i = 0; i < r.Nx; i++)
                {
                    int a = j * nx + i, b = a + 1, c = a + 1 + nx, d = a + nx;
                    mesh.Faces.AddFace(a, b, c, d);
                    mesh.Faces.AddFace(layer + a, layer + d, layer + c, layer + b);
                }
            for (int i = 0; i < r.Nx; i++)
            {
                Side(mesh, i, i + 1, layer);
                Side(mesh, r.Ny * nx + i + 1, r.Ny * nx + i, layer);
            }
            for (int j = 0; j < r.Ny; j++)
            {
                Side(mesh, (j + 1) * nx, j * nx, layer);
                Side(mesh, j * nx + r.Nx, (j + 1) * nx + r.Nx, layer);
            }
            mesh.Transform(Rotation(e));
            mesh.Normals.ComputeNormals();
            return mesh;
        }

        private static void Side(Mesh mesh, int topA, int topB, int layer)
        {
            mesh.Faces.AddFace(topA, layer + topA, layer + topB, topB);
        }

        private static Mesh LocalBox(double x0, double x1, double y0, double y1, double z0, double z1, Transform rotation)
        {
            Mesh mesh = Mesh.CreateFromBox(new BoundingBox(x0, y0, z0, x1, y1, z1), 1, 1, 1);
            mesh.Transform(rotation);
            return mesh;
        }

        /// <summary>
        /// One display mesh per collapse piece, in metres, at rest. Box-like elements give
        /// boxes; other solids are cut by each piece's box (mesh boolean), so a curved
        /// wall still looks curved as it breaks. Cached for the current plan.
        /// </summary>
        private List<Mesh> PieceMeshes(BuildingModel model, BuildingCollapse plan, List<Mesh> meshes, string key)
        {
            if (key == _piecesKey && _pieceMeshes != null)
                return _pieceMeshes;
            List<Mesh> shapes = new List<Mesh>();
            foreach (BuildingCollapse.Piece p in plan.Pieces)
            {
                Element e = model.Elements[p.Element];
                Mesh box = LocalBox(p.X0, p.X1, p.Y0, p.Y1, p.Z0, p.Z1, Rotation(e));
                Mesh shape = box;
                if (e.Fill < BoxLike)
                {
                    Mesh[] cut = null;
                    try
                    {
                        cut = Mesh.CreateBooleanIntersection(new[] { meshes[p.Element] }, new[] { box });
                    }
                    catch (Exception)
                    {
                        cut = null;
                    }
                    if (cut != null && cut.Length > 0)
                    {
                        shape = new Mesh();
                        foreach (Mesh c in cut)
                            shape.Append(c);
                    }
                }
                shape.VertexColors.CreateMonotoneMesh(Heatmap.Of(p.Util));
                shape.Normals.ComputeNormals();
                shapes.Add(shape);
            }
            _piecesKey = key;
            _pieceMeshes = shapes;
            return shapes;
        }

        private static Mesh Transformed(Mesh mesh, Transform xform)
        {
            mesh.Transform(xform);
            return mesh;
        }
    }
}
