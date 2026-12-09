using System;
using System.Drawing;
using Grasshopper;
using Grasshopper.Kernel;

namespace Gribble
{
    public class GribbleInfo : GH_AssemblyInfo
    {
        public override string Name { get { return "Gribble"; } }
        public override string Description
        {
            get { return "Structural heatmap and failure visualisation for slabs on columns."; }
        }
        public override Guid Id { get { return new Guid("3c9e5a71-8d24-4b6f-a1c3-5e7f90b2d418"); } }
        public override string AuthorName { get { return "Jerome Eid, Soumyajyoti Datta (IAAC)"; } }
        public override string AuthorContact { get { return ""; } }
        public override string Version { get { return "0.1.0"; } }
        public override Bitmap Icon { get { return Util.Icons.Logo(24); } }
    }

    /// <summary>Sets up the Gribble tab when Grasshopper loads.</summary>
    public class GribbleLoader : GH_AssemblyPriority
    {
        public override GH_LoadingInstruction PriorityLoad()
        {
            Instances.ComponentServer.AddCategorySymbolName("Gribble", 'G');
            Instances.ComponentServer.AddCategoryIcon("Gribble", Util.Icons.Logo(16));
            return GH_LoadingInstruction.Proceed;
        }
    }
}
