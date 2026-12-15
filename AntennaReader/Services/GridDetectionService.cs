using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using AntennaReader.Models;
using OpenCvSharp;

namespace AntennaReader.Services
{
    /// <summary>
    /// Finds the polar grid of an antenna plot: centre, x/y aspect, rings, spokes, colour strokes and warnings.
    /// Port of the raster path of engine/antenna_engine/calibrate.py (detect_plot); the grid is found from grey levels only.
    /// Inside this file positions are OpenCV pixel-centre coordinates (continuous coordinate - 0.5), as in the Python.
    /// </summary>
    public static class GridDetectionService
    {
        #region Attributes
        public const string WarnCutOff = "outer ring may be cut off";
        public const string WarnRingMissing = "an outer ring may be missing";
        private const double RingMinProminenceGrey = 6.0; // a ring is >= 6 grey levels darker than the paper on >= 75 % of its circumference
        private static readonly (double Limit, string Name)[] HueNames = // mean OpenCV hue (0..180) below Limit -> Name
        {
            (10, "red"), (20, "orange"), (35, "yellow"), (85, "green"), (100, "cyan"), (130, "blue"), (150, "purple"), (170, "magenta"), (181, "red"),
        };
        #endregion

        #region Private Types
        /// <summary>
        /// a peak of the lower-quartile darkness profile (calibrate.detect_rings)
        /// </summary>
        private class RingPeak
        {
            public double Radius { get; set; }
            public double Height { get; set; }    // darkness at the peak
            public double LineWidth { get; set; } // px, width at half prominence
        }

        /// <summary>
        /// robust fit r(theta) = R0 + Dx sin(theta) - Dy cos(theta) + C cos(2 theta) + D sin(2 theta) of one ring (calibrate.fit_ring)
        /// </summary>
        private class RingFit
        {
            public double R0 { get; set; }
            public double Dx { get; set; }
            public double Dy { get; set; }
            public double C { get; set; }
            public double D { get; set; }
            public double Rms { get; set; }
            public double Coverage { get; set; }       // fraction of angles with a clean ridge
            public double InlierFraction { get; set; }
            public double Height { get; set; }
            public double LineWidth { get; set; }
        }

        /// <summary>
        /// regular lattice fitted to the detected spoke angles (calibrate.analyse_spokes)
        /// </summary>
        private class SpokeLattice
        {
            public int Count { get; set; }
            public double? StepDeg { get; set; }
            public double PhaseDeg { get; set; }       // in (-step/2, step/2]
            public bool Regular { get; set; }
            public int DetectedCount { get; set; }
            public List<double> AnglesDeg { get; set; } = new List<double>(); // of a regular lattice; else as detected
        }

        /// <summary>
        /// everything measured on one (possibly enlarged) darkness image (calibrate._raster_geometry)
        /// </summary>
        private class Geometry
        {
            public double Cx { get; set; }
            public double Cy { get; set; }
            public double Ax { get; set; }             // x/y scale the rings were unwrapped with
            public double Aspect { get; set; }         // Ax with the residual second harmonic of all rings applied
            public double SkewPx { get; set; }
            public bool AspectAdopted { get; set; }
            public List<RingFit> Fits { get; set; } = new List<RingFit>(); // outermost first
            public SpokeLattice Spokes { get; set; } = new SpokeLattice();
            public List<OuterRingInk> OuterInk { get; set; } = new List<OuterRingInk>();
        }
        #endregion

        #region Helper Function (Detect Grid)
        /// <summary>
        /// polar grid of an 8-bit grey, BGR or BGRA image, in continuous pixel coordinates of that image (port of calibrate.detect_plot).
        /// an outer ring below 350 px is measured again on an enlarged copy and mapped back.
        /// </summary>
        public static GridCalibration DetectGrid(Mat image)
        {
            const double UpscaleBelowRadius = 350.0; // outer radius (px) below this -> rerun on an enlarged image

            // 1. three channels, darkness relative to the paper
            using Mat imageBgr = NumericHelpers.AsBgr(image);
            using Mat gray = new Mat();
            Cv2.CvtColor(imageBgr, gray, ColorConversionCodes.BGR2GRAY);
            using Mat dark = Darkness(gray);
            Geometry? geometry = RasterGeometry(dark);
            if (geometry == null)
            {
                GridCalibration notFound = new GridCalibration();
                notFound.Warnings.Add("no complete ring found: not a polar plot, or the grid is too faint");
                return notFound;
            }

            // 2. small plot -> measure again on an enlarged copy (cubic) and map back
            List<string> warnings = new List<string>();
            int factor = 1;
            double rOuter = geometry.Fits[0].R0;
            if (rOuter < UpscaleBelowRadius)
            {
                int k = UpscaleFactor(rOuter, gray.Rows, gray.Cols);
                Geometry? enlarged = null;
                if (k > 1)
                {
                    using Mat big = new Mat();
                    Cv2.Resize(src: gray, dst: big, dsize: new OpenCvSharp.Size(0, 0), fx: k, fy: k, interpolation: InterpolationFlags.Cubic);
                    using Mat bigDark = Darkness(big);
                    enlarged = RasterGeometry(bigDark);
                }
                if (enlarged != null)
                {
                    ScaleDown(enlarged, k);
                    geometry = enlarged;
                    factor = k;
                }
                else
                {
                    warnings.Add(FormattableString.Invariant($"low-resolution plot (outer ring radius {rOuter:F0} px) could not be analysed on an enlarged copy; values come from the image as it is and are coarse"));
                }
            }

            // 3. calibration, warnings and colour strokes on the image as given
            return BuildCalibration(imageBgr, geometry, factor, warnings);
        }
        #endregion

        #region Helper Function (Darkness)
        /// <summary>
        /// paper grey (the median) minus grey as float32, negative -> 0 (port of calibrate._darkness, without the dark-background inversion)
        /// </summary>
        private static Mat Darkness(Mat gray)
        {
            // 1. median grey from the histogram: mean of the two middle values, like np.median
            byte[] pixels = new byte[gray.Rows * gray.Cols];
            Marshal.Copy(gray.Data, pixels, 0, pixels.Length);
            long[] histogram = new long[256];
            foreach (byte pixel in pixels)
            {
                histogram[pixel]++;
            }
            int lowMiddle = -1;
            int highMiddle = -1;
            long seen = 0;
            for (int grey = 0; highMiddle < 0; grey++)
            {
                seen += histogram[grey];
                if (lowMiddle < 0 && seen > (pixels.Length - 1) / 2) lowMiddle = grey;
                if (seen > pixels.Length / 2) highMiddle = grey;
            }
            double paper = 0.5 * (lowMiddle + highMiddle);

            // 2. darkness = paper - grey, clipped at 0
            Mat dark = new Mat();
            gray.ConvertTo(dark, MatType.CV_32FC1, -1.0, paper);
            Cv2.Max(dark, 0.0, dark);
            return dark;
        }
        #endregion

        #region Helper Function (Raster Geometry)
        /// <summary>
        /// centre, aspect, rings, spokes and outer ink of the strongest polar grid in a darkness image, or null
        /// (port of calibrate._raster_geometry, without the symmetry_centre fallback and the spoke-crossing check)
        /// </summary>
        private static Geometry? RasterGeometry(Mat dark)
        {
            // 1. nothing dark enough to be a ring -> no grid
            Cv2.MinMaxLoc(dark, out _, out double maxDark);
            if (Math.Min(dark.Rows, dark.Cols) < 16 || maxDark < RingMinProminenceGrey) return null;

            // 2. gradient-vote centre, refined with a free aspect; if an aspect was adopted, also with aspect 1 -> the better one wins
            (double coarseX, double coarseY, double coarseStep) = CoarseCentre(dark);
            Geometry best = RingsFromStart(dark, coarseX, coarseY, coarseStep, true);
            if (best.AspectAdopted)
            {
                Geometry round = RingsFromStart(dark, coarseX, coarseY, coarseStep, false);
                if (round.Fits.Sum(f => f.Coverage) > best.Fits.Sum(f => f.Coverage)) best = round;
            }
            if (best.Fits.Count == 0) return null;

            // 3. residual ellipse terms of all rings: cos(2 theta) -> x/y aspect, sin(2 theta) -> 45-degree skew
            List<RingFit> fits = best.Fits;
            double[] weights = fits.Select(RingWeight).ToArray();
            double r0 = fits[0].R0;
            double kc = WeightedHarmonic(fits, weights, f => f.C);
            best.Aspect = best.Ax * (1 - kc) / (1 + kc);
            best.SkewPx = -2 * WeightedHarmonic(fits, weights, f => f.D) * r0;

            // 4. spokes in the band 0.55..1.0 R0, ring-like ink outside the outer ring
            List<double> spokeAngles = DetectSpokes(dark, best.Cx, best.Cy, 0.55 * r0, r0 - fits[0].LineWidth - 2, best.Ax);
            best.Spokes = AnalyseSpokes(spokeAngles);
            best.OuterInk = FindOuterInk(dark, best.Cx, best.Cy, best.Ax, fits);
            return best;
        }
        #endregion

