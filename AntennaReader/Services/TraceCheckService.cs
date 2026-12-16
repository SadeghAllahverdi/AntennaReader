using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using AntennaReader.Models;
using OpenCvSharp;

namespace AntennaReader.Services
{
    /// <summary>
    /// Checks a traced curve against the curve ink and the grid: where might it be wrong, and should the user be asked before it is saved?
    /// Reduced port of engine/antenna_engine/checks.py, in the working frame of CurveTracerService (masks are [y * size + x]).
    /// Kept: ink the path does not cover, ring lock, null tips and the share of the path over no curve ink; left out is what the user cannot
    /// correct with the mouse. Blind spot: dark curve ink along a grid line counts as grid.
    /// </summary>
    public static class TraceCheckService
    {
        #region Attributes
        private const int ColumnCount = CurveTracerService.ColumnCount;
        private const int PerDegree = ColumnCount / 360;
        private const double CentreStrokeWidths = 3.0; // this close to the centre, where lobes meet, ink says nothing
        // a connected piece of curve ink the path does not cover: inside or outside the path, its length in working px, the whole degrees
        // it spans, and the degree of each of its pixels that lies far from the path
        private record InkPiece(bool IsInside, double Length, HashSet<int> Degrees, List<int> FarDegrees);
        #endregion

        #region Helper Function (Check Trace)
        /// <summary>
        /// doubtful sectors and blockers of a trace on its preparation (port of checks.audit_trace). a degree the user drew with the
        /// pen is not doubtful: there the user has said where the curve goes
        /// </summary>
        public static TraceCheck CheckTrace(TracePreparation preparation, TraceResult trace)
        {
            const double MaxUncoveredShare = 0.05; // of the path length
            const double MaxOffInkShare = 0.25;    // of the circle

            // 1. the checks, each flags whole degrees
            (float[] distance, double pathLength) = PathDistance(preparation, trace);
            double strokeWidth = StrokeWidth(preparation, distance);
            List<InkPiece> pieces = UncoveredPieces(preparation, trace, distance, strokeWidth);
            List<(int From, int Length)> ringLocks = RingLocks(preparation, trace, pieces, strokeWidth);
            bool[] inside = new bool[360];
            bool[] outside = new bool[360];
            bool[] ringLock = new bool[360];
            bool[] nullTip = new bool[360];
            foreach (InkPiece piece in pieces)
            {
                foreach (int degree in piece.Degrees)
                {
                    (piece.IsInside ? inside : outside)[degree] = true;
                }
            }
            foreach ((int from, int length) in ringLocks)
            {
                for (int i = 0; i < length; i++)
                {
                    ringLock[(from + i) % 360] = true;
                }
            }
            foreach (int degree in UnconfirmedNulls(trace))
            {
                nullTip[degree] = true;
            }

            // 2. neighbouring flagged degrees -> one sector with every reason in it
            TraceCheck check = new TraceCheck();
            (bool[] Degrees, string Phrase)[] reasons =
            {
                (inside, "curve ink inside the curve, probably a deeper null: drag the curve to its tip"),
                (outside, "curve ink outside the curve, probably a missed lobe: drag the curve onto it"),
                (ringLock, "the curve runs along a grid ring although its ink is elsewhere: drag it onto the ink"),
                (nullTip, "a null: check that the curve reaches its tip"),
            };
            bool[] flagged = Enumerable.Range(0, 360)
                .Select(degree => !trace.DrawnRadii.ContainsKey(degree * PerDegree) && reasons.Any(reason => reason.Degrees[degree]))
                .ToArray();
            foreach ((int from, int length) in CircularRuns(flagged))
            {
                IEnumerable<int> degrees = Enumerable.Range(from, length).Select(degree => degree % 360);
                IEnumerable<string> phrases = reasons.Where(reason => degrees.Any(degree => reason.Degrees[degree])).Select(reason => reason.Phrase);
                int to = (from + length - 1) % 360;
                string where = (length == 1) ? $"{from}°" : $"{from}° to {to}°";
                check.Sectors.Add((from, to, $"{where}: {string.Join("; ", phrases)}"));
            }

            // 3. blockers
            double uncoveredShare = pieces.Sum(piece => piece.Length) / pathLength;
            if (uncoveredShare > MaxUncoveredShare)
            {
                check.Blockers.Add($"Curve ink as long as {100 * uncoveredShare:0} % of the traced curve was not followed. Part of the curve may be missing, or it is the wrong line.");
            }
            foreach ((int from, int length) in ringLocks)
            {
                check.Blockers.Add($"Between {from}° and {(from + length - 1) % 360}° the curve runs along a grid ring although its ink is elsewhere.");
            }
            double offInkShare = OffInkShare(preparation, trace, strokeWidth);
            if (offInkShare > MaxOffInkShare)
            {
                check.Blockers.Add($"{100 * offInkShare:0} % of the curve lies on no ink. It may be the wrong line, or the image shows no such line.");
            }
            return check;
        }
        #endregion

