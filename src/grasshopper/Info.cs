using System;
using System.Drawing;
using Grasshopper;
using Grasshopper.Kernel;

namespace Breakpoint
{
    public class BreakpointInfo : GH_AssemblyInfo
    {
        public override string Name { get { return "Breakpoint"; } }
        public override string Description
        {
            get { return "Structural heatmap and failure visualisation for slabs on columns."; }
        }
        public override Guid Id { get { return new Guid("3c9e5a71-8d24-4b6f-a1c3-5e7f90b2d418"); } }
        public override string AuthorName { get { return "Jerome Eid, Soumyajyotti Datta (IAAC)"; } }
        public override string AuthorContact { get { return ""; } }
        public override string Version { get { return "0.1.0"; } }
    }

    /// <summary>Sets up the Breakpoint tab when Grasshopper loads.</summary>
    public class BreakpointLoader : GH_AssemblyPriority
    {
        public override GH_LoadingInstruction PriorityLoad()
        {
            Instances.ComponentServer.AddCategorySymbolName("Breakpoint", 'B');
            return GH_LoadingInstruction.Proceed;
        }
    }
}