        #region Helper Function (Rings From Start)
        /// <summary>
        /// centre and aspect by sharpness, then rings fitted until they agree (port of attempt() in calibrate._raster_geometry)
        /// </summary>
        private static Geometry RingsFromStart(Mat dark, double startX, double startY, double coarseStep, bool allowAspect)
        {
            (double sharpX, double sharpY, double sharpAspect, bool adopted) = RefineCentreSharpness(dark, startX, startY, coarseStep, allowAspect);
            (double cx, double cy, double ax, List<RingFit> fits) = RefineRings(dark, sharpX, sharpY, sharpAspect);
            // a 'ring' the size of a letter is not a polar grid
            if (fits.Count > 0 && fits[0].R0 < Math.Max(25.0, 0.04 * Math.Min(dark.Rows, dark.Cols))) fits.Clear();
            return new Geometry { Cx = cx, Cy = cy, Ax = ax, Fits = fits, AspectAdopted = adopted };
        }
        #endregion

        #region Helper Function (Coarse Centre)
        /// <summary>
        /// gradient-direction voting on an 800 px copy: every edge pixel votes along its gradient line, concentric rings pile up
        /// at the centre. returns the centre and the downscale factor (port of calibrate.coarse_centre; above 40000 edge pixels
        /// a fixed stride of them votes instead of a seeded random subset)
        /// </summary>
        private static (double Cx, double Cy, double Step) CoarseCentre(Mat dark)
        {
            const double CoarseMaxDim = 800.0;     // page is downscaled to this for the voting
            const float GradientRelThreshold = 0.02f; // edge pixels: gradient magnitude > 2 % of the maximum
            const int MaxVoters = 40000;

            // 1. downscale, blur, gradients
            double factor = Math.Max(1.0, Math.Max(dark.Rows, dark.Cols) / CoarseMaxDim);
            int width = (int)Math.Round(dark.Cols / factor);
            int height = (int)Math.Round(dark.Rows / factor);
            using Mat small = new Mat();
            Cv2.Resize(src: dark, dst: small, dsize: new OpenCvSharp.Size(width, height), interpolation: InterpolationFlags.Area);
            Cv2.GaussianBlur(small, small, new OpenCvSharp.Size(0, 0), 1.0);
            using Mat gradX = new Mat();
            using Mat gradY = new Mat();
            Cv2.Sobel(src: small, dst: gradX, ddepth: MatType.CV_32F, xorder: 1, yorder: 0, ksize: 3);
            Cv2.Sobel(src: small, dst: gradY, ddepth: MatType.CV_32F, xorder: 0, yorder: 1, ksize: 3);
            float[] gx = new float[width * height];
            float[] gy = new float[width * height];
            Marshal.Copy(gradX.Data, gx, 0, gx.Length);
            Marshal.Copy(gradY.Data, gy, 0, gy.Length);

            // 2. edge pixels: gradient above 2 % of the strongest
            float[] magnitude = new float[gx.Length];
            float maxMagnitude = 0f;
            for (int i = 0; i < gx.Length; i++)
            {
                magnitude[i] = MathF.Sqrt(gx[i] * gx[i] + gy[i] * gy[i]);
                maxMagnitude = Math.Max(maxMagnitude, magnitude[i]);
            }
            float threshold = GradientRelThreshold * maxMagnitude;
            List<int> edges = new List<int>();
            for (int i = 0; i < magnitude.Length; i++)
            {
                if (magnitude[i] > threshold) edges.Add(i);
            }
            int stride = Math.Max(1, (edges.Count + MaxVoters - 1) / MaxVoters);

            // 3. votes at every second distance along the gradient line, both directions
            int reach = (int)(0.5 * Math.Max(width, height));
            float[] votes = new float[gx.Length];
            for (int e = 0; e < edges.Count; e += stride)
            {
                int index = edges[e];
                int x = index % width;
                int y = index / width;
                float ux = gx[index] / magnitude[index];
                float uy = gy[index] / magnitude[index];
                for (int t = -reach; t <= reach; t += 2)
                {
                    if (Math.Abs(t) < 3) continue;
                    int px = (int)Math.Round(x + (double)(t * ux));
                    int py = (int)Math.Round(y + (double)(t * uy));
                    if (px >= 0 && px < width && py >= 0 && py < height) votes[py * width + px] += 1f;
                }
            }

            // 4. strongest cell of the smoothed vote map -> image coordinates
            using Mat voteMap = new Mat(height, width, MatType.CV_32FC1);
            Marshal.Copy(votes, 0, voteMap.Data, votes.Length);
            Cv2.GaussianBlur(voteMap, voteMap, new OpenCvSharp.Size(0, 0), 2.0);
            Cv2.MinMaxLoc(voteMap, out _, out _, out _, out OpenCvSharp.Point peak);
            return ((peak.X + 0.5) * dark.Cols / width - 0.5, (peak.Y + 0.5) * dark.Rows / height - 0.5, factor);
        }
        #endregion

        #region Helper Function (Refine Centre Sharpness)
        /// <summary>
        /// centre and log aspect that make the angular-mean radial profile sharpest (rings collapse to spikes only at the true centre):
        /// grid of trial centres, aspect scan 0.8..1.25, then Nelder-Mead on less and less blurred images (port of calibrate.refine_centre_sharpness)
        /// </summary>
        private static (double Cx, double Cy, double Aspect, bool Adopted) RefineCentreSharpness(Mat dark, double cx, double cy, double coarseStep, bool allowAspect)
        {
            const double AspectGain = 1.15; // an aspect is adopted only if it is 15 % sharper than aspect 1
            const int AspectSteps = 91;

            // 1. grid of trial centres on a blurred image
            double rMax = RadiusToBorder(dark, cx, cy, 1.0) - 3 * coarseStep - 2;
            double coarseSigma = Math.Max(2.0, 0.8 * coarseStep);
            using Mat blurred = new Mat();
            Cv2.GaussianBlur(dark, blurred, new OpenCvSharp.Size(0, 0), coarseSigma);
            (double bestX, double bestY) = GridSearchCentre(blurred, cx, cy, coarseStep, 0.0, rMax);

            // 2. speed only: stop unwrapping a little beyond the outermost strong ring-like peak of the blurred profile
            float[] radii = RadiusAxis(0.0, rMax, 2.0);
            double[] profile = AngularMean(blurred, bestX, bestY, 1.0, radii, 360);
            double strongest = double.NegativeInfinity;
            for (int i = 0; i < radii.Length; i++)
            {
                if (radii[i] > 10) strongest = Math.Max(strongest, profile[i]);
            }
            for (int i = radii.Length - 1; i >= 0 && strongest > double.NegativeInfinity; i--)
            {
                if (profile[i] > 0.3 * strongest)
                {
                    rMax = Math.Min(rMax, 1.25 * radii[i] + 30);
                    break;
                }
            }

            // 3. x/y scale mismatch: scan the log aspect, adopt it only if clearly sharper than 1.0, then redo the centre grid
            double rMaxAspect = rMax / 1.25;
            double logLow = Math.Log(0.8);
            double logHigh = Math.Log(1.25);
            double bestValue = double.PositiveInfinity;
            double logAspect = 0.0;
            for (int i = 0; i < AspectSteps; i++)
            {
                // np.linspace: i * step + start, the last value exactly the end
                double candidate = (i == AspectSteps - 1) ? logHigh : i * ((logHigh - logLow) / (AspectSteps - 1)) + logLow;
                double value = Sharpness(blurred, bestX, bestY, candidate, rMaxAspect, 360, 2.0);
                if (value < bestValue)
                {
                    bestValue = value;
                    logAspect = candidate;
                }
            }
            if (!allowAspect || bestValue > AspectGain * Sharpness(blurred, bestX, bestY, 0.0, rMaxAspect, 360, 2.0))
            {
                logAspect = 0.0;
            }
            else
            {
                (bestX, bestY) = GridSearchCentre(blurred, cx, cy, coarseStep, logAspect, rMaxAspect);
                rMax = rMaxAspect;
            }

            // 4. Nelder-Mead on the blurred, a lightly blurred and the sharp image; start steps in px, log aspect by the same arc
            using Mat lightlyBlurred = new Mat();
            Cv2.GaussianBlur(dark, lightlyBlurred, new OpenCvSharp.Size(0, 0), 1.5);
            double[] best = new double[] { bestX, bestY, logAspect };
            foreach ((Mat image, double step, int angles, double radiusStep) in new[] { (blurred, coarseStep, 360, 2.0), (lightlyBlurred, 1.5, 720, 1.0), (dark, 0.6, 720, 1.0) })
            {
                best = NelderMead(c => Sharpness(image, c[0], c[1], c[2], rMax, angles, radiusStep), best, new double[] { step, step, step / Math.Max(rMax, 50.0) });
            }
            return (best[0], best[1], Math.Exp(best[2]), logAspect != 0.0);
        }
        #endregion