        #region Helper Function (Path Distance)
        /// <summary>
        /// distance of every working pixel from the traced path, and the length of the path (port of checks._render_path). the path is the
        /// closed line through the 0.1 deg radii, with a stem down to the deepest radius where a null tip is reached within one column; a
        /// stem counts twice, down and back up
        /// </summary>
        private static (float[] Distance, double Length) PathDistance(TracePreparation preparation, TraceResult trace)
        {
            const int Shift = 4;              // fractional bits of the drawn coordinates
            const double MinStemPx = 0.5;     // shorter stems are not drawn, original px

            // 1. the closed line
            int size = 2 * preparation.Half;
            Point2d[] path = new Point2d[ColumnCount];
            for (int j = 0; j < ColumnCount; j++)
            {
                path[j] = WorkingPoint(preparation, trace.RadiiDense[j], j);
            }
            double length = 0.0;
            for (int j = 0; j < ColumnCount; j++)
            {
                length += path[j].DistanceTo(path[(j + 1) % ColumnCount]);
            }
            using Mat drawn = new Mat(size, size, MatType.CV_8UC1, Scalar.White);
            Cv2.Polylines(img: drawn, pts: new[] { path.Select(Fixed) }, isClosed: true, color: Scalar.Black, thickness: 1, lineType: LineTypes.Link8, shift: Shift);

            // 2. the stems
            for (int degree = 0; degree < 360; degree++)
            {
                int column = Enumerable.Range(-PerDegree / 2, PerDegree + 1)
                    .Select(offset => NumericHelpers.Mod(degree * PerDegree + offset, ColumnCount)).MinBy(j => trace.RadiiDense[j]);
                if (trace.RadiiMin[degree] >= trace.RadiiDense[column] - MinStemPx) continue;
                Point2d tip = WorkingPoint(preparation, trace.RadiiMin[degree], column);
                Cv2.Line(img: drawn, pt1: Fixed(path[column]), pt2: Fixed(tip), color: Scalar.Black, thickness: 1, lineType: LineTypes.Link8, shift: Shift);
                length += 2.0 * path[column].DistanceTo(tip);
            }

            // 3. distance to the drawn pixels
            using Mat distanceMat = new Mat();
            Cv2.DistanceTransform(src: drawn, dst: distanceMat, distanceType: DistanceTypes.L2, maskSize: DistanceTransformMasks.Precise);
            float[] distance = new float[size * size];
            Marshal.Copy(distanceMat.Data, distance, 0, distance.Length);
            return (distance, length);

            Point Fixed(Point2d point)
            {
                return new Point((int)Math.Round(point.X * (1 << Shift)), (int)Math.Round(point.Y * (1 << Shift)));
            }
        }
        #endregion

        #region Helper Function (Working Point)
        /// <summary>
        /// position of a radius (original px) at a column in the working frame, OpenCV pixel-centre coordinates
        /// </summary>
        private static Point2d WorkingPoint(TracePreparation preparation, double radius, int column)
        {
            double angle = column * 2 * Math.PI / ColumnCount;
            double r = radius * preparation.UpscaleFactor;
            return new Point2d(preparation.Half + r * Math.Sin(angle) - 0.5, preparation.Half - r * Math.Cos(angle) - 0.5);
        }
        #endregion

