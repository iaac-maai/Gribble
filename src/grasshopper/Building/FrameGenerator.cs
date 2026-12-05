using System;
using System.Collections.Generic;
using Breakpoint.Structure;

namespace Breakpoint.Building
{
    /// <summary>Parameters of a flat-slab concrete frame, in metres.</summary>
    public class FrameSpec
    {
        public int BaysX = 3, BaysY = 2, Storeys = 4;
        public double SpanX = 6.0, SpanY = 6.0;
        public double StoreyHeight = 3.2;
        public double Column = 0.45;        // square column width
        public double Slab = 0.30;          // slab thickness
        public double Wall = 0.25;          // core wall thickness
        public bool Core = true;            // two core walls at the east end instead of two columns
    }

    /// <summary>
    /// Generates a building as boxes, one per element, storey by storey: the columns
    /// row by row, then the core walls, then the slab. So element numbers are
    /// predictable: the ground floor columns come first.
    /// </summary>
    public static class FrameGenerator
    {
        /// <summary>Boxes as {x0, x1, y0, y1, z0, z1} in metres.</summary>
        public static List<double[]> Boxes(FrameSpec s)
        {
            Validate(s);
            List<double[]> boxes = new List<double[]>();
            double c = s.Column, w = s.Wall;
            for (int st = 0; st < s.Storeys; st++)
            {
                double z = st * s.StoreyHeight, top = z + s.StoreyHeight - s.Slab;
                for (int j = 0; j <= s.BaysY; j++)
                    for (int i = 0; i <= s.BaysX; i++)
                    {
                        if (s.Core && i == s.BaysX && j <= 1)
                            continue;       // the core walls stand here
                        double x = i * s.SpanX, y = j * s.SpanY;
                        boxes.Add(new[] { x - c / 2, x + c / 2, y - c / 2, y + c / 2, z, top });
                    }
                if (s.Core)
                {
                    double x = s.BaysX * s.SpanX;
                    boxes.Add(new[] { x - w / 2, x + w / 2, -c / 2, s.SpanY + w / 2, z, top });
                    boxes.Add(new[] { x - s.SpanX / 2, x - w / 2, s.SpanY - w / 2, s.SpanY + w / 2, z, top });
                }
                boxes.Add(new[] { -c / 2, s.BaysX * s.SpanX + c / 2, -c / 2, s.BaysY * s.SpanY + c / 2, top, top + s.Slab });
            }
            return boxes;
        }

        /// <summary>The same building as an analysis model (for tests).</summary>
        public static BuildingModel Model(FrameSpec s)
        {
            BuildingModel m = new BuildingModel();
            foreach (double[] b in Boxes(s))
            {
                Element e = new Element();
                e.Id = m.Elements.Count;
                e.X0 = b[0]; e.X1 = b[1]; e.Y0 = b[2]; e.Y1 = b[3]; e.Z0 = b[4]; e.Z1 = b[5];
                m.Elements.Add(e);
            }
            return m;
        }

        /// <summary>Elements per storey, and which numbers are the ground floor columns.</summary>
        public static string Describe(FrameSpec s)
        {
            int columns = (s.BaysX + 1) * (s.BaysY + 1) - (s.Core ? Math.Min(2, s.BaysY + 1) : 0);
            int perStorey = columns + (s.Core ? 2 : 0) + 1;
            return string.Format(
                "{0} storeys x {1} elements = {2} elements.\n" +
                "Each storey: {3} columns, {4}1 slab.\n" +
                "Ground floor columns: #0 to #{5}. Floor k starts at #{1}*k.",
                s.Storeys, perStorey, perStorey * s.Storeys, columns,
                s.Core ? "2 core walls, " : "", columns - 1);
        }

        private static void Validate(FrameSpec s)
        {
            if (s.BaysX < 1 || s.BaysY < 1 || s.BaysX > 20 || s.BaysY > 20)
                throw new StructureException("Bays must be between 1 and 20 in each direction.");
            if (s.Storeys < 1 || s.Storeys > 40)
                throw new StructureException("Storeys must be between 1 and 40.");
            if (s.SpanX < 2 || s.SpanY < 2 || s.SpanX > 20 || s.SpanY > 20)
                throw new StructureException("Spans must be between 2 and 20 m.");
            if (s.Column < 0.1 || s.Column > Math.Min(s.SpanX, s.SpanY) / 2)
                throw new StructureException("Column size must be at least 0.1 m and at most half a span.");
            if (s.Slab < 0.08 || s.Slab > s.StoreyHeight / 3)
                throw new StructureException("Slab thickness must be at least 0.08 m and at most a third of the storey height.");
            if (s.StoreyHeight < 2 || s.StoreyHeight > 10)
                throw new StructureException("Storey height must be between 2 and 10 m.");
        }
    }
}