        #region Helper Function (Grid Search Centre)
        /// <summary>
        /// sharpest trial centre on a 9 x 9 grid of 0.75 coarse steps around (cx, cy) (the grid loops of calibrate.refine_centre_sharpness)
        /// </summary>
        private static (double Cx, double Cy) GridSearchCentre(Mat image, double cx, double cy, double coarseStep, double logAspect, double rMax)
        {
            double reach = 3 * coarseStep;
            double spacing = 0.75 * coarseStep;
            int count = (int)Math.Ceiling((2 * reach + 1e-6) / spacing);
            double bestValue = double.PositiveInfinity;
            double bestX = cx;
            double bestY = cy;
            for (int iy = 0; iy < count; iy++)
            {
                for (int ix = 0; ix < count; ix++)
                {
                    double x = cx - reach + ix * spacing;
                    double y = cy - reach + iy * spacing;
                    double value = Sharpness(image, x, y, logAspect, rMax, 360, 2.0);
                    if (value < bestValue)
                    {
                        bestValue = value;
                        bestX = x;
                        bestY = y;
                    }
                }
            }
            return (bestX, bestY);
        }
        #endregion

        #region Helper Function (Sharpness)
        /// <summary>
        /// minus the sharpness sum r * (p(r + dr) - p(r))^2 of the angular-mean profile p about a trial centre and log aspect
        /// (port of calibrate._sharpness)
        /// </summary>
        private static double Sharpness(Mat image, double cx, double cy, double logAspect, double rMax, int angleCount, double radiusStep)
        {
            float[] radii = RadiusAxis(0.0, rMax, radiusStep);
            double[] profile = AngularMean(image, cx, cy, Math.Exp(logAspect), radii, angleCount);
            double sum = 0.0;
            for (int i = 1; i < radii.Length; i++)
            {
                double rise = profile[i] - profile[i - 1];
                sum += radii[i] * rise * rise;
            }
            return -sum;
        }
        #endregion

        #region Helper Function (Nelder-Mead)
        /// <summary>
        /// minimum of f from the simplex start, start + steps[k] along axis k (port of scipy.optimize.minimize, method
        /// "Nelder-Mead", with xatol 0.05, fatol 0 and maxfev 90, including where it stops when the evaluations run out)
        /// </summary>
        private static double[] NelderMead(Func<double[], double> f, double[] start, double[] steps)
        {
            const int MaxEvaluations = 90;
            const double PositionTolerance = 0.05; // xatol; fatol is 0, so the values of the simplex must also be equal

            // 1. start simplex, sorted best first
            int n = start.Length;
            double[][] simplex = new double[n + 1][];
            double[] values = new double[n + 1];
            for (int k = 0; k <= n; k++)
            {
                simplex[k] = (double[])start.Clone();
                if (k > 0) simplex[k][k - 1] += steps[k - 1];
                values[k] = f(simplex[k]);
            }
            int evaluations = n + 1;
            Array.Sort(values, simplex);

            // 2. reflect, expand, contract or shrink the worst vertex until the evaluations are used up
            while (evaluations < MaxEvaluations)
            {
                double spread = 0.0;
                double valueSpread = 0.0;
                for (int k = 1; k <= n; k++)
                {
                    for (int i = 0; i < n; i++) spread = Math.Max(spread, Math.Abs(simplex[k][i] - simplex[0][i]));
                    valueSpread = Math.Max(valueSpread, Math.Abs(values[0] - values[k]));
                }
                if (spread <= PositionTolerance && valueSpread <= 0.0) break;

                double[] centroid = new double[n];
                for (int k = 0; k < n; k++)
                {
                    for (int i = 0; i < n; i++) centroid[i] += simplex[k][i];
                }
                for (int i = 0; i < n; i++) centroid[i] /= n;
                double[] worst = simplex[n];
                double[] reflected = SimplexPoint(centroid, worst, 2.0, -1.0);
                double reflectedValue = f(reflected);
                evaluations++;
                if (reflectedValue < values[0])
                {
                    if (evaluations == MaxEvaluations) break; // scipy runs out before the expansion and keeps the old simplex
                    double[] expanded = SimplexPoint(centroid, worst, 3.0, -2.0);
                    double expandedValue = f(expanded);
                    evaluations++;
                    simplex[n] = (expandedValue < reflectedValue) ? expanded : reflected;
                    values[n] = Math.Min(expandedValue, reflectedValue);
                }
                else if (reflectedValue < values[n - 1])
                {
                    simplex[n] = reflected;
                    values[n] = reflectedValue;
                }
                else
                {
                    if (evaluations == MaxEvaluations) break; // same before the contraction
                    bool outside = reflectedValue < values[n];
                    double[] contracted = outside ? SimplexPoint(centroid, worst, 1.5, -0.5) : SimplexPoint(centroid, worst, 0.5, 0.5);
                    double contractedValue = f(contracted);
                    evaluations++;
                    if (outside ? contractedValue <= reflectedValue : contractedValue < values[n])
                    {
                        simplex[n] = contracted;
                        values[n] = contractedValue;
                    }
                    else
                    {
                        // shrink towards the best vertex; scipy moves a vertex before it evaluates it
                        for (int k = 1; k <= n; k++)
                        {
                            for (int i = 0; i < n; i++) simplex[k][i] = simplex[0][i] + 0.5 * (simplex[k][i] - simplex[0][i]);
                            if (evaluations == MaxEvaluations) break;
                            values[k] = f(simplex[k]);
                            evaluations++;
                        }
                    }
                }
                Array.Sort(values, simplex);
            }
            return simplex[0];
        }
        #endregion

        #region Helper Function (Simplex Point)
        /// <summary>
        /// centroidWeight * centroid + worstWeight * worst, the reflection, expansion and contraction points of Nelder-Mead
        /// </summary>
        private static double[] SimplexPoint(double[] centroid, double[] worst, double centroidWeight, double worstWeight)
        {
            double[] point = new double[centroid.Length];
            for (int i = 0; i < point.Length; i++)
            {
                point[i] = centroidWeight * centroid[i] + worstWeight * worst[i];
            }
            return point;
        }
        #endregion

        #region Helper Function (Refine Rings)
        /// <summary>
        /// detects and fits the rings, then moves the centre and the x/y aspect until the rings agree (at most 10 rounds).
        /// the fits come back outermost first (port of calibrate.refine_rings)
        /// </summary>
        private static (double Cx, double Cy, double Ax, List<RingFit> Fits) RefineRings(Mat dark, double cx, double cy, double ax)
        {
            const int Angles = 1440;
            const int MaxRounds = 10;
            const double MinCoverage = 0.5; // a ring needs a clean ridge at half of the angles

            double rMax = RadiusToBorder(dark, cx, cy, ax) - 2;
            List<RingFit> fits = new List<RingFit>();
            for (int round = 0; round < MaxRounds; round++)
            {
                // 1. rings of the lower-quartile profile, each fitted in a window up to 0.45 x the gap to its neighbour
                float[] radii = RadiusAxis(0.0, rMax, 0.5);
                float[] polar = PolarUnwrap(dark, cx, cy, ax, radii, Angles, 0.0);
                List<RingPeak> rings = DetectRings(polar, Angles, radii);
                fits = new List<RingFit>();
                for (int i = 0; i < rings.Count; i++)
                {
                    double gap = 1e9;
                    for (int j = 0; j < rings.Count; j++)
                    {
                        if (j != i) gap = Math.Min(gap, Math.Abs(rings[i].Radius - rings[j].Radius));
                    }
                    double halfWidth = Math.Min(0.45 * gap, Math.Max(3.0 * rings[i].LineWidth, 5.0));
                    RingFit? fit = FitRing(polar, Angles, radii, rings[i], halfWidth);
                    if (fit != null && fit.Coverage >= MinCoverage) fits.Add(fit);
                }
                if (fits.Count == 0) break;

                // 2. weighted mean of the ring centres; with 4 or more rings a ring whose own centre is an outlier gets no weight
                double[] weights = fits.Select(RingWeight).ToArray();
                if (fits.Count >= 4)
                {
                    double medianX = NumericHelpers.Percentile(fits.Select(f => f.Dx).ToArray(), 50.0);
                    double medianY = NumericHelpers.Percentile(fits.Select(f => f.Dy).ToArray(), 50.0);
                    double[] deviation = fits.Select(f => double.Hypot(f.Dx - medianX, f.Dy - medianY)).ToArray();
                    double limit = Math.Max(0.3, 3 * 1.4826 * NumericHelpers.Percentile(deviation, 50.0));
                    for (int i = 0; i < fits.Count; i++)
                    {
                        if (deviation[i] > limit) weights[i] = 0.0;
                    }
                }
                double dx = 0.0;
                double dy = 0.0;
                for (int i = 0; i < fits.Count; i++)
                {
                    dx += weights[i] * fits[i].Dx;
                    dy += weights[i] * fits[i].Dy;
                }
                double weightSum = weights.Sum();
                dx /= weightSum;
                dy /= weightSum;
                cx += ax * dx;
                cy += dy;

                // 3. residual second harmonic -> x/y aspect; unwrap only a little beyond the outer ring from now on
                double kc = WeightedHarmonic(fits, weights, f => f.C);
                ax *= (1 - kc) / (1 + kc);
                double rOuter = fits.Max(f => f.R0);
                rMax = Math.Min(Math.Min(rMax, 1.08 * rOuter + 12), RadiusToBorder(dark, cx, cy, ax) - 2);
                if (double.Hypot(dx, dy) < 0.01 && Math.Abs(2 * kc * rOuter) < 0.02) break;
            }
            return (cx, cy, ax, fits.OrderByDescending(f => f.R0).ToList());
        }
        #endregion