        #region Helper Function (Stroke Width)
        /// <summary>
        /// stroke width of the ink next to the path, at least the width of all ink and at most three times that: the curve can be thicker
        /// than the grid lines that are left in the ink (port of checks._measured_stroke_width)
        /// </summary>
        private static double StrokeWidth(TracePreparation preparation, float[] distance)
        {
            const double NearStrokeWidths = 3.0; // ink within this many stroke widths ...
            const double NearPx = 2.0;           // ... plus this of the path is next to it, original px
            const double MinLength = 20.0;       // less ink than this many stroke widths of length -> not measured
            const double MaxFactor = 3.0;

            double all = preparation.StrokeWidth;
            byte[] near = new byte[distance.Length];
            for (int i = 0; i < near.Length; i++)
            {
                if (preparation.Ink[i] && distance[i] <= NearStrokeWidths * all + NearPx * preparation.UpscaleFactor) near[i] = 255;
            }
            if (near.Count(value => value != 0) < MinLength * all) return all;
            return Math.Clamp(CurveTracerService.StrokeWidth(near, 2 * preparation.Half), all, MaxFactor * all);
        }
        #endregion

        #region Helper Function (Uncovered Pieces)
        /// <summary>
        /// connected pieces of curve ink away from the path and longer than three stroke widths (port of checks._unexplained_components;
        /// the length is the area / stroke width, at least the diagonal of the bounding box, instead of the skeleton length; Python loses
        /// the thin scraps when it samples the ink back to the original image)
        /// </summary>
        private static List<InkPiece> UncoveredPieces(TracePreparation preparation, TraceResult trace, float[] distance, double strokeWidth)
        {
            const double CoverMarginPx = 1.5;      // ink within half a stroke width plus this of the path is covered, original px
            const double FarStrokeWidths = 3.0;    // ink farther than this from the path is far
            const double MinStrokeWidths = 3.0;    // shorter pieces are left out ...
            const double MinThickness = 0.5;       // ... and thinner ones, mean thickness in stroke widths: scraps of grid and text

            // 1. curve ink the path does not cover, for a dark curve without the grid and the hub
            int half = preparation.Half;
            int size = 2 * half;
            double covered = 0.5 * strokeWidth + CoverMarginPx * preparation.UpscaleFactor;
            double minRadius = Math.Max(CentreStrokeWidths * strokeWidth, preparation.IsDark ? HubRadius(preparation) : 0.0);
            byte[] uncovered = new byte[size * size];
            for (int i = 0; i < uncovered.Length; i++)
            {
                if (!preparation.Ink[i] || distance[i] <= covered) continue;
                (double radius, double azimuthDeg) = Polar(i);
                if (radius < minRadius || (preparation.IsDark && IsOnGrid(preparation, radius, azimuthDeg))) continue;
                uncovered[i] = 255;
            }

            // 2. its pieces
            (int count, int[] labels, int[] stats) = NumericHelpers.Components(uncovered, size);
            List<int>[] pixels = new List<int>[count];
            for (int label = 0; label < count; label++)
            {
                pixels[label] = new List<int>();
            }
            for (int i = 0; i < labels.Length; i++)
            {
                if (labels[i] > 0) pixels[labels[i]].Add(i);
            }

            // 3. the long ones
            List<InkPiece> pieces = new List<InkPiece>();
            for (int label = 1; label < count; label++)
            {
                double width = stats[label * 5 + (int)ConnectedComponentsTypes.Width];
                double height = stats[label * 5 + (int)ConnectedComponentsTypes.Height];
                double length = Math.Max(pixels[label].Count / strokeWidth, Math.Sqrt(width * width + height * height));
                if (length <= MinStrokeWidths * strokeWidth || pixels[label].Count / length < MinThickness * strokeWidth) continue;
                List<double> offsets = new List<double>();
                HashSet<int> degrees = new HashSet<int>();
                List<int> farDegrees = new List<int>();
                foreach (int i in pixels[label])
                {
                    (double radius, double azimuthDeg) = Polar(i);
                    int degree = (int)Math.Round(azimuthDeg) % 360;
                    offsets.Add(radius - preparation.UpscaleFactor * RadiusAt(trace.RadiiDense, azimuthDeg));
                    degrees.Add(degree);
                    if (distance[i] > FarStrokeWidths * strokeWidth) farDegrees.Add(degree);
                }
                pieces.Add(new InkPiece(NumericHelpers.Percentile(offsets.ToArray(), 50.0) < 0, length, degrees, farDegrees));
            }
            return pieces;

            // radius in working px and azimuth of a pixel
            (double Radius, double AzimuthDeg) Polar(int i)
            {
                double dx = i % size + 0.5 - half;
                double dy = i / size + 0.5 - half;
                double azimuthDeg = Math.Atan2(dx, -dy) * 180.0 / Math.PI;
                return (Math.Sqrt(dx * dx + dy * dy), (azimuthDeg < 0) ? azimuthDeg + 360.0 : azimuthDeg);
            }
        }
        #endregion

