using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Breakpoint.Structure
{
    /// <summary>Concrete strength class, Eurocode 2 (EN 1992-1-1, table 3.1).</summary>
    public class Concrete
    {
        public readonly string Name;
        public readonly double Fck;     // characteristic cylinder strength, MPa

        public Concrete(string name, double fck)
        {
            Name = name;
            Fck = fck;
        }

        /// <summary>Secant modulus of elasticity, MPa: 22 (fcm/10)^0.3 GPa with fcm = fck + 8.</summary>
        public double EcmMPa
        {
            get { return 22000.0 * Math.Pow((Fck + 8.0) / 10.0, 0.3); }
        }

        /// <summary>Design compressive strength, MPa: alpha_cc fck / gamma_c with alpha_cc = 0.85, gamma_c = 1.5.</summary>
        public double FcdMPa
        {
            get { return 0.85 * Fck / 1.5; }
        }

        public static Concrete Parse(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Trim().Length == 0)
                return new Concrete("C30/37", 30.0);
            Match m = Regex.Match(text, @"C\s*(\d+)", RegexOptions.IgnoreCase);
            if (!m.Success)
                throw new StructureException("Concrete class '" + text + "' not recognised. Use e.g. C25/30, C30/37 or C40/50.");
            double fck = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (fck < 12 || fck > 90)
                throw new StructureException("Concrete class '" + text + "' is outside C12 to C90.");
            return new Concrete(text.Trim().ToUpperInvariant(), fck);
        }
    }

    /// <summary>Reinforcing steel B500: fyd = 500 / 1.15 MPa.</summary>
    public static class Steel
    {
        public const double FydMPa = 500.0 / 1.15;
    }

    /// <summary>A problem with the input or the structure, worded for the user.</summary>
    public class StructureException : Exception
    {
        public StructureException(string message) : base(message) { }
    }
}