        #region Helper Function (Ring Weight)
        /// <summary>
        /// weight of a ring in the centre and aspect updates: long, clean and well fitted rings count most
        /// </summary>
        private static double RingWeight(RingFit fit)
        {
            return fit.R0 * fit.InlierFraction / (fit.Rms * fit.Rms + 0.05 * 0.05);
        }
        #endregion

        #region Helper Function (Weighted Harmonic)
        /// <summary>
        /// weighted mean second-harmonic term (C or D) of all rings relative to their radius: sum w * term * R0 / sum w * R0^2
        /// </summary>
        private static double WeightedHarmonic(List<RingFit> fits, double[] weights, Func<RingFit, double> term)
        {
            double sum = 0.0;
            double norm = 0.0;
            for (int i = 0; i < fits.Count; i++)
            {
                sum += weights[i] * term(fits[i]) * fits[i].R0;
                norm += weights[i] * (fits[i].R0 * fits[i].R0);
            }
            return sum / norm;
        }
        #endregion

        #region Helper Function (Detect Rings)
        /// <summary>
        /// ring = radius at which the lower-quartile darkness over all angles peaks, i.e. at least 75 % of the circumference is dark;
        /// curves, labels and spokes cannot do that (port of calibrate.detect_rings)
        /// </summary>
        private static List<RingPeak> DetectRings(float[] polar, int angleCount, float[] radii)
        {
            const double RingRelProminence = 0.03; // ... and at least 3 % of the darkest ring

            // 1. lower quartile over the angles at every radius, smoothed over 1 px
            int n = radii.Length;
            double[] quartile = new double[n];
            double[] column = new double[angleCount];
            for (int i = 0; i < n; i++)
            {
                for (int a = 0; a < angleCount; a++) column[a] = polar[a * n + i];
                quartile[i] = NumericHelpers.Percentile(column, 25.0);
            }
            double dr = radii[1] - radii[0];
            double[] smoothed = GaussianSmooth(quartile, 0.5 / dr);

            // 2. prominent peaks at least 2 px apart; line width = width at half the prominence
            double minProminence = Math.Max(RingMinProminenceGrey, RingRelProminence * smoothed.Max());
            List<RingPeak> rings = new List<RingPeak>();
            foreach ((int p, double prominence) in FindPeaks(smoothed, double.NegativeInfinity, Math.Max(1, (int)(2.0 / dr)), minProminence))
            {
                if (radii[p] < 4.0) continue;
                double half = smoothed[p] - 0.5 * prominence;
                int a = p;
                while (a > 0 && smoothed[a] > half) a--;
                int b = p;
                while (b < n - 1 && smoothed[b] > half) b++;
                rings.Add(new RingPeak { Radius = radii[p], Height = smoothed[p], LineWidth = (b - a) * dr });
            }
            return rings;
        }
        #endregion

        #region Helper Function (Fit Ring)
        /// <summary>
        /// sub-pixel ridge position of one ring at every angle, then a least-squares fit of R0, Dx, Dy, C, D with 3 x MAD rejection;
        /// null below 40 clean angles (port of calibrate.fit_ring)
        /// </summary>
        private static RingFit? FitRing(float[] polar, int angleCount, float[] radii, RingPeak ring, double halfWidth)
        {
            const int MinAngles = 40;     // fewer clean angles -> no fit
            const double MinRidge = 0.35; // the ridge rises this fraction of the ring darkness above both window edges
            const int Terms = 5;

            // 1. window of radii around the ring (np.searchsorted)
            int n = radii.Length;
            int i0 = 0;
            while (i0 < n && radii[i0] < ring.Radius - halfWidth) i0++;
            int i1 = 0;
            while (i1 < n && radii[i1] < ring.Radius + halfWidth) i1++;
            i1 = Math.Min(n, i1 + 1);

            // 2. ridge position = centroid of the darkness above the middle between the lower window edge and the peak
            double[] position = new double[angleCount];
            bool[] valid = new bool[angleCount];
            for (int a = 0; a < angleCount; a++)
            {
                int row = a * n;
                double edgeIn = 0.5 * (polar[row + i0] + polar[row + i0 + 1]);
                double edgeOut = 0.5 * (polar[row + i1 - 2] + polar[row + i1 - 1]);
                double peak = double.NegativeInfinity;
                for (int i = i0; i < i1; i++) peak = Math.Max(peak, polar[row + i]);
                double low = Math.Min(edgeIn, edgeOut);
                double level = low + 0.5 * (peak - low);
                double weightSum = 0.0;
                double weightedRadius = 0.0;
                for (int i = i0; i < i1; i++)
                {
                    double weight = Math.Max(polar[row + i] - level, 0.0);
                    weightSum += weight;
                    weightedRadius += weight * radii[i];
                }
                position[a] = weightedRadius / Math.Max(weightSum, 1e-6);
                valid[a] = peak - Math.Max(edgeIn, edgeOut) > MinRidge * ring.Height && weightSum > 0;
            }
            int validCount = valid.Count(v => v);
            if (validCount < MinAngles) return null;

            // 3. r(theta) = R0 + Dx sin - Dy cos + C cos 2theta + D sin 2theta; residuals beyond 3 MAD are dropped, at most 5 rounds
            double[] design = new double[angleCount * Terms];
            for (int a = 0; a < angleCount; a++)
            {
                double theta = a * (2 * Math.PI / angleCount);
                design[a * Terms] = 1.0;
                design[a * Terms + 1] = Math.Sin(theta);
                design[a * Terms + 2] = -Math.Cos(theta);
                design[a * Terms + 3] = Math.Cos(2 * theta);
                design[a * Terms + 4] = Math.Sin(2 * theta);
            }
            bool[] inliers = (bool[])valid.Clone();
            double[] coef = new double[Terms];
            double[] residual = new double[angleCount];
            for (int round = 0; round < 5; round++)
            {
                coef = LeastSquares(design, position, inliers, Terms);
                for (int a = 0; a < angleCount; a++)
                {
                    double fitted = 0.0;
                    for (int t = 0; t < Terms; t++) fitted += design[a * Terms + t] * coef[t];
                    residual[a] = position[a] - fitted;
                }
                double[] inlierResiduals = residual.Where((r, a) => inliers[a]).ToArray();
                double centre = NumericHelpers.Percentile(inlierResiduals, 50.0);
                double sigma = Math.Max(0.15, 1.4826 * NumericHelpers.Percentile(inlierResiduals.Select(r => Math.Abs(r - centre)).ToArray(), 50.0));
                bool[] next = new bool[angleCount];
                for (int a = 0; a < angleCount; a++) next[a] = valid[a] && Math.Abs(residual[a]) < 3.0 * sigma;
                if (next.Count(v => v) < MinAngles || next.SequenceEqual(inliers)) break;
                inliers = next;
            }

            // 4. rms of the inliers about the last fit
            double squares = 0.0;
            int inlierCount = 0;
            for (int a = 0; a < angleCount; a++)
            {
                if (!inliers[a]) continue;
                squares += residual[a] * residual[a];
                inlierCount++;
            }
            return new RingFit
            {
                R0 = coef[0], Dx = coef[1], Dy = coef[2], C = coef[3], D = coef[4],
                Rms = Math.Sqrt(squares / inlierCount),
                Coverage = (double)validCount / angleCount,
                InlierFraction = (double)inlierCount / angleCount,
                Height = ring.Height,
                LineWidth = ring.LineWidth,
            };
        }
        #endregion