        #region Helper Function (Is On Grid)
        /// <summary>
        /// does a point of the working frame lie on a detected ring or spoke? (port of checks._grid_band)
        /// </summary>
        private static bool IsOnGrid(TracePreparation preparation, double radius, double azimuthDeg)
        {
            const double GridMarginPx = 1.5; // half the line width plus this, original px

            GridCalibration calibration = preparation.Calibration;
            int k = preparation.UpscaleFactor;
            for (int i = 0; i < calibration.RingRadiiY.Count; i++)
            {
                if (Math.Abs(radius - k * calibration.RingRadiiY[i]) <= k * (0.5 * calibration.RingLineWidths[i] + GridMarginPx)) return true;
            }
            double spokeDistance = 0.5 * GridLineWidth(preparation) + k * GridMarginPx;
            foreach (double angle in calibration.SpokeAnglesDeg)
            {
                double difference = NumericHelpers.AngleDifference(azimuthDeg, angle - calibration.RotationDeg);
                if (difference < 90.0 && radius * Math.Sin(difference * Math.PI / 180.0) <= spokeDistance) return true;
            }
            return false;
        }
        #endregion

        #region Helper Function (Grid Line Width)
        /// <summary>
        /// median line width of the rings in working px
        /// </summary>
        private static double GridLineWidth(TracePreparation preparation)
        {
            return preparation.UpscaleFactor * NumericHelpers.Percentile(preparation.Calibration.RingLineWidths.ToArray(), 50.0);
        }
        #endregion

        #region Helper Function (Hub Radius)
        /// <summary>
        /// radius inside which the spokes merge into a solid hub, working px
        /// </summary>
        private static double HubRadius(TracePreparation preparation)
        {
            return preparation.Calibration.SpokeCount * GridLineWidth(preparation) / Math.PI;
        }
        #endregion

        #region Helper Function (Radius At)
        /// <summary>
        /// radius of the path at an azimuth, linear between the 0.1 deg samples
        /// </summary>
        private static double RadiusAt(double[] radiiDense, double azimuthDeg)
        {
            double column = azimuthDeg * PerDegree;
            int below = (int)Math.Floor(column);
            double t = column - below;
            return (1 - t) * radiiDense[below % ColumnCount] + t * radiiDense[(below + 1) % ColumnCount];
        }
        #endregion

        #region Helper Function (Ring Locks)
        /// <summary>
        /// runs of at least 5 deg where the path stays on one detected ring while uncovered curve ink lies far from it (port of
        /// checks._ring_lock_runs)
        /// </summary>
        private static List<(int From, int Length)> RingLocks(TracePreparation preparation, TraceResult trace, List<InkPiece> pieces, double strokeWidth)
        {
            const double TolerancePx = 1.0;        // original px
            const int MinDegrees = 5;
            const double MinFarStrokeWidths = 3.0; // at least this many stroke widths of far pixels on those degrees

            List<(int From, int Length)> locks = new List<(int From, int Length)>();
            foreach (double ring in preparation.Calibration.RingRadiiY)
            {
                bool[] onRing = Enumerable.Range(0, 360).Select(degree => Enumerable.Range(-PerDegree / 2, PerDegree)
                    .All(offset => Math.Abs(trace.RadiiDense[NumericHelpers.Mod(degree * PerDegree + offset, ColumnCount)] - ring) <= TolerancePx)).ToArray();
                foreach ((int from, int length) in CircularRuns(onRing))
                {
                    if (length < MinDegrees) continue;
                    int farPixels = pieces.Sum(piece => piece.FarDegrees.Count(degree => NumericHelpers.Mod(degree - from, 360) < length));
                    if (farPixels >= MinFarStrokeWidths * strokeWidth) locks.Add((from, length));
                }
            }
            return locks;
        }
        #endregion

