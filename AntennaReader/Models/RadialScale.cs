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

        #region Helper Function (From Outer Rings)
        /// <summary>
        /// scale from the detected ring radii and the numbers printed on the outermost ring and on the next ring inward: those two are
        /// almost always printed, while the innermost detected "ring" can be a fake at the spoke hub. the ring spacing gives the rest;
        /// rings that do not fit are named in problems and ignored. problems stays empty when all rings fit; the scale is returned anyway
        /// </summary>
        public static RadialScale FromOuterRings(IReadOnlyList<double> ringRadii, double outerLabel, double nextLabel, List<string> problems)
        {
            // 1. rings outermost first, at least two; tolerance max(1 px, 0.4 % of the outer radius)
            List<double> rings = ringRadii.OrderByDescending(r => r).ToList();
            if (rings.Count < 2)
            {
                throw new ArgumentException("at least two rings are needed");
            }
            foreach (double r in rings)
            {
                if (!(r > 0) || double.IsInfinity(r))
                {
                    throw new ArgumentException("ring radii must be positive numbers");
                }
            }
            double r0 = rings[0];
            double r1 = rings[1];
            double tolerance = Math.Max(1.0, 0.004 * r0);

            // 2. fractions of the maximum (1 and 0.9) or percent (100 and 90): radius proportional to the value, equal steps
            if (0 <= nextLabel && nextLabel < outerLabel && outerLabel <= 100)
            {
                double divisor = (outerLabel <= 1) ? 1.0 : 100.0;
                double fOuter = outerLabel / divisor;
                double spacing = r0 * (outerLabel - nextLabel) / outerLabel; // px per ring that the labels promise
                if (Math.Abs(r0 - r1 - spacing) > tolerance)
                {
                    problems.Add($"the next ring is at {r1:F1} px, the labels put it at {r0 - spacing:F1} px; a label may belong to a different ring");
                }
                ReportOffGrid(rings, r => r0 - Math.Round((r0 - r) / spacing) * spacing, tolerance, problems);
                if (Math.Abs(fOuter - 1.0) > 1e-9)
                {
                    problems.Add($"the outer ring is labelled {fOuter:g}, not 1; 0 dB was placed at {r0 / fOuter:F1} px");
                }
                return new RadialScale(ScaleLaw.Field, r0 / fOuter);
            }

            // 3. dB (0 and -1, 0 and 2, -1 and -2): equidistant rings or rings at rZero * 10^(-dB/20), whichever explains more rings
            if (outerLabel * nextLabel >= 0 && Math.Abs(nextLabel) > Math.Abs(outerLabel))
            {
                double outerDb = Math.Abs(outerLabel);
                double nextDb = Math.Abs(nextLabel);
                double rZero = r0 * Math.Pow(10.0, outerDb / 20.0);
                Func<double, double> logRing = r => rZero * Math.Pow(10.0, -Math.Round(-20.0 * Math.Log10(r / rZero)) / 20.0); // nearest whole-dB ring
                (double rOuterFit, double spacing) = EquidistantLattice(rings, tolerance);
                Func<double, double> linearRing = r => rOuterFit - Math.Round((rOuterFit - r) / spacing) * spacing;
                // only rings whose whole-dB neighbours are clearly apart count: near the centre every radius is close to a whole dB
                List<double> clearRings = rings.Where(r => r * (1.0 - Math.Pow(10.0, -1.0 / 20.0)) > 4.0 * tolerance).ToList();
                double logNext = rZero * Math.Pow(10.0, -nextDb / 20.0); // where the second number puts its ring on a logarithmic grid
                int logFits = clearRings.Count(r => Math.Abs(r - logRing(r)) <= tolerance);
                int linearFits = clearRings.Count(r => Math.Abs(r - linearRing(r)) <= tolerance);
                if (logFits > linearFits || (logFits == linearFits && Math.Abs(logNext - r1) <= tolerance))
                {
                    ReportOffGrid(rings, logRing, tolerance, problems);
                    if (!rings.Any(r => Math.Abs(r - logNext) <= tolerance))
                    {
                        problems.Add($"no ring was found at {nextDb:g} dB; the next ring that was found reads " +
                                     $"{-20.0 * Math.Log10(r1 / rZero):0.#} dB: check that this is its printed number");
                    }
                    if (outerDb != 0)
                    {
                        problems.Add($"the outer ring is labelled {outerLabel:g} dB, not 0; 0 dB was placed at {rZero:F1} px");
                    }
                    return new RadialScale(ScaleLaw.Field, rZero);
                }
                ReportOffGrid(rings, linearRing, tolerance, problems);
                // the second number belongs to ring r1, also when a ring between r0 and r1 was not found
                double steps = Math.Max(1.0, Math.Round((rOuterFit - r1) / spacing));
                return new RadialScale(ScaleLaw.DbLinear, rOuterFit, rOuterFit - steps * spacing, outerDb, nextDb);
            }

            // 4. anything else: assume 0 dB at the outer ring, not checked against the rings
            problems.Add($"the labels {outerLabel:g} and {nextLabel:g} are neither E/Emax values (such as 1 and 0.9) nor dB values " +
                         "(such as 0 and -1); the scale assumes 0 dB at the outer ring and was not checked");
            return new RadialScale(ScaleLaw.Field, r0);
        }
        #endregion

        #region Helper Function (Equidistant Lattice)
        /// <summary>
        /// outer radius and spacing of an equidistant grid, r(n) = rOuter - n * spacing, fitted by least squares to the rings on it.
        /// start: the median gap between neighbouring rings, which a thick outer ring or a fake ring at the hub cannot pull;
        /// then two fits, each over the rings within tolerance of the lattice so far
        /// </summary>
        private static (double ROuter, double Spacing) EquidistantLattice(List<double> rings, double tolerance)
        {
            double[] gaps = new double[rings.Count - 1];
            for (int i = 1; i < rings.Count; i++)
            {
                gaps[i - 1] = rings[i - 1] - rings[i];
            }
            Array.Sort(gaps);
            double spacing = gaps[gaps.Length / 2];
            double rOuter = rings[0];
            for (int pass = 1; pass <= 2; pass++)
            {
                // least-squares line r = rOuter - spacing * n through the rings on the current lattice
                double count = 0.0, sumN = 0.0, sumR = 0.0, sumNN = 0.0, sumNR = 0.0;
                foreach (double r in rings)
                {
                    double n = Math.Round((rOuter - r) / spacing);
                    if (Math.Abs(r - (rOuter - n * spacing)) > tolerance) continue;
                    count++;
                    sumN += n;
                    sumR += r;
                    sumNN += n * n;
                    sumNR += n * r;
                }
                double determinant = count * sumNN - sumN * sumN;
                if (count < 2 || determinant <= 0) break;
                spacing = (sumN * sumR - count * sumNR) / determinant;
                rOuter = (sumR + spacing * sumN) / count;
            }
            return (rOuter, spacing);
        }
        #endregion

        #region Helper Function (Report Off Grid)
        /// <summary>
        /// names the detected rings that are farther than tolerance from where the scale puts the nearest ring
        /// (a spoke hub or a label can look like a ring)
        /// </summary>
        private static void ReportOffGrid(List<double> rings, Func<double, double> expectedRing, double tolerance, List<string> problems)
        {
            List<double> offGrid = rings.Skip(1).Where(r => Math.Abs(r - expectedRing(r)) > tolerance).ToList();
            if (offGrid.Count == 0)
            {
                return;
            }
            problems.Add($"{offGrid.Count} of {rings.Count} detected rings do not fit and are ignored: " +
                         string.Join(", ", offGrid.Select(r => $"{r:F1} px")));
            if (2 * offGrid.Count > rings.Count)
            {
                problems.Add("most rings do not fit these numbers; a number may belong to a different ring");
            }
        }
        #endregion
    }
}