        #region Helper Function (Least Squares)
        /// <summary>
        /// least-squares solution of design * coef = target over the selected rows, by SVD (np.linalg.lstsq). design is row-major
        /// </summary>
        private static double[] LeastSquares(double[] design, double[] target, bool[] selected, int terms)
        {
            // 1. selected rows only
            int count = selected.Count(s => s);
            double[] rowsA = new double[count * terms];
            double[] rowsB = new double[count];
            int k = 0;
            for (int row = 0; row < selected.Length; row++)
            {
                if (!selected[row]) continue;
                Array.Copy(design, row * terms, rowsA, k * terms, terms);
                rowsB[k] = target[row];
                k++;
            }
            // 2. solve
            using Mat a = new Mat(count, terms, MatType.CV_64FC1);
            using Mat b = new Mat(count, 1, MatType.CV_64FC1);
            using Mat solution = new Mat();
            Marshal.Copy(rowsA, 0, a.Data, rowsA.Length);
            Marshal.Copy(rowsB, 0, b.Data, rowsB.Length);
            Cv2.Solve(a, b, solution, DecompTypes.SVD);
            double[] coef = new double[terms];
            Marshal.Copy(solution.Data, coef, 0, terms);
            return coef;
        }
        #endregion

        #region Helper Function (Find Outer Ink)
        /// <summary>
        /// ring-like ink outside the outermost ring, same 75 %-of-the-visible-arc test as the rings. a visible fraction below 0.995
        /// means the arc runs out of the image; a fully visible one is a ring the ring search did not reach (port of calibrate.find_outer_ink)
        /// </summary>
        private static List<OuterRingInk> FindOuterInk(Mat dark, double cx, double cy, double ax, List<RingFit> fits)
        {
            const int Angles = 1440;

            // 1. radii from just outside the outer ring to twice its radius or the farthest image corner
            List<OuterRingInk> found = new List<OuterRingInk>();
            double r0 = fits[0].R0;
            double rFar = Math.Min(2.0 * r0, double.Hypot(Math.Max(cx, dark.Cols - cx) / ax, Math.Max(cy, dark.Rows - cy)));
            float[] radii = RadiusAxis(r0 + 2 * fits[0].LineWidth + 2, rFar, 0.5);
            if (radii.Length < 4) return found;

            // 2. lower quartile of the samples inside the image at every radius seen on more than 15 % of the angles
            int n = radii.Length;
            float[] polar = PolarUnwrap(dark, cx, cy, ax, radii, Angles, -1.0);
            (float[] mapX, float[] mapY) = PolarMaps(cx, cy, ax, radii, Angles);
            double[] profile = new double[n];
            double[] visibleFraction = new double[n];
            List<double> visible = new List<double>();
            for (int i = 0; i < n; i++)
            {
                visible.Clear();
                for (int a = 0; a < Angles; a++)
                {
                    int index = a * n + i;
                    if (mapX[index] >= 0 && mapX[index] <= dark.Cols - 1 && mapY[index] >= 0 && mapY[index] <= dark.Rows - 1) visible.Add(polar[index]);
                }
                visibleFraction[i] = (double)visible.Count / Angles;
                if (visibleFraction[i] > 0.15) profile[i] = NumericHelpers.Percentile(visible.ToArray(), 25.0);
            }

            // 3. peaks at least half as dark as the faintest ring, 2 px apart
            foreach ((int p, double _) in FindPeaks(profile, 0.5 * fits.Min(f => f.Height), 4, 0.0))
            {
                found.Add(new OuterRingInk { Radius = radii[p], VisibleFraction = visibleFraction[p] });
            }
            return found;
        }
        #endregion

        #region Helper Function (Detect Spokes)
        /// <summary>
        /// spoke = angle at which the median darkness over the radial band rLo..rHi is high, i.e. more than half of the band is dark.
        /// angles in the aspect-corrected plane, ascending (port of calibrate.detect_spokes)
        /// </summary>
        private static List<double> DetectSpokes(Mat dark, double cx, double cy, double rLo, double rHi, double ax)
        {
            const double MinProminence = 4.0;
            const double RelHeight = 0.3; // spoke_rel_height: a spoke is at least 30 % as dark as the typical strong spoke

            List<double> angles = new List<double>();
            if (rHi - rLo < 6) return angles;

            // 1. median darkness over the band at every angle, about 0.6 px of arc apart at rHi, padded by 1/8 turn on both sides
            int angleCount = (int)Math.Ceiling(2 * Math.PI * rHi * Math.Max(ax, 1.0) / 0.6 / 360.0) * 360;
            float[] radii = RadiusAxis(rLo, rHi, 1.0);
            float[] polar = PolarUnwrap(dark, cx, cy, ax, radii, angleCount, 0.0);
            int n = radii.Length;
            double step = 360.0 / angleCount;
            int pad = angleCount / 8;
            double[] padded = new double[angleCount + 2 * pad];
            double[] band = new double[n];
            for (int a = 0; a < angleCount; a++)
            {
                for (int i = 0; i < n; i++) band[i] = polar[a * n + i];
                padded[pad + a] = NumericHelpers.Percentile(band, 50.0);
            }
            for (int a = 0; a < pad; a++)
            {
                padded[a] = padded[angleCount + a];
                padded[pad + angleCount + a] = padded[pad + a];
            }
            double[] smoothed = GaussianSmooth(padded, Math.Max(1.0, 0.5 * (0.6 / step) / Math.Max(rHi, 1) * 57.3));

            // 2. prominent peaks at least 30 % as high as the median of the 8 highest
            List<(int Index, double Prominence)> peaks = FindPeaks(smoothed, double.NegativeInfinity, 1, MinProminence);
            if (peaks.Count == 0) return angles;
            double reference = NumericHelpers.Percentile(peaks.Select(p => smoothed[p.Index]).OrderByDescending(h => h).Take(8).ToArray(), 50.0);

            // 3. spoke angle = centroid of the peak above half its height
            foreach ((int p, double _) in peaks)
            {
                if (smoothed[p] < RelHeight * reference) continue;
                double half = 0.5 * smoothed[p];
                int a = p;
                while (a > 0 && smoothed[a] > half) a--;
                int b = p;
                while (b < smoothed.Length - 1 && smoothed[b] > half) b++;
                double weightSum = 0.0;
                double weightedIndex = 0.0;
                for (int i = a; i <= b; i++)
                {
                    double weight = Math.Max(smoothed[i] - half, 0.0);
                    weightSum += weight;
                    weightedIndex += weight * i;
                }
                double angle = (weightedIndex / Math.Max(weightSum, 1e-9) - pad) * step;
                if (angle >= 0 && angle < 360) angles.Add(angle);
            }
            angles.Sort();
            return angles;
        }
        #endregion

        #region Helper Function (Analyse Spokes)
        /// <summary>
        /// regular lattice (count, step, phase) fitted to the detected spoke angles; off-lattice detections are dropped
        /// (port of calibrate.analyse_spokes)
        /// </summary>
        private static SpokeLattice AnalyseSpokes(List<double> detected)
        {
            SpokeLattice lattice = new SpokeLattice { Count = detected.Count, DetectedCount = detected.Count, AnglesDeg = detected };
            if (detected.Count < 3) return lattice;

            // 1. lattice step from the median gap between neighbouring spokes
            double[] all = detected.OrderBy(a => a).ToArray();
            double[] gaps = new double[all.Length];
            for (int i = 0; i < all.Length; i++)
            {
                gaps[i] = (i < all.Length - 1) ? all[i + 1] - all[i] : all[0] + 360.0 - all[i];
            }
            int count = (int)Math.Round(360.0 / NumericHelpers.Percentile(gaps, 50.0));
            double step = 360.0 / count;
            double tolerance = Math.Min(0.2 * step, 1.5);

            // 2. phase = circular mean of the angles modulo the step; detections off the lattice are dropped, three rounds
            double[] kept = all;
            double phase = 0.0;
            for (int round = 0; round < 3; round++)
            {
                double meanCos = kept.Average(a => Math.Cos(2 * Math.PI * a / step));
                double meanSin = kept.Average(a => Math.Sin(2 * Math.PI * a / step));
                phase = Math.Atan2(meanSin, meanCos) * step / (2 * Math.PI);
                double[] error = all.Select(a => Math.Abs(a - phase - Math.Round((a - phase) / step) * step)).ToArray();
                double limit = Math.Max(tolerance, 2.5 * 1.4826 * NumericHelpers.Percentile(error, 50.0));
                double[] next = all.Where((a, i) => error[i] <= limit).ToArray();
                if (next.Length < 3 || next.Length == kept.Length)
                {
                    if (next.Length >= 3) kept = next;
                    break;
                }
                kept = next;
            }

            // 3. regular = every kept spoke within a quarter step of the lattice and at least 80 % of the lattice occupied
            HashSet<int> occupied = new HashSet<int>();
            double maxError = 0.0;
            foreach (double a in kept)
            {
                double k = Math.Round((a - phase) / step);
                maxError = Math.Max(maxError, Math.Abs(a - phase - k * step));
                occupied.Add((((int)k % count) + count) % count);
            }
            lattice.Count = count;
            lattice.StepDeg = step;
            lattice.PhaseDeg = phase;
            lattice.Regular = maxError < 0.25 * step && occupied.Count >= 0.8 * count;
            if (lattice.Regular)
            {
                // (Python takes the lattice of irregular spokes too, which puts spokes where there are none)
                lattice.AnglesDeg = Enumerable.Range(0, count).Select(i => (phase + i * step + 360.0) % 360.0).ToList();
            }
            return lattice;
        }
        #endregion

