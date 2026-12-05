using System;
using System.Collections.Generic;
using System.Drawing;
using Breakpoint.Building;
using Breakpoint.Structure;
using Breakpoint.Util;
using Grasshopper.Kernel;
using Rhino;
using Rhino.Geometry;

namespace Breakpoint.Components
{
    /// <summary>
    /// A parametric flat-slab frame, one solid per element, ready for Breakpoint Building.
    /// So a whole building can be designed and tested without modelling anything in Rhino.
    /// </summary>
    public class FrameComponent : GH_Component
    {
        public FrameComponent()
            : base("Breakpoint Frame", "Frame",
                   "A parametric concrete building (columns, core walls, flat slabs), one solid per element. " +
                   "Connect it to Breakpoint Building.",
                   "Breakpoint", "Structure")
        {
        }

        public override Guid ComponentGuid
        {
            get { return new Guid("b7c41e93-2f6a-4d58-9e07-3a8d5c1f6e24"); }
        }

        public override GH_Exposure Exposure
        {
            get { return GH_Exposure.secondary; }
        }

        protected override Bitmap Icon
        {
            get { return Icons.Frame(); }
        }

        protected override void RegisterInputParams(GH_InputParamManager p)
        {
            p.AddIntegerParameter("Bays X", "Bx", "Number of bays along X", GH_ParamAccess.item, 3);
            p.AddIntegerParameter("Bays Y", "By", "Number of bays along Y", GH_ParamAccess.item, 2);
            p.AddNumberParameter("Span X", "Sx", "Column spacing along X, metres", GH_ParamAccess.item, 6.0);
            p.AddNumberParameter("Span Y", "Sy", "Column spacing along Y, metres", GH_ParamAccess.item, 6.0);
            p.AddIntegerParameter("Storeys", "N", "Number of storeys", GH_ParamAccess.item, 4);
            p.AddNumberParameter("Storey height", "H", "Floor to floor height, metres", GH_ParamAccess.item, 3.2);
            p.AddNumberParameter("Column", "C", "Square column width, metres", GH_ParamAccess.item, 0.45);
            p.AddNumberParameter("Slab", "T", "Slab thickness, metres", GH_ParamAccess.item, 0.30);
            p.AddBooleanParameter("Core", "W", "Two core walls at the east end (they stiffen the building)", GH_ParamAccess.item, true);
        }

        protected override void RegisterOutputParams(GH_OutputParamManager p)
        {
            p.AddBrepParameter("Building", "B", "One solid per element, storey by storey: columns, core walls, slab", GH_ParamAccess.list);
            p.AddTextParameter("Info", "I", "How many elements, and which numbers are the ground floor columns", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess da)
        {
            FrameSpec s = new FrameSpec();
            da.GetData(0, ref s.BaysX);
            da.GetData(1, ref s.BaysY);
            da.GetData(2, ref s.SpanX);
            da.GetData(3, ref s.SpanY);
            da.GetData(4, ref s.Storeys);
            da.GetData(5, ref s.StoreyHeight);
            da.GetData(6, ref s.Column);
            da.GetData(7, ref s.Slab);
            da.GetData(8, ref s.Core);

            List<double[]> boxes;
            try
            {
                boxes = FrameGenerator.Boxes(s);
            }
            catch (StructureException ex)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, ex.Message);
                return;
            }

            // Generated in metres, delivered in the document's units.
            RhinoDoc doc = RhinoDoc.ActiveDoc;
            double k = doc == null ? 1.0 : RhinoMath.UnitScale(UnitSystem.Meters, doc.ModelUnitSystem);
            List<Brep> breps = new List<Brep>();
            foreach (double[] b in boxes)
                breps.Add(Brep.CreateFromBox(new BoundingBox(b[0] * k, b[2] * k, b[4] * k, b[1] * k, b[3] * k, b[5] * k)));
            da.SetDataList(0, breps);
            da.SetData(1, FrameGenerator.Describe(s));
        }
    }
}
