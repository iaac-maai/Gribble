using System;
using System.Collections.Generic;
using Breakpoint.Structure;

namespace Breakpoint.Building
{
    public enum ElementKind
    {
        Slab,
        Beam,
        Block,
        Column,
        Wall
    }

    /// <summary>
    /// One piece of the building, reduced to an oriented box: a local frame turned
    /// by Angle about the vertical axis (through the world origin), and extents in
    /// that frame. All values in metres; z is world z. Fill is the share of the box
    /// that is actually solid (an L-shaped wall fills less than its box).
    /// </summary>
    public class Element
    {
        public int Id;                  // index in the input list
        public double Angle;            // radians
        public double X0, X1, Y0, Y1, Z0, Z1;
        public double Fill = 1.0;
        public ElementKind Kind;

        public double Lx { get { return X1 - X0; } }
        public double Ly { get { return Y1 - Y0; } }
        public double Height { get { return Z1 - Z0; } }
        public double Volume { get { return Lx * Ly * Height * Fill; } }

        /// <summary>Posts carry load axially (columns, walls); plates span (slabs, beams, blocks).</summary>
        public bool IsPost
        {
            get { return Kind == ElementKind.Column || Kind == ElementKind.Wall; }
        }

        public string KindName
        {
            get { return Kind.ToString().ToLowerInvariant(); }
        }

        public string Name
        {
            get { return "#" + Id + " " + KindName; }
        }

        /// <summary>
        /// Recognise what the element is from its proportions. Tall compared with its
        /// thickness, and not much longer than tall: a post (a column if roughly square
        /// in plan, else a wall). Otherwise it spans: slab, beam or block. The thickness
        /// is the box width times Fill, so a curved wall (a fat box, mostly empty) is
        /// still recognised as a thin wall.
        /// </summary>
        public void Classify()
        {
            double small = Math.Min(Lx, Ly) * Math.Min(1.0, Fill), large = Math.Max(Lx, Ly), h = Height;
            if (h >= 1.5 * small && h >= 0.25 * large)
                Kind = large <= 3.0 * small ? ElementKind.Column : ElementKind.Wall;
            else if (h <= 0.6 && small >= 1.0)
                Kind = ElementKind.Slab;
            else if (small < 1.0 && large >= 3.0 * small)
                Kind = ElementKind.Beam;
            else if (h <= 0.6)
                Kind = ElementKind.Slab;
            else
                Kind = ElementKind.Block;
        }

        public Point2 ToWorld(double x, double y)
        {
            double c = Math.Cos(Angle), s = Math.Sin(Angle);
            return new Point2(x * c - y * s, x * s + y * c);
        }

        public Point2 ToLocal(Point2 p)
        {
            double c = Math.Cos(Angle), s = Math.Sin(Angle);
            return new Point2(p.X * c + p.Y * s, -p.X * s + p.Y * c);
        }

        /// <summary>Plan outline (world, counter-clockwise), grown by `grow` on every side.</summary>
        public List<Point2> Footprint(double grow)
        {
            return Rectangle(X0 - grow, X1 + grow, Y0 - grow, Y1 + grow);
        }

        public List<Point2> Rectangle(double x0, double x1, double y0, double y1)
        {
            return new List<Point2> { ToWorld(x0, y0), ToWorld(x1, y0), ToWorld(x1, y1), ToWorld(x0, y1) };
        }
    }

    /// <summary>Two elements touching. When Supports is true, Lower carries Upper.</summary>
    public class Contact
    {
        public int Lower, Upper;        // indices into the element list
        public bool Supports;
        public List<Point2> Region;     // plan area where they touch (world), never empty
        public double Area;             // m², at least a small positive value
        public double Z;                // level of the contact

        /// <summary>Design force (kN) this contact passed down in the first analysis.</summary>
        public double Force;
    }

    /// <summary>Convex polygon helpers in plan.</summary>
    public static class Plan
    {
        /// <summary>Intersection of two convex counter-clockwise polygons (Sutherland-Hodgman).</summary>
        public static List<Point2> Clip(List<Point2> subject, List<Point2> clip)
        {
            List<Point2> output = new List<Point2>(subject);
            for (int e = 0; e < clip.Count && output.Count > 0; e++)
            {
                Point2 a = clip[e], b = clip[(e + 1) % clip.Count];
                List<Point2> input = output;
                output = new List<Point2>();
                for (int i = 0; i < input.Count; i++)
                {
                    Point2 p = input[i], q = input[(i + 1) % input.Count];
                    double sp = Side(a, b, p), sq = Side(a, b, q);
                    if (sp >= 0)
                        output.Add(p);
                    if ((sp >= 0) != (sq >= 0))
                    {
                        double f = sp / (sp - sq);
                        output.Add(new Point2(p.X + f * (q.X - p.X), p.Y + f * (q.Y - p.Y)));
                    }
                }
            }
            return output;
        }

        private static double Side(Point2 a, Point2 b, Point2 p)
        {
            return (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
        }

        public static double Area(List<Point2> poly)
        {
            double s = 0;
            for (int i = 0; i < poly.Count; i++)
            {
                Point2 p = poly[i], q = poly[(i + 1) % poly.Count];
                s += p.X * q.Y - q.X * p.Y;
            }
            return Math.Abs(s) / 2.0;
        }

        public static Point2 Centroid(List<Point2> poly)
        {
            double x = 0, y = 0;
            foreach (Point2 p in poly)
            {
                x += p.X;
                y += p.Y;
            }
            return new Point2(x / poly.Count, y / poly.Count);
        }

        public static bool Inside(List<Point2> poly, Point2 p)
        {
            for (int i = 0; i < poly.Count; i++)
                if (Side(poly[i], poly[(i + 1) % poly.Count], p) < -1e-9)
                    return false;
            return true;
        }

        /// <summary>
        /// Points spread over a contact region, about `spacing` apart, in the frame of
        /// element `frame` (so a wall's contact gives a row of points along the wall).
        /// Always at least the centroid.
        /// </summary>
        public static List<Point2> Sample(List<Point2> region, Element frame, double spacing)
        {
            double x0 = double.MaxValue, x1 = double.MinValue, y0 = double.MaxValue, y1 = double.MinValue;
            foreach (Point2 p in region)
            {
                Point2 l = frame.ToLocal(p);
                x0 = Math.Min(x0, l.X);
                x1 = Math.Max(x1, l.X);
                y0 = Math.Min(y0, l.Y);
                y1 = Math.Max(y1, l.Y);
            }
            int nx = Math.Max(1, (int)Math.Round((x1 - x0) / spacing));
            int ny = Math.Max(1, (int)Math.Round((y1 - y0) / spacing));
            List<Point2> points = new List<Point2>();
            for (int j = 0; j < ny; j++)
                for (int i = 0; i < nx; i++)
                {
                    Point2 w = frame.ToWorld(x0 + (i + 0.5) * (x1 - x0) / nx, y0 + (j + 0.5) * (y1 - y0) / ny);
                    if (Inside(region, w))
                        points.Add(w);
                }
            if (points.Count == 0)
                points.Add(Centroid(region));
            return points;
        }
    }
}