        #region Helper Function (Classify Scale)
        /// <summary>
        /// geometry-only scale hypothesis from the mean ring radii, outermost first (port of calibrate.classify_scale).
        /// Field: radii follow rOuter * 10^(-dB/20) with integer dB at every ring. EquidistantAmbiguous: equally spaced rings.
        /// </summary>
        private static (ScaleHypothesis Law, List<int> RingValuesDb) ClassifyScale(List<double> radii)
        {
            List<int> values = new List<int>();
            int n = radii.Count;
            if (n < 3) return (ScaleHypothesis.Unknown, values);
            double rOuter = radii[0];
            double tolerance = Math.Max(1.0, 0.004 * rOuter); // scale_fit_tol_px

            // 1. equidistant: least-squares line through (ring index from the inside, radius)
            double meanIndex = 0.5 * (n - 1);
            double meanRadius = radii.Average();
            double covariance = 0.0;
            double variance = 0.0;
            for (int i = 0; i < n; i++)
            {
                double index = n - 1 - i;
                covariance += (index - meanIndex) * (radii[i] - meanRadius);
                variance += (index - meanIndex) * (index - meanIndex);
            }
            double spacing = covariance / variance;
            double maxLinear = 0.0;
            for (int i = 0; i < n; i++)
            {
                maxLinear = Math.Max(maxLinear, Math.Abs(radii[i] - (meanRadius + spacing * (n - 1 - i - meanIndex))));
            }
            bool equidistant = maxLinear < tolerance;

            // 2. field law: the nearest integer dB at every ring, then the 0 dB radius fitted to all rings
            int[] db = new int[n];
            double[] factor = new double[n];
            for (int i = 0; i < n; i++)
            {
                db[i] = (i == 0) ? 0 : (int)Math.Round(20 * Math.Log10(rOuter / radii[i]));
                factor[i] = Math.Pow(10, -db[i] / 20.0);
            }
            double rZero = radii.Select((r, i) => r * factor[i]).Sum() / factor.Sum(f => f * f);
            double maxField = 0.0;
            bool distinct = true;
            for (int i = 0; i < n; i++)
            {
                maxField = Math.Max(maxField, Math.Abs(radii[i] - rZero * factor[i]));
                if (i > 0 && db[i] - db[i - 1] < 1) distinct = false;
            }
            if (distinct && maxField < tolerance && !equidistant)
            {
                values.AddRange(db);
                return (ScaleHypothesis.Field, values);
            }
            return (equidistant ? ScaleHypothesis.EquidistantAmbiguous : ScaleHypothesis.Unknown, values);
        }
        #endregion

        #region Helper Function (Colour Candidates)
        /// <summary>
        /// coloured strokes inside the plot disc, one per peak of the circular hue histogram, most pixels first
        /// (port of calibrate.colour_candidates). not in the Python original: a hue that holds a bright and a dark line gives two strokes
        /// </summary>
        private static List<ColourStroke> ColourCandidates(Mat imageBgr, double cx, double cy, double r0, double lineWidth, double ax)
        {
            const int ChromaMin = 45; // max(R,G,B) - min(R,G,B) for a pixel to count as coloured
            const int HueBins = 36;   // 5-unit bins of the OpenCV hue 0..179

            // 1. box around the plot disc, copied once with its hue
            int x0 = Math.Max(0, (int)(cx - ax * r0 - 4));
            int x1 = Math.Min(imageBgr.Cols, (int)(cx + ax * r0 + 5));
            int y0 = Math.Max(0, (int)(cy - r0 - 4));
            int y1 = Math.Min(imageBgr.Rows, (int)(cy + r0 + 5));
            int width = x1 - x0;
            using Mat view = new Mat(imageBgr, new OpenCvSharp.Rect(x0, y0, width, y1 - y0));
            using Mat box = view.Clone();
            using Mat hsv = new Mat();
            Cv2.CvtColor(box, hsv, ColorConversionCodes.BGR2HSV);
            byte[] bgr = new byte[box.Rows * box.Cols * 3];
            byte[] hsvValues = new byte[bgr.Length];
            Marshal.Copy(box.Data, bgr, 0, bgr.Length);
            Marshal.Copy(hsv.Data, hsvValues, 0, hsvValues.Length);

            // 2. coloured pixels within the outer ring (aspect-corrected radius) and their hue histogram
            List<int> coloured = new List<int>();
            int[] histogram = new int[HueBins];
            for (int index = 0; index < box.Rows * box.Cols; index++)
            {
                int blue = bgr[3 * index];
                int green = bgr[3 * index + 1];
                int red = bgr[3 * index + 2];
                int chroma = Math.Max(blue, Math.Max(green, red)) - Math.Min(blue, Math.Min(green, red));
                double x = cx + (x0 + index % width - cx) / ax;
                if (chroma >= ChromaMin && double.Hypot(x - cx, y0 + index / width - cy) <= r0 + lineWidth + 2)
                {
                    coloured.Add(index);
                    histogram[hsvValues[3 * index] / 5]++;
                }
            }
            List<ColourStroke> strokes = new List<ColourStroke>();
            if (coloured.Count == 0) return strokes;

            // 3. every non-empty bin walks uphill on the smoothed circular histogram to the peak it drains to
            double[] smoothed = new double[HueBins];
            for (int i = 0; i < HueBins; i++)
            {
                smoothed[i] = 0.5 * histogram[i] + 0.25 * histogram[(i + HueBins - 1) % HueBins] + 0.25 * histogram[(i + 1) % HueBins];
            }
            int[] peakOfBin = new int[HueBins]; // -1 for an empty bin
            for (int i = 0; i < HueBins; i++)
            {
                peakOfBin[i] = -1;
                if (histogram[i] == 0) continue;
                int j = i;
                for (int s = 0; s < HueBins; s++)
                {
                    // highest of the left neighbour, the bin itself and the right neighbour; the first one wins a tie
                    int next = (j + HueBins - 1) % HueBins;
                    if (smoothed[j] > smoothed[next]) next = j;
                    if (smoothed[(j + 1) % HueBins] > smoothed[next]) next = (j + 1) % HueBins;
                    if (next == j || smoothed[next] <= smoothed[j]) break;
                    j = next;
                }
                peakOfBin[i] = j;
            }

            // 4. one stroke per peak with enough pixels: mean colour, name of the mean hue, whole degrees covered
            double minPixels = Math.Max(0.5 * r0, 0.02 * coloured.Count);
            void AddStroke(List<int> pixels, string shadeName, double shadeFrom, double shadeTo)
            {
                long sumBlue = 0;
                long sumGreen = 0;
                long sumRed = 0;
                double sumCos = 0.0;
                double sumSin = 0.0;
                int count = pixels.Count;
                HashSet<int> degrees = new HashSet<int>();
                foreach (int index in pixels)
                {
                    sumBlue += bgr[3 * index];
                    sumGreen += bgr[3 * index + 1];
                    sumRed += bgr[3 * index + 2];
                    double hue = hsvValues[3 * index] * 2 * (Math.PI / 180.0);
                    sumCos += Math.Cos(hue);
                    sumSin += Math.Sin(hue);
                    double x = cx + (x0 + index % width - cx) / ax;
                    double azimuth = Math.Atan2(x - cx, cy - (y0 + index / width)) * (180.0 / Math.PI);
                    degrees.Add((int)((azimuth < 0) ? azimuth + 360.0 : azimuth));
                }
                if (count < minPixels) return;
                double meanHue = Math.Atan2(sumSin / count, sumCos / count) * (180.0 / Math.PI);
                meanHue = ((meanHue < 0) ? meanHue + 360.0 : meanHue) / 2.0;
                strokes.Add(new ColourStroke
                {
                    Name = shadeName + HueNames.First(h => meanHue < h.Limit).Name,
                    MeanRgb = new int[] { (int)Math.Round((double)sumRed / count), (int)Math.Round((double)sumGreen / count), (int)Math.Round((double)sumBlue / count) },
                    PixelCount = count,
                    AngularCoverage = degrees.Count / 360.0,
                    ShadeFrom = shadeFrom,
                    ShadeTo = shadeTo,
                });
            }

            // 5. a peak is one stroke, or two when its hue holds a bright and a dark line
            int reach = Math.Max(2, (int)Math.Ceiling(lineWidth));
            foreach (int peak in peakOfBin.Where(p => p >= 0).Distinct().OrderBy(p => p))
            {
                List<int> pixels = coloured.Where(index => peakOfBin[hsvValues[3 * index] / 5] == peak).ToList();
                double[] shades = pixels.Select(index => NumericHelpers.Shade(bgr[3 * index], bgr[3 * index + 1], bgr[3 * index + 2])).ToArray();
                double? limit = ShadeLimit(pixels, shades, width, box.Rows, minPixels, reach);
                if (limit == null)
                {
                    AddStroke(pixels, string.Empty, 0.0, 256.0);
                    continue;
                }
                AddStroke(pixels.Where((index, n) => shades[n] < limit).ToList(), "dark ", 0.0, limit.Value);
                AddStroke(pixels.Where((index, n) => shades[n] >= limit).ToList(), string.Empty, limit.Value, 256.0);
            }
            return strokes.OrderByDescending(s => s.PixelCount).ToList();
        }
        #endregion

