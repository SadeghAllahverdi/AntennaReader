using System;
using System.Collections.Generic;
using System.Linq;

namespace AntennaReader.Models
{
    /// <summary>
    /// The two ways a polar plot maps radius to attenuation.
    /// </summary>
    public enum ScaleLaw
    {
        Field,    // radius ~ E/Emax: dB = -20 * log10(r / ROuter). Linear E/Emax grids and Kathrein dB grids.
        DbLinear, // equidistant dB rings: dB linear in r between the outer and the innermost ring
    }

    /// <summary>
    /// Radial scale of a polar plot: radius <-> attenuation in dB (positive = weaker signal).
    /// Port of engine/antenna_engine/scale.py, without the power law and the "usual dB step" hint.
    /// Radii are in any unit the caller uses: pixels, or 1.0 = outer ring for the manual canvas.
    /// </summary>
    public class RadialScale
    {
        #region Attributes
        public const double MaxDb = 60.0;          // deepest value DbFromRadius returns
        public ScaleLaw Law { get; private set; }
        public double ROuter { get; private set; } // Field: radius of 0 dB. DbLinear: radius of the outer ring
        public double RInner { get; private set; } // DbLinear only: radius of the innermost ring
        public double OuterDb { get; private set; } // DbLinear only: attenuation at ROuter
        public double InnerDb { get; private set; } // DbLinear only: attenuation at RInner
        #endregion

        #region Constructor
        /// <summary>
        /// checks the values once -> every other method can trust them
        /// </summary>
        public RadialScale(ScaleLaw law, double rOuter, double rInner = 0.0, double outerDb = 0.0, double innerDb = 0.0)
        {
            if (!(rOuter > 0) || double.IsInfinity(rOuter))
            {
                throw new ArgumentException($"outer radius must be positive, got {rOuter}");
            }
            if (law == ScaleLaw.DbLinear && (rInner < 0 || rInner >= rOuter || innerDb <= outerDb))
            {
                throw new ArgumentException("equidistant dB scale needs 0 <= inner radius < outer radius and inner dB > outer dB");
            }
            this.Law = law;
            this.ROuter = rOuter;
            this.RInner = rInner;
            this.OuterDb = outerDb;
            this.InnerDb = innerDb;
        }
        #endregion

        #region Helper Function (dB From Radius)
        /// <summary>
        /// attenuation in dB at a radius, capped at MaxDb
        /// </summary>
        public double DbFromRadius(double radius)
        {
            double db;
            if (this.Law == ScaleLaw.DbLinear)
            {
                db = this.OuterDb + (this.ROuter - radius) * DbPerUnit();
            }
            else
            {
                db = -20.0 * Math.Log10(Math.Max(radius, 0.0) / this.ROuter); // r = 0 -> +infinity -> capped
            }
            return Math.Min(db, MaxDb);
        }
        #endregion

        #region Helper Function (Radius From dB)
        /// <summary>
        /// radius for an attenuation in dB, never below 0
        /// </summary>
        public double RadiusFromDb(double db)
        {
            if (this.Law == ScaleLaw.DbLinear)
            {
                return Math.Max(this.ROuter - (db - this.OuterDb) / DbPerUnit(), 0.0);
            }
            return this.ROuter * Math.Pow(10.0, -db / 20.0);
        }
        #endregion

        #region Helper Function (dB Per Unit)
        /// <summary>
        /// slope of the equidistant dB grid, in dB per radius unit towards the centre
        /// </summary>
        private double DbPerUnit()
        {
            return (this.InnerDb - this.OuterDb) / (this.ROuter - this.RInner);
        }
        #endregion

        #region Helper Function (From Setting)
        /// <summary>
        /// manual mode (IsLogScale, lowerBound, upperBound) -> same numbers as the old DrawingCanvas helpers.
        /// equal-distance mode needs upperBound > lowerBound (SettingsWindow makes sure of it).
        /// </summary>
        public static RadialScale FromSetting(DrawingCanvasSetting setting, double rOuter)
        {
            if (setting.IsLogScale)
            {
                return new RadialScale(ScaleLaw.Field, rOuter);
            }
            return new RadialScale(ScaleLaw.DbLinear, rOuter, 0.0, setting.lowerBound, setting.upperBound);
        }
        #endregion