        #region Helper Function (Unconfirmed Nulls)
        /// <summary>
        /// whole degrees of sharp nulls and automatic tips that no anchor of the user sits on (port of checks._null_minima)
        /// </summary>
        private static List<int> UnconfirmedNulls(TraceResult trace)
        {
            const double MaxFlankDeg = 20.0; // both flanks of a null run within this angle of the radius
            const int WindowDeg = 3;         // a null is the deepest point within +-this
            const double ConfirmDeg = 1.0;   // an anchor this close to the tip ...
            const double ConfirmPx = 1.0;    // ... and this close to its radius confirms it, original px

            // 1. sharp minima, the deepest of neighbouring ones, and the automatic tips
            double[] profile = trace.RadiiMin;
            List<int> nulls = new List<int>();
            foreach (int degree in Enumerable.Range(0, 360).OrderBy(degree => profile[degree]))
            {
                bool isLowest = Enumerable.Range(-WindowDeg, 2 * WindowDeg + 1).All(offset => profile[degree] <= profile[NumericHelpers.Mod(degree + offset, 360)] + 1e-9);
                bool isSharp = isLowest && FlankAngle(profile, degree, -1) <= MaxFlankDeg && FlankAngle(profile, degree, 1) <= MaxFlankDeg;
                if (isSharp && nulls.All(other => NumericHelpers.AngleDifference(degree, other) > WindowDeg)) nulls.Add(degree);
            }
            nulls.AddRange(trace.Tips.Where(tip => tip.Source == TipSource.Auto).Select(tip => (int)Math.Round(tip.AzimuthDeg) % 360));

            // 2. without those an anchor sits on
            return nulls.Where(degree => !trace.Anchors.Any(anchor => NumericHelpers.AngleDifference(anchor.AzimuthDeg, degree) <= ConfirmDeg &&
                                                                      Math.Abs(anchor.RadiusPx - profile[degree]) <= ConfirmPx)).ToList();
        }
        #endregion

        #region Helper Function (Flank Angle)
        /// <summary>
        /// smallest angle between the curve and the radius on one flank of a minimum (port of checks._flank_angle)
        /// </summary>
        private static double FlankAngle(double[] profile, int degree, int direction)
        {
            const int SpanDeg = 10;     // how far the flank is followed
            const double TopPx = 0.25;  // a fall by more than this -> past the top of the flank

            double smallest = 90.0;
            double previous = profile[degree];
            for (int d = 1; d <= SpanDeg; d++)
            {
                double value = profile[NumericHelpers.Mod(degree + direction * d, 360)];
                if (value < previous - TopPx) break;
                previous = value;
                double rise = value - profile[degree];
                if (rise <= 0) continue;
                double arc = 0.5 * (value + profile[degree]) * d * Math.PI / 180.0;
                smallest = Math.Min(smallest, Math.Atan2(arc, rise) * 180.0 / Math.PI);
            }
            return smallest;
        }
        #endregion

        #region Helper Function (Off Ink Share)
        /// <summary>
        /// share of the columns where no curve ink lies within one pixel of the path; at the centre the curve cannot be seen
        /// </summary>
        private static double OffInkShare(TracePreparation preparation, TraceResult trace, double strokeWidth)
        {
            int size = 2 * preparation.Half;
            int offInk = 0;
            for (int j = 0; j < ColumnCount; j++)
            {
                if (trace.RadiiDense[j] * preparation.UpscaleFactor < CentreStrokeWidths * strokeWidth) continue;
                Point2d point = WorkingPoint(preparation, trace.RadiiDense[j], j);
                int x = (int)Math.Round(point.X);
                int y = (int)Math.Round(point.Y);
                bool isOnInk = Enumerable.Range(y - 1, 3).Any(row => Enumerable.Range(x - 1, 3).Any(column => preparation.Ink[row * size + column]));
                if (!isOnInk) offInk++;
            }
            return (double)offInk / ColumnCount;
        }
        #endregion

        #region Helper Function (Circular Runs)
        /// <summary>
        /// first degree and length of every run of true values round the circle
        /// </summary>
        private static List<(int From, int Length)> CircularRuns(bool[] degrees)
        {
            int shift = NumericHelpers.FirstFalse(degrees);
            return NumericHelpers.Runs(NumericHelpers.Rolled(degrees, shift))
                .Select(run => ((run.Start + shift) % 360, run.End - run.Start)).ToList();
        }
        #endregion
    }
}