        #region Helper Function (Shade Limit)
        /// <summary>
        /// the shade that parts a bright and a dark line of the same hue, or null when the hue holds one line only. two lines: the
        /// shades fall into two groups (Otsu's threshold) that lie well apart, both groups have enough pixels, and most pixels of
        /// each group lie away from the other group. the darker pixels of a single line sit on it, where it crosses the grid.
        /// pixels = indices into the box of the given width and height, shades = their shade
        /// </summary>
        private static double? ShadeLimit(List<int> pixels, double[] shades, int width, int height, double minPixels, int reach)
        {
            const double MinGap = 60.0;      // the mean shades of the two groups are at least this far apart
            const double MinAwayShare = 0.5; // of each group, the share of pixels with no pixel of the other group within reach

            // 1. the threshold between the two groups
            byte[] levels = shades.Select(shade => (byte)Math.Min(shade, 255.0)).ToArray();
            if (levels.Length == 0) return null;
            using Mat column = new Mat(levels.Length, 1, MatType.CV_8UC1);
            using Mat binary = new Mat();
            Marshal.Copy(levels, 0, column.Data, levels.Length);
            double limit = Cv2.Threshold(src: column, dst: binary, thresh: 0, maxval: 255, type: ThresholdTypes.Binary | ThresholdTypes.Otsu) + 1;

            // 2. both groups large enough and well apart
            List<int> dark = pixels.Where((index, n) => shades[n] < limit).ToList();
            List<int> bright = pixels.Where((index, n) => shades[n] >= limit).ToList();
            if (dark.Count < minPixels || bright.Count < minPixels) return null;
            double gap = shades.Where(shade => shade >= limit).Average() - shades.Where(shade => shade < limit).Average();
            if (gap < MinGap) return null;

            // 3. two lines of their own, not one line and its darker pixels
            bool isApart = AwayShare(dark, bright, width, height, reach) >= MinAwayShare && AwayShare(bright, dark, width, height, reach) >= MinAwayShare;
            return isApart ? limit : null;
        }
        #endregion

        #region Helper Function (Away Share)
        /// <summary>
        /// the share of the group's pixels that have no pixel of the other group within reach pixels (a square round the pixel)
        /// </summary>
        private static double AwayShare(List<int> group, List<int> other, int width, int height, int reach)
        {
            bool[] isOther = new bool[width * height];
            foreach (int index in other)
            {
                isOther[index] = true;
            }
            int away = 0;
            foreach (int index in group)
            {
                int x = index % width;
                int y = index / width;
                bool isNear = false;
                for (int ny = Math.Max(0, y - reach); ny <= Math.Min(height - 1, y + reach) && !isNear; ny++)
                {
                    for (int nx = Math.Max(0, x - reach); nx <= Math.Min(width - 1, x + reach) && !isNear; nx++)
                    {
                        isNear = isOther[ny * width + nx];
                    }
                }
                if (!isNear) away++;
            }
            return (double)away / group.Count;
        }
        #endregion

        #region Helper Function (Build Calibration)
        /// <summary>
        /// calibration, warnings and colour strokes from a geometry in pixels of the image as given (port of calibrate._raster_result,
        /// without the origin cross-check and the shifted-dB check)
        /// </summary>
        private static GridCalibration BuildCalibration(Mat imageBgr, Geometry geometry, int factor, List<string> warnings)
        {
            const double BorderMargin = 6.0;      // outer ring closer than this to the image border (px) -> "may be cut off"
            const double OuterSearchFactor = 1.3; // ring-like ink between 1.0 and 1.3 x the outer radius -> "an outer ring may be missing"
            const double FullyVisible = 0.995;    // outer ink seen on less of its circumference runs out of the image

            // 1. centre in continuous coordinates, rings outermost first; the lattice phase is a rotation only on a regular lattice
            List<RingFit> fits = geometry.Fits;
            SpokeLattice spokes = geometry.Spokes;
            double r0 = fits[0].R0;
            double ax = geometry.Ax;
            double aspect = geometry.Aspect;
            GridCalibration calibration = new GridCalibration
            {
                Found = true,
                CentreX = geometry.Cx + 0.5,
                CentreY = geometry.Cy + 0.5,
                AspectXOverY = aspect,
                RotationDeg = spokes.Regular ? spokes.PhaseDeg : 0.0,
                SpokeCount = spokes.Count,
                SpokeStepDeg = spokes.StepDeg,
                SpokesRegular = spokes.Regular,
                SpokeAnglesDeg = spokes.AnglesDeg,
                RingInkBeyondOuter = geometry.OuterInk,
                UpscaleFactor = factor,
                Warnings = warnings,
            };
            List<double> meanRadii = new List<double>();
            foreach (RingFit fit in fits)
            {
                calibration.RingRadiiY.Add(fit.R0);
                calibration.RingRadiiX.Add(fit.R0 * ax);
                calibration.RingLineWidths.Add(fit.LineWidth);
                meanRadii.Add(fit.R0 * (1 + ax) / 2);
            }
            (calibration.ScaleHypothesis, calibration.RingValuesDb) = ClassifyScale(meanRadii);

            // 2. shape warnings
            if (Math.Abs((aspect - 1) * r0) > 1.0)
            {
                warnings.Add(FormattableString.Invariant($"rings are ellipses: the x/y scales differ by a factor {aspect:F4} ({(aspect - 1) * r0:F1} px at the outer ring); map x -> cx + (x - cx) / aspect before reading the curve"));
            }
            if (Math.Abs(geometry.SkewPx) > 1.0)
            {
                warnings.Add(FormattableString.Invariant($"rings are slanted ellipses ({Math.Abs(geometry.SkewPx):F1} px at the outer ring), as from a rotated and stretched scan; this is not corrected"));
            }
            if (spokes.Regular && Math.Abs(spokes.PhaseDeg) >= 0.15)
            {
                warnings.Add(FormattableString.Invariant($"grid appears rotated by {spokes.PhaseDeg:F2} deg (known only within the {spokes.StepDeg:F1} deg spoke step)"));
            }
            if (!spokes.Regular)
            {
                warnings.Add($"spokes not found on a regular lattice (detected {spokes.DetectedCount})");
            }
            if (fits.Count < 3)
            {
                warnings.Add($"only {fits.Count} ring(s) detected: the radial scale cannot be worked out from the geometry");
            }

            // 3. plot cut off by the image border, or an outer ring the ring search missed
            double margin = Math.Min(Math.Min(calibration.CentreX - ax * r0, imageBgr.Cols - calibration.CentreX - ax * r0),
                                     Math.Min(calibration.CentreY - r0, imageBgr.Rows - calibration.CentreY - r0));
            List<OuterRingInk> partial = geometry.OuterInk.Where(o => o.VisibleFraction < FullyVisible).ToList();
            List<OuterRingInk> near = geometry.OuterInk.Where(o => o.VisibleFraction >= FullyVisible && o.Radius <= OuterSearchFactor * r0).ToList();
            if (partial.Count > 0)
            {
                warnings.Add($"{WarnCutOff}: ring arcs continue outside the outermost complete ring and run out of the image (radius {RadiusList(partial)} px)");
            }
            else if (margin < BorderMargin)
            {
                warnings.Add(FormattableString.Invariant($"{WarnCutOff}: it lies only {Math.Max(margin, 0.0):F1} px from the image border"));
            }
            if (near.Count > 0)
            {
                warnings.Add($"{WarnRingMissing}: ring-like ink found outside the outermost detected ring (radius {RadiusList(near)} px)");
            }

            // 4. coloured strokes, on the image as given
            calibration.ColourStrokes = ColourCandidates(imageBgr, geometry.Cx, geometry.Cy, r0, fits[0].LineWidth, ax);
            return calibration;
        }
        #endregion

        #region Helper Function (Radius List)
        /// <summary>
        /// "262, 270": the radii of outer-ink arcs for a warning
        /// </summary>
        private static string RadiusList(List<OuterRingInk> inks)
        {
            return string.Join(", ", inks.Select(o => o.Radius.ToString("F0", CultureInfo.InvariantCulture)));
        }
        #endregion