        #region Helper Function (From Ring Labels)
        /// <summary>
        /// scale from the detected ring radii and the two labels printed on the outermost and innermost ring.
        /// problems stays empty when labels and rings agree; the scale is returned anyway -> the user decides.
        /// </summary>
        public static RadialScale FromRingLabels(IReadOnlyList<double> ringRadii, double outerLabel, double innerLabel, List<string> problems)
        {
            // 1. rings outermost first, tolerance max(1 px, 0.4 % of the outer radius)
            List<double> rings = ringRadii.OrderByDescending(r => r).ToList();
            if (rings.Count == 0)
            {
                throw new ArgumentException("no ring radii given");
            }
            foreach (double r in rings)
            {
                if (!(r > 0) || double.IsInfinity(r))
                {
                    throw new ArgumentException("ring radii must be positive numbers");
                }
            }
            int count = rings.Count;
            double rOuter = rings[0];
            double rInner = rings[count - 1];
            double tolerance = Math.Max(1.0, 0.004 * rOuter);
            string hint = "; a ring may be missing or a label belongs to a different ring";

            // 2. dB labels: same sign (or outer 0), growing towards the centre -> 0 and -18, 0 and 30, -1 and -20 (0 dB ring cut off)
            if (outerLabel * innerLabel >= 0 && Math.Abs(innerLabel) > Math.Abs(outerLabel) && Math.Abs(innerLabel) > 1)
            {
                double outerDb = Math.Abs(outerLabel);
                double innerDb = Math.Abs(innerLabel);
                double depthDb = innerDb - outerDb; // between the outermost and the innermost detected ring
                if (count == 1)
                {
                    problems.Add("only one ring was found, so the scale could not be checked against the rings");
                    return new RadialScale(ScaleLaw.Field, rOuter);
                }
                double worstLinear = 0.0; // largest ring error if the rings are equidistant
                double worstLog = 0.0;    // largest ring error if the rings sit at rOuter * 10^(-dB/20)
                for (int i = 0; i < count; i++)
                {
                    double linearRadius = rOuter + (rInner - rOuter) * i / (count - 1);
                    double ringDb = (i == count - 1) ? depthDb : Math.Round(-20.0 * Math.Log10(rings[i] / rOuter));
                    double logRadius = rOuter * Math.Pow(10.0, -ringDb / 20.0);
                    worstLinear = Math.Max(worstLinear, Math.Abs(rings[i] - linearRadius));
                    worstLog = Math.Max(worstLog, Math.Abs(rings[i] - logRadius));
                }
                ScaleLaw law = (worstLinear <= worstLog) ? ScaleLaw.DbLinear : ScaleLaw.Field;
                double innerDbMeasured = -20.0 * Math.Log10(rInner / rOuter);
                if (Math.Min(worstLinear, worstLog) > tolerance)
                {
                    problems.Add($"the {count} rings do not fit the labels {outerLabel:g} and {innerLabel:g} (equidistant: " +
                                 $"{worstLinear:F1} px off, logarithmic: {worstLog:F1} px off, tolerance {tolerance:F1} px){hint}");
                }
                else if (law == ScaleLaw.Field && Math.Abs(innerDbMeasured - depthDb) > 0.5)
                {
                    problems.Add($"the innermost ring lies {innerDbMeasured:F1} dB below the outermost, the labels say {depthDb:g} dB{hint}");
                }
                if (law == ScaleLaw.DbLinear)
                {
                    return new RadialScale(ScaleLaw.DbLinear, rOuter, rInner, outerDb, innerDb);
                }
                // field law reads 0 dB at ROuter -> with an outer label other than 0 that radius lies outside the outer ring
                double rZero = rOuter * Math.Pow(10.0, outerDb / 20.0);
                if (outerDb != 0)
                {
                    problems.Add($"the outer ring is labelled {outerLabel:g} dB, not 0; 0 dB was placed at {rZero:F1} px");
                }
                return new RadialScale(ScaleLaw.Field, rZero);
            }

            // 3. fractions of the maximum (1 and 0.1) or percent (100 and 10): radius proportional to the value
            if (0 <= innerLabel && innerLabel < outerLabel && outerLabel <= 100)
            {
                double divisor = (outerLabel <= 1) ? 1.0 : 100.0;
                double fOuter = outerLabel / divisor;
                double fInner = innerLabel / divisor;
                if (count == 1)
                {
                    problems.Add("only one ring was found, so the scale could not be checked against the rings");
                }
                for (int i = 1; i < count; i++)
                {
                    double expected = rOuter * (fOuter + (fInner - fOuter) * i / (count - 1)) / fOuter;
                    if (Math.Abs(rings[i] - expected) > tolerance)
                    {
                        problems.Add($"ring {i + 1} (counted from outside) is at {rings[i]:F1} px, expected {expected:F1} px{hint}");
                        break;
                    }
                }
                if (Math.Abs(fOuter - 1.0) > 1e-9)
                {
                    problems.Add($"the outer ring is labelled {fOuter:g}, not 1; 0 dB was placed at {rOuter / fOuter:F1} px");
                }
                return new RadialScale(ScaleLaw.Field, rOuter / fOuter);
            }

            // 4. anything else: assume 0 dB at the outer ring, not checked against the rings
            problems.Add($"the labels {outerLabel:g} and {innerLabel:g} are neither E/Emax values (such as 1 and 0.1) nor dB " +
                         "values (such as 0 and -18); the scale assumes 0 dB at the outer ring and was not checked");
            return new RadialScale(ScaleLaw.Field, rOuter);
        }
        #endregion
    }
}