        #region Helper Function (Scale Down)
        /// <summary>
        /// geometry measured on a k times enlarged image -> pixels of the original image, for the values used afterwards
        /// (port of calibrate._rescale_geometry)
        /// </summary>
        private static void ScaleDown(Geometry geometry, int k)
        {
            geometry.Cx = (geometry.Cx + 0.5) / k - 0.5;
            geometry.Cy = (geometry.Cy + 0.5) / k - 0.5;
            geometry.SkewPx /= k;
            foreach (RingFit fit in geometry.Fits)
            {
                fit.R0 /= k;
                fit.LineWidth /= k;
            }
            foreach (OuterRingInk ink in geometry.OuterInk)
            {
                ink.Radius /= k;
            }
        }
        #endregion

        #region Helper Function (Upscale Factor)
        /// <summary>
        /// integer enlargement that brings the outer radius to about 500 px, at most 6 and at most 40 million pixels (port of calibrate._upscale_factor)
        /// </summary>
        private static int UpscaleFactor(double rOuter, int rows, int cols)
        {
            const double TargetRadius = 500.0;
            const double MaxPixels = 40e6;

            int k = Math.Min(6, (int)Math.Ceiling(TargetRadius / rOuter));
            while (k > 1 && (double)rows * cols * k * k > MaxPixels) k--;
            return Math.Max(k, 1);
        }
        #endregion

        #region Helper Function (Radius To Border)
        /// <summary>
        /// largest ring radius (vertical semi-axis) about (cx, cy) whose samples all stay inside the image
        /// </summary>
        private static double RadiusToBorder(Mat image, double cx, double cy, double ax)
        {
            return Math.Min(Math.Min(cx / ax, cy), Math.Min((image.Cols - 1 - cx) / ax, image.Rows - 1 - cy));
        }
        #endregion

        #region Helper Function (Radius Axis)
        /// <summary>
        /// float32 radii rMin, rMin + step, ... below rMax, at least two (the radius axis of calibrate.polar_unwrap, np.arange)
        /// </summary>
        private static float[] RadiusAxis(double rMin, double rMax, double step)
        {
            int count = (int)Math.Ceiling((Math.Max(rMax, rMin + 1e-3) - rMin) / step);
            if (count < 2) return new float[] { (float)rMin, (float)(rMin + step) };
            float first = (float)rMin;
            float delta = (float)(rMin + step) - first; // np.arange fills float32 values as first + i * delta
            float[] radii = new float[count];
            for (int i = 0; i < count; i++) radii[i] = first + i * delta;
            return radii;
        }
        #endregion

        #region Helper Function (Polar Maps)
        /// <summary>
        /// sampling positions of the polar unwrap: row = compass angle (0 = up, clockwise), column = radius;
        /// x = cx + aspect * r * sin(theta), y = cy - r * cos(theta)
        /// </summary>
        private static (float[] MapX, float[] MapY) PolarMaps(double cx, double cy, double aspect, float[] radii, int angleCount)
        {
            int n = radii.Length;
            float[] mapX = new float[angleCount * n];
            float[] mapY = new float[angleCount * n];
            for (int a = 0; a < angleCount; a++)
            {
                double theta = a * (2 * Math.PI / angleCount);
                double sin = Math.Sin(theta);
                double cos = Math.Cos(theta);
                for (int i = 0; i < n; i++)
                {
                    mapX[a * n + i] = (float)(cx + aspect * (sin * radii[i]));
                    mapY[a * n + i] = (float)(cy - cos * radii[i]);
                }
            }
            return (mapX, mapY);
        }
        #endregion

        #region Helper Function (Polar Unwrap)
        /// <summary>
        /// image sampled bilinearly at the polar maps, row-major [angle * radii + radius]; outside the image -> borderValue
        /// (port of calibrate.polar_unwrap)
        /// </summary>
        private static float[] PolarUnwrap(Mat image, double cx, double cy, double aspect, float[] radii, int angleCount, double borderValue)
        {
            (float[] mapX, float[] mapY) = PolarMaps(cx, cy, aspect, radii, angleCount);
            using Mat matX = new Mat(angleCount, radii.Length, MatType.CV_32FC1);
            using Mat matY = new Mat(angleCount, radii.Length, MatType.CV_32FC1);
            using Mat polar = new Mat();
            Marshal.Copy(mapX, 0, matX.Data, mapX.Length);
            Marshal.Copy(mapY, 0, matY.Data, mapY.Length);
            Cv2.Remap(src: image, dst: polar, map1: matX, map2: matY, interpolation: InterpolationFlags.Linear, borderMode: BorderTypes.Constant, borderValue: new Scalar(borderValue));
            float[] values = new float[mapX.Length];
            Marshal.Copy(polar.Data, values, 0, values.Length);
            return values;
        }
        #endregion

        #region Helper Function (Angular Mean)
        /// <summary>
        /// mean darkness over all angles at every radius: the angular-mean radial profile
        /// </summary>
        private static double[] AngularMean(Mat image, double cx, double cy, double aspect, float[] radii, int angleCount)
        {
            float[] polar = PolarUnwrap(image, cx, cy, aspect, radii, angleCount, 0.0);
            int n = radii.Length;
            double[] profile = new double[n];
            for (int a = 0; a < angleCount; a++)
            {
                for (int i = 0; i < n; i++) profile[i] += polar[a * n + i];
            }
            for (int i = 0; i < n; i++) profile[i] /= angleCount;
            return profile;
        }
        #endregion

        #region Helper Function (Find Peaks)
        /// <summary>
        /// local maxima (a flat top counts once, at its middle) filtered by height, then distance (higher peaks first), then prominence,
        /// in that order like scipy.signal.find_peaks. returns (index, prominence) in ascending index
        /// </summary>
        private static List<(int Index, double Prominence)> FindPeaks(double[] x, double minHeight, int distance, double minProminence)
        {
            // 1. local maxima at least minHeight high
            List<int> peaks = new List<int>();
            int i = 1;
            while (i < x.Length - 1)
            {
                if (x[i - 1] < x[i])
                {
                    int ahead = i + 1;
                    while (ahead < x.Length - 1 && x[ahead] == x[i]) ahead++;
                    if (x[ahead] < x[i])
                    {
                        if (x[(i + ahead - 1) / 2] >= minHeight) peaks.Add((i + ahead - 1) / 2);
                        i = ahead;
                    }
                }
                i++;
            }

            // 2. distance: from the highest peak down, each kept peak removes its neighbours closer than distance
            bool[] keep = Enumerable.Repeat(true, peaks.Count).ToArray();
            foreach (int j in Enumerable.Range(0, peaks.Count).OrderBy(k => x[peaks[k]]).Reverse())
            {
                if (!keep[j]) continue;
                for (int k = j - 1; k >= 0 && peaks[j] - peaks[k] < distance; k--) keep[k] = false;
                for (int k = j + 1; k < peaks.Count && peaks[k] - peaks[j] < distance; k++) keep[k] = false;
            }

            // 3. prominence: height above the higher of the lowest points on both sides before higher ground
            List<(int Index, double Prominence)> result = new List<(int Index, double Prominence)>();
            for (int j = 0; j < peaks.Count; j++)
            {
                if (!keep[j]) continue;
                int p = peaks[j];
                double leftMin = x[p];
                for (int k = p; k >= 0 && x[k] <= x[p]; k--) leftMin = Math.Min(leftMin, x[k]);
                double rightMin = x[p];
                for (int k = p; k < x.Length && x[k] <= x[p]; k++) rightMin = Math.Min(rightMin, x[k]);
                double prominence = x[p] - Math.Max(leftMin, rightMin);
                if (prominence >= minProminence) result.Add((p, prominence));
            }
            return result;
        }
        #endregion

        #region Helper Function (Gaussian Smooth)
        /// <summary>
        /// 1-D Gaussian smoothing, kernel radius 4 sigma, mirrored at the ends (port of scipy.ndimage.gaussian_filter1d, mode "reflect")
        /// </summary>
        private static double[] GaussianSmooth(double[] values, double sigma)
        {
            // 1. normalised kernel
            int radius = (int)(4.0 * sigma + 0.5);
            double[] kernel = new double[2 * radius + 1];
            for (int k = -radius; k <= radius; k++) kernel[k + radius] = Math.Exp(-0.5 / (sigma * sigma) * (k * k));
            double total = kernel.Sum();
            for (int k = 0; k < kernel.Length; k++) kernel[k] /= total;

            // 2. weighted sum, indices beyond an end mirrored back (d c b a | a b c d | d c b a)
            int n = values.Length;
            double[] smoothed = new double[n];
            for (int i = 0; i < n; i++)
            {
                for (int k = -radius; k <= radius; k++)
                {
                    int j = i + k;
                    while (j < 0 || j >= n) j = (j < 0) ? -j - 1 : 2 * n - j - 1; // a kernel longer than the profile mirrors more than once
                    smoothed[i] += kernel[k + radius] * values[j];
                }
            }
            return smoothed;
        }
        #endregion
    }
}
