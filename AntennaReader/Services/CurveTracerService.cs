using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using AntennaReader.Models;
using OpenCvSharp;

namespace AntennaReader.Services
{
    /// <summary>
    /// Traces the closed pattern curve of a polar plot, a coloured stroke or the dark line: cost map, closed-path dynamic programme, sub-pixel radius.
    /// Port of engine/antenna_engine/trace.py (trace_curve with null tips, without checks; the grid model of a dark line is in DarkCurveService). Frames:
    /// - straightened: the grid's x/y aspect and rotation removed, centre kept; distance = plot radius in original px, angle = azimuth;
    /// - working: the straightened frame enlarged k times, a square of 2 * half px around the centre, made by one warp;
    /// - polar: column j = azimuth j / 10 deg, row r = radius r working px, stored column by column [j * rows + r].
    /// Every pixel constant is a multiple of the outer radius or of the measured stroke width.
    /// </summary>
    public static class CurveTracerService
    {
        #region Attributes
        internal const int ColumnCount = 3600;     // polar columns of 0.1 deg
        private const double InnerFraction = 0.01; // rows below this * R0 are blocked; anchors are clamped to them
        internal const float CostPaper = 1.0f;     // cost of paper, and outside the image
        internal const float CostOtherInk = 0.30f; // solid grid, other colours, text
        internal const float CostBlob = 0.07f;     // pieces of a dark curve's ink as small as labels
        internal const float CostBridge = 0.05f;   // grid pixels under which a dark curve goes on
        internal const float CostCurve0 = 0.01f;   // curve cost = CostCurve0 + CostCurve1 / dt^2, dt = distance to the stroke edge ...
        internal const float CostCurve1 = 0.03f;   // ... so 0.04 at the edge and less towards the centre line
        internal const double CurveInkCost = CostCurve0 + CostCurve1 + 1e-3; // curve cost at the stroke edge, plus 0.001: at or below it a row is curve ink
        private const int TipMax = 12;             // automatic tip pins per span
        // one solved span: leaves StartColumn at StartRow, arrives at EndRow in EndColumn; entry and exit row of every column it covers
        private readonly record struct SpanPath(int StartColumn, int StartRow, int EndColumn, int EndRow, int[] Columns, int[] EntryRows, int[] ExitRows, double Cost);
        // skimage _fast_skeletonize: removal code of every 8-neighbourhood, index = 1 NW + 2 N + 4 NE + 8 E + 16 SE + 32 S + 64 SW + 128 W;
        // 1 -> removed in the first pass of a round, 2 -> in the second, 3 -> in both
        private static readonly byte[] SkeletonCodes =
        {
            0, 0, 0, 1, 0, 0, 1, 3, 0, 0, 3, 1, 1, 0, 1, 3, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 2, 0, 3, 0, 3, 3,
            0, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 3, 0, 2, 2,
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            2, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 2, 0, 0, 0, 3, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0, 0, 3, 0, 2, 0,
            0, 0, 3, 1, 0, 0, 1, 3, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1,
            3, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            2, 3, 1, 3, 0, 0, 1, 3, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            2, 3, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 3, 3, 0, 1, 0, 0, 0, 0, 2, 2, 0, 0, 2, 0, 0, 0,
        };
        #endregion

        #region Helper Function (Prepare Trace)
        /// <summary>
        /// polar cost map of calibration.ColourStrokes[curveStrokeIndex], or of the dark line for GridCalibration.DarkCurve, in an 8-bit
        /// grey, BGR or BGRA image, made once per image, grid centre and curve; every anchor click reuses it (port of trace._prepare)
        /// </summary>
        public static TracePreparation PrepareTrace(Mat image, GridCalibration calibration, int curveStrokeIndex)
        {
            // 1. a plot and a curve to trace
            if (!calibration.Found || calibration.RingRadiiY.Count == 0)
            {
                throw new ArgumentException("the calibration has no plot (no rings found)");
            }
            if (curveStrokeIndex < GridCalibration.DarkCurve || curveStrokeIndex >= calibration.ColourStrokes.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(curveStrokeIndex), $"the calibration has no colour stroke {curveStrokeIndex}");
            }

            // 2. working frame -> polar cost map of the curve
            using Mat imageBgr = NumericHelpers.AsBgr(image);
            using Mat work = new Mat();
            (int k, int half, int rows) = Frame(imageBgr, calibration, work);
            double rOuterWork = k * calibration.RingRadiiY[0];
            (double[] cost, bool[] curveInk, double strokeWidth, List<(int Column, double AzimuthDeg, double Row)> tipCandidates) =
                CostMap(work, k, half, rows, rOuterWork, calibration, curveStrokeIndex);
            return new TracePreparation
            {
                Calibration = calibration,
                Cost = cost,
                Rows = rows,
                Ink = curveInk,
                Half = half,
                IsDark = curveStrokeIndex == GridCalibration.DarkCurve,
                UpscaleFactor = k,
                StrokeWidth = strokeWidth,
                LowestRow = (int)Math.Round(InnerFraction * rOuterWork),
                TipCandidates = tipCandidates,
            };
        }
        #endregion

        #region Helper Function (Trace Curve)
        /// <summary>
        /// closed curve through the anchors (azimuth, radius in original px of the straightened frame) on a prepared cost map
        /// (port of trace.trace_curve without checks). the circle is cut at the anchor columns into spans, each solved on its own from
        /// anchor row to anchor row with the tip pins decided inside it, so a new anchor changes only the span between its neighbours.
        /// no anchor -> one closed span through the seed row at 0 deg; one anchor -> one closed span through it. a tip candidate
        /// within 0.5 deg of a rejected azimuth is not pinned. penLine, the line the user just drew, draws the path to it,
        /// onto the curve ink where that lies next to the line; what is traced under it is kept from then on (DrawnRadii of the result).
        /// drawnRadii, the stretches kept from earlier lines, come back exactly
        /// </summary>
        public static TraceResult TraceCurve(TracePreparation preparation, IReadOnlyList<(double AzimuthDeg, double RadiusPx)> anchors, IReadOnlyList<double>? rejectedTipsDeg = null,
                                             IReadOnlyDictionary<int, double>? drawnRadii = null, IReadOnlyList<(double AzimuthDeg, double RadiusPx)>? penLine = null)
        {
            double[] inkCost = preparation.Cost; // without the pen's pull: the sub-pixel radii look for the curve ink in it
            IReadOnlyDictionary<int, double> keptRadii = drawnRadii ?? new Dictionary<int, double>();
            Dictionary<int, double> lineRadii = LineColumns(penLine ?? Array.Empty<(double AzimuthDeg, double RadiusPx)>());
            if (keptRadii.Count > 0 || lineRadii.Count > 0)
            {
                preparation = preparation.WithCost(DrawnCost(preparation, keptRadii, lineRadii));
            }
            int k = preparation.UpscaleFactor;
            int rows = preparation.Rows;
            TraceResult result = new TraceResult { UpscaleFactor = k };
            if (k > 1)
            {
                result.Warnings.Add(FormattableString.Invariant($"small plot (outer ring {preparation.Calibration.RingRadiiY[0]:F0} px): traced on a {k}x enlarged copy"));
            }

            // 1. anchors -> 0.1 deg column and row; a row outside the traced range is clamped and the radius with it; one per column, the last wins
            SortedDictionary<int, (int Row, double Radius)> pins = new SortedDictionary<int, (int Row, double Radius)>();
            foreach ((double azimuthDeg, double radiusPx) in anchors)
            {
                int column = Column(azimuthDeg);
                int row = (int)Math.Round(radiusPx * k);
                double radius = radiusPx;
                if (row < preparation.LowestRow || row > rows - 1)
                {
                    row = Math.Clamp(row, preparation.LowestRow, rows - 1);
                    radius = (double)row / k;
                    result.Warnings.Add(FormattableString.Invariant($"anchor at {azimuthDeg:F1} deg, {radiusPx:F1} px lies outside the traced radius range and was moved to {radius:F1} px"));
                }
                if (pins.ContainsKey(column))
                {
                    result.Warnings.Add(FormattableString.Invariant($"two anchors fall on the same 0.1 deg column at {column * 360.0 / ColumnCount:F1} deg; the last one is used"));
                }
                pins[column] = (row, radius);
            }

            // 2. span ends: the anchors clockwise from 0 deg, or without anchors the seed row at 0 deg
            List<(int Column, int Row)> ends = new List<(int Column, int Row)>();
            foreach (KeyValuePair<int, (int Row, double Radius)> pin in pins)
            {
                ends.Add((pin.Key, pin.Value.Row));
            }
            if (ends.Count == 0)
            {
                ends.Add((0, SeedRow(preparation.Cost, rows)));
            }

            // 3. each span from its end to the next one's, split at its accepted tips, spliced into entry and exit row per column
            int[] entryRows = new int[ColumnCount];
            int[] exitRows = new int[ColumnCount];
            for (int i = 0; i < ends.Count; i++)
            {
                (int startColumn, int startRow) = ends[i];
                (int endColumn, int endRow) = ends[(i + 1) % ends.Count];
                (List<SpanPath> pieces, List<(int Column, int Row)> tips) = SpanWithTips(preparation, startColumn, startRow, endColumn, endRow, rejectedTipsDeg ?? Array.Empty<double>());
                foreach (SpanPath piece in pieces)
                {
                    for (int t = 0; t < piece.Columns.Length; t++)
                    {
                        entryRows[piece.Columns[t]] = piece.EntryRows[t];
                        exitRows[piece.Columns[t]] = piece.ExitRows[t];
                    }
                }
                foreach ((int column, int row) in tips)
                {
                    result.Tips.Add((column * 360.0 / ColumnCount, (double)row / k, TipSource.Auto));
                }
            }

            // 4. sub-pixel radius per column, working px -> original px; an anchor column is the anchor radius
            double[] radii = Refine(inkCost, rows, entryRows, exitRows, preparation.StrokeWidth);
            for (int j = 0; j < ColumnCount; j++)
            {
                result.RadiiDense[j] = radii[j] / k;
            }
            foreach (KeyValuePair<int, (int Row, double Radius)> pin in pins)
            {
                result.RadiiDense[pin.Key] = pin.Value.Radius;
                result.Anchors.Add((pin.Key * 360.0 / ColumnCount, pin.Value.Radius));
            }

            // 5. deepest radius in each column (a steep column reaches its lower row), and per whole degree within +-0.5 deg
            double[] lowest = new double[ColumnCount];
            for (int j = 0; j < ColumnCount; j++)
            {
                int low = Math.Min(entryRows[j], exitRows[j]);
                lowest[j] = (Math.Abs(exitRows[j] - entryRows[j]) > 1) ? (double)low / k : result.RadiiDense[j];
                if (pins.TryGetValue(j, out (int Row, double Radius) pin)) lowest[j] = Math.Min(pin.Radius, (double)low / k);
            }
            int perDegree = ColumnCount / 360;
            for (int degree = 0; degree < 360; degree++)
            {
                result.RadiiMin[degree] = double.PositiveInfinity;
                for (int offset = -perDegree / 2; offset <= perDegree / 2; offset++)
                {
                    result.RadiiMin[degree] = Math.Min(result.RadiiMin[degree], lowest[(degree * perDegree + offset + ColumnCount) % ColumnCount]);
                }
            }

            // 6. per whole degree: the anchor, else the curve at that azimuth
            for (int degree = 0; degree < 360; degree++)
            {
                int column = degree * perDegree;
                result.RadiiPerDegree[degree] = pins.TryGetValue(column, out (int Row, double Radius) pin)
                    ? pin.Radius
                    : RadiusAtColumn(inkCost, rows, entryRows, exitRows, radii, column) / k;
            }

            // 7. tip candidates that a user anchor replaced (on the same or the next column), by azimuth
            foreach (KeyValuePair<int, (int Row, double Radius)> pin in pins)
            {
                if (preparation.TipCandidates.Any(tip => Math.Abs(tip.Column - pin.Key) <= 1 || Math.Abs(tip.Column - pin.Key) >= ColumnCount - 1))
                {
                    result.Tips.Add((pin.Key * 360.0 / ColumnCount, pin.Value.Radius, TipSource.Anchor));
                }
            }
            result.Tips = result.Tips.OrderBy(tip => tip.AzimuthDeg).ToList();

            // 8. what the user drew: the curve under the new line is kept from now on; a stretch kept from before is that curve exactly,
            //    except where the new line or an anchor replaced it
            foreach (int column in lineRadii.Keys)
            {
                result.DrawnRadii[column] = (column % perDegree == 0) ? result.RadiiPerDegree[column / perDegree] : result.RadiiDense[column];
            }
            foreach (KeyValuePair<int, double> kept in keptRadii)
            {
                if (lineRadii.ContainsKey(kept.Key) || pins.ContainsKey(kept.Key)) continue;
                result.DrawnRadii[kept.Key] = kept.Value;
                result.RadiiDense[kept.Key] = kept.Value;
                if (kept.Key % perDegree == 0)
                {
                    result.RadiiPerDegree[kept.Key / perDegree] = kept.Value;
                }
            }
            return result;
        }
        #endregion

        #region Helper Function (Column)
        /// <summary>
        /// the 0.1 deg column of an azimuth
        /// </summary>
        internal static int Column(double azimuthDeg)
        {
            return (int)((Math.Round(azimuthDeg * ColumnCount / 360.0) % ColumnCount + ColumnCount) % ColumnCount);
        }
        #endregion

        #region Helper Function (Drawn Cost)
        /// <summary>
        /// a copy of the cost map that draws the path to what the user drew with the pen. the line just drawn pulls with a snap distance
        /// of SnapStrokeWidths stroke widths, so curve ink nearer than that wins over the bare line and the path snaps to it; a stretch
        /// kept from an earlier line pulls to within a pixel, so the path comes back to it
        /// </summary>
        private static double[] DrawnCost(TracePreparation preparation, IReadOnlyDictionary<int, double> keptRadii, Dictionary<int, double> lineRadii)
        {
            const double SnapStrokeWidths = 2.0;
            const double KeptSnap = 1.0; // working px

            double[] cost = (double[])preparation.Cost.Clone();
            foreach (KeyValuePair<int, double> kept in keptRadii)
            {
                if (!lineRadii.ContainsKey(kept.Key))
                {
                    AddPull(cost, preparation, kept.Key, kept.Value, KeptSnap);
                }
            }
            foreach (KeyValuePair<int, double> line in lineRadii)
            {
                AddPull(cost, preparation, line.Key, line.Value, SnapStrokeWidths * preparation.StrokeWidth);
            }
            return cost;
        }
        #endregion

        #region Helper Function (Add Pull)
        /// <summary>
        /// in one column every row costs more the further it is from the radius, as much as paper at the snap distance (working px)
        /// </summary>
        private static void AddPull(double[] cost, TracePreparation preparation, int column, double radiusPx, double snap)
        {
            int start = column * preparation.Rows;
            double lineRow = radiusPx * preparation.UpscaleFactor;
            for (int row = 0; row < preparation.Rows; row++)
            {
                double away = (row - lineRow) / snap;
                cost[start + row] += CostPaper * away * away;
            }
        }
        #endregion

        #region Helper Function (Line Columns)
        /// <summary>
        /// the radius (original px) of a drawn line in every 0.1 deg column it passes, straight from point to point (the azimuth taken
        /// the short way across 0 deg); where the line passes a column more than once, back and forth, the mean
        /// </summary>
        internal static Dictionary<int, double> LineColumns(IReadOnlyList<(double AzimuthDeg, double RadiusPx)> points)
        {
            // 1. every column on the way from point to point, with the radius there
            List<(int Column, double RadiusPx)> passed = new List<(int Column, double RadiusPx)>();
            for (int i = 0; i < points.Count; i++)
            {
                (double azimuthFrom, double radiusFrom) = points[Math.Max(i - 1, 0)];
                double turnDeg = ((points[i].AzimuthDeg - azimuthFrom) % 360.0 + 540.0) % 360.0 - 180.0;
                int turnColumns = (int)Math.Round(turnDeg * ColumnCount / 360.0);
                for (int step = Math.Min(1, Math.Abs(turnColumns)); step <= Math.Abs(turnColumns); step++)
                {
                    double t = (turnColumns == 0) ? 1.0 : (double)step / Math.Abs(turnColumns);
                    passed.Add((Column(azimuthFrom + t * turnDeg), radiusFrom + t * (points[i].RadiusPx - radiusFrom)));
                }
            }

            // 2. one radius per column
            return passed.GroupBy(pass => pass.Column).ToDictionary(group => group.Key, group => group.Average(pass => pass.RadiusPx));
        }
        #endregion

        #region Helper Function (Frame)
        /// <summary>
        /// warps the image once into the working frame: straightened, enlarged k times (cubic), white outside the image; the rows reach
        /// a cut-off ring arc beyond the outer ring (port of trace._frame). returns k, the half size and the rows
        /// </summary>
        private static (int K, int Half, int Rows) Frame(Mat imageBgr, GridCalibration calibration, Mat work)
        {
            const double WorkRadius = 500.0;         // enlarge the image so the outer ring has at least this radius ...
            const double UpscaleBelowRadius = 450.0; // ... when it is smaller than this
            const int MaxUpscale = 6;                // ... by at most this factor
            const double MaxWorkPixels = 30e6;       // ... and to at most this many working pixels
            const double PadFraction = 0.03;         // rows beyond the outermost ring, fraction of its radius

            // 1. enlargement and polar rows
            double r0 = calibration.RingRadiiY[0];
            double rSearch = r0;
            foreach (double radius in ExtraRings(calibration))
            {
                rSearch = Math.Max(rSearch, radius);
            }
            int k = 1;
            if (r0 < UpscaleBelowRadius)
            {
                k = (int)Math.Min(MaxUpscale, Math.Ceiling(WorkRadius / r0));
            }
            while (k > 1 && Math.Pow(2 * k * rSearch * (1 + PadFraction) + 8, 2) > MaxWorkPixels)
            {
                k--;
            }
            int rows = (int)Math.Ceiling(k * rSearch * (1 + PadFraction) + 3);
            int half = rows + 2;
            int size = 2 * half;

            // 2. working pixel -> original pixel (the inverse of verify.straighten_points), OpenCV pixel-centre coordinates
            double rotation = calibration.RotationDeg * (Math.PI / 180.0);
            double cos = Math.Cos(rotation);
            double sin = Math.Sin(rotation);
            float[] mapX = new float[size * size];
            float[] mapY = new float[size * size];
            for (int y = 0; y < size; y++)
            {
                double gy = (y + 0.5 - half) / k;
                for (int x = 0; x < size; x++)
                {
                    double gx = (x + 0.5 - half) / k;
                    mapX[y * size + x] = (float)(calibration.CentreX + calibration.AspectXOverY * (gx * cos - gy * sin) - 0.5);
                    mapY[y * size + x] = (float)(calibration.CentreY + (gx * sin + gy * cos) - 0.5);
                }
            }

            // 3. one warp
            using Mat matX = new Mat(size, size, MatType.CV_32FC1);
            using Mat matY = new Mat(size, size, MatType.CV_32FC1);
            Marshal.Copy(mapX, 0, matX.Data, mapX.Length);
            Marshal.Copy(mapY, 0, matY.Data, mapY.Length);
            Cv2.Remap(src: imageBgr, dst: work, map1: matX, map2: matY, interpolation: (k > 1) ? InterpolationFlags.Cubic : InterpolationFlags.Linear,
                      borderMode: BorderTypes.Constant, borderValue: new Scalar(255, 255, 255));
            return (k, half, rows);
        }
        #endregion

        #region Helper Function (Extra Rings)
        /// <summary>
        /// radii of ring arcs outside the outermost detected ring, such as a cut-off 0 dB ring (port of trace._extra_rings): the curve can
        /// reach them, and they are grid, not curve
        /// </summary>
        internal static List<double> ExtraRings(GridCalibration calibration)
        {
            const double OuterSearchMax = 1.3; // within this * R0

            double r0 = calibration.RingRadiiY[0];
            return calibration.RingInkBeyondOuter.Select(ink => ink.Radius).Where(radius => radius > r0 && radius <= OuterSearchMax * r0).ToList();
        }
        #endregion

        #region Helper Function (Cost Map)
        /// <summary>
        /// polar cost of a curve, its ink, the stroke width of its ink and its tip candidates (port of trace._prepare): the curve's ink, the ink that
        /// is only cheap to cross and, for a dark curve, the solid grid, put together by BuildCost
        /// </summary>
        private static (double[] Cost, bool[] CurveInk, double StrokeWidth, List<(int Column, double AzimuthDeg, double Row)> TipCandidates) CostMap(Mat work, int k, int half, int rows, double rOuterWork, GridCalibration calibration, int curveStrokeIndex)
        {
            const int ChromaColoured = 30; // max - min channel from which a pixel counts as coloured

            // 1. every working pixel: chroma, OpenCV hue, grey, inside the disc of radius rows
            int size = 2 * half;
            using Mat gray = new Mat();
            using Mat hsv = new Mat();
            Cv2.CvtColor(work, gray, ColorConversionCodes.BGR2GRAY);
            Cv2.CvtColor(work, hsv, ColorConversionCodes.BGR2HSV);
            byte[] bgr = new byte[size * size * 3];
            byte[] grey = new byte[size * size];
            byte[] hsvValues = new byte[size * size * 3];
            Marshal.Copy(work.Data, bgr, 0, bgr.Length);
            Marshal.Copy(gray.Data, grey, 0, grey.Length);
            Marshal.Copy(hsv.Data, hsvValues, 0, hsvValues.Length);
            byte[] chroma = new byte[size * size];
            byte[] hue = new byte[size * size];
            bool[] disc = new bool[size * size];
            int discCount = 0;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    int i = y * size + x;
                    int blue = bgr[3 * i];
                    int green = bgr[3 * i + 1];
                    int red = bgr[3 * i + 2];
                    chroma[i] = (byte)(Math.Max(blue, Math.Max(green, red)) - Math.Min(blue, Math.Min(green, red)));
                    hue[i] = hsvValues[3 * i];
                    double dx = x + 0.5 - half;
                    double dy = y + 0.5 - half;
                    disc[i] = (float)Math.Sqrt(dx * dx + dy * dy) <= rows;
                    if (disc[i]) discCount++;
                }
            }

            // 2. dark ink: below the Otsu threshold of the disc's grey values and not coloured
            byte[] discGrey = new byte[discCount];
            for (int i = 0, n = 0; i < disc.Length; i++)
            {
                if (disc[i]) discGrey[n++] = grey[i];
            }
            using Mat discMat = new Mat(discCount, 1, MatType.CV_8UC1);
            using Mat binary = new Mat();
            Marshal.Copy(discGrey, 0, discMat.Data, discGrey.Length);
            double otsu = Cv2.Threshold(src: discMat, dst: binary, thresh: 0, maxval: 255, type: ThresholdTypes.Binary | ThresholdTypes.Otsu);
            bool[] coloured = new bool[size * size];
            bool[] dark = new bool[size * size];
            for (int i = 0; i < disc.Length; i++)
            {
                coloured[i] = disc[i] && chroma[i] >= ChromaColoured;
                dark[i] = disc[i] && !coloured[i] && grey[i] < otsu;
            }

            // 3. the curve's ink and its stroke width; dark ink that is not curve is cheap to cross for a coloured curve and paper for the
            //    dark one (dotted grid, text)
            bool isDark = curveStrokeIndex == GridCalibration.DarkCurve;
            byte[] curve = isDark
                ? DarkCurveService.KeepLongRuns(dark, size, rOuterWork)
                : DropTextFringes(ColourMask(bgr, chroma, hue, disc, calibration.ColourStrokes[curveStrokeIndex]), dark, size, k, rOuterWork);
            double strokeWidth = StrokeWidth(curve, size);
            bool[] ink = new bool[size * size];
            for (int i = 0; i < ink.Length; i++)
            {
                ink[i] = coloured[i] || curve[i] != 0 || (dark[i] && !isDark);
            }

            // 4. the solid grid in a dark curve's ink -> cost
            bool[]? grid = isDark ? DarkCurveService.StructuralGrid(curve, half, rows, k, rOuterWork, calibration, strokeWidth) : null;
            (double[] cost, bool[] curveInk, List<(int Column, double AzimuthDeg, double Row)> tipCandidates) = BuildCost(curve, ink, grid, half, rows, rOuterWork, strokeWidth);
            return (cost, curveInk, strokeWidth, tipCandidates);
        }
        #endregion

        #region Helper Function (Build Cost)
        /// <summary>
        /// polar cost, curve ink with bridges and tip candidates (port of trace._build_cost): curve ink cheap, cheapest on its centre line; other ink cheap to cross;
        /// paper expensive. grid: the solid grid in a dark curve's ink; null for a coloured curve -> no grid, bridges and blobs
        /// </summary>
        private static (double[] Cost, bool[] CurveInk, List<(int Column, double AzimuthDeg, double Row)> TipCandidates) BuildCost(byte[] curve, bool[] ink, bool[]? grid, int half, int rows, double rOuterWork, double strokeWidth)
        {
            const double SpeckArea = 0.5;       // curve pieces smaller than this * stroke width^2 (and than 4 px) are specks
            const double HubStrokeWidths = 3.0; // within this many stroke widths of the centre curve ink costs CostOtherInk

            // 1. curve ink without the grid and without specks, and its distance to the stroke edge
            int size = 2 * half;
            byte[] offGrid = (byte[])curve.Clone();
            for (int i = 0; i < offGrid.Length && grid != null; i++)
            {
                if (grid[i]) offGrid[i] = 0;
            }
            (_, int[] labels, int[] stats) = NumericHelpers.Components(offGrid, size);
            double minArea = Math.Max(4.0, SpeckArea * strokeWidth * strokeWidth);
            byte[] kept = new byte[size * size];
            for (int i = 0; i < kept.Length; i++)
            {
                if (offGrid[i] != 0 && stats[labels[i] * 5 + (int)ConnectedComponentsTypes.Area] >= minArea) kept[i] = 255;
            }
            using Mat keptMat = NumericHelpers.MaskMat(kept, size);
            using Mat distanceMat = new Mat();
            Cv2.DistanceTransform(src: keptMat, dst: distanceMat, distanceType: DistanceTypes.L2, maskSize: DistanceTransformMasks.Mask5);
            float[] distance = new float[size * size];
            Marshal.Copy(distanceMat.Data, distance, 0, distance.Length);

            // 2. dark curve: where it goes on under the grid, and its pieces as small as labels; the rest of its ink are the strokes
            bool[] bridge = (grid != null) ? DarkCurveService.Bridges(kept, grid, size, strokeWidth) : new bool[size * size];
            bool[] blob = (grid != null) ? DarkCurveService.Blobs(kept, bridge, size, rOuterWork) : new bool[size * size];
            byte[] strokes = new byte[size * size];
            bool[] curveInk = new bool[size * size];
            for (int i = 0; i < strokes.Length; i++)
            {
                if (!blob[i]) strokes[i] = kept[i];
                curveInk[i] = strokes[i] != 0 || bridge[i];
            }

            // 3. cartesian cost (float, as the Python)
            float[] cartesian = new float[size * size];
            for (int i = 0; i < cartesian.Length; i++)
            {
                if (strokes[i] != 0)
                {
                    float edge = Math.Max(distance[i], 1.0f);
                    cartesian[i] = CostCurve0 + CostCurve1 / (edge * edge);
                }
                else if (blob[i])
                {
                    cartesian[i] = CostBlob;
                }
                else if (bridge[i])
                {
                    cartesian[i] = CostBridge;
                }
                else
                {
                    cartesian[i] = ink[i] ? CostOtherInk : CostPaper;
                }
            }

            // 4. polar cost: at the hub, where lobes meet, ink is only cheap to cross (else a path round the centre would win); centre blocked
            using Mat cartesianMat = new Mat(size, size, MatType.CV_32FC1);
            Marshal.Copy(cartesian, 0, cartesianMat.Data, cartesian.Length);
            float[] polar = NumericHelpers.PolarUnwrap(cartesianMat, half, rows, ColumnCount, CostPaper);
            int hubRows = (int)Math.Round(HubStrokeWidths * strokeWidth);
            int blockedRows = (int)Math.Round(InnerFraction * rOuterWork);
            double[] cost = new double[polar.Length];
            for (int index = 0; index < polar.Length; index++)
            {
                int row = index % rows;
                float value = (row < hubRows) ? Math.Max(polar[index], CostOtherInk) : polar[index];
                cost[index] = (row < blockedRows) ? 4 * CostPaper : value;
            }

            // 5. tip candidates: dead ends of the strokes that end in paper (any ink, also the curve's own specks, is not paper)
            return (cost, curveInk, FindTips(strokes, ink, size, half, rOuterWork, strokeWidth));
        }
        #endregion

        #region Helper Function (Find Tips)
        /// <summary>
        /// dead ends of curve strokes that end in paper and point along a radius: null stems, needle lobes (port of trace._find_tips).
        /// the shortest closed path skips such a stem, so each is a candidate pin; the longest strokes first, at most 3 * TipMax
        /// </summary>
        private static List<(int Column, double AzimuthDeg, double Row)> FindTips(byte[] curve, bool[] ink, int size, int half, double rOuterWork, double strokeWidth)
        {
            const double MinLengthStrokeWidths = 4.0; // the stroke behind the end is at least this many stroke widths long ...
            const double WalkStrokeWidths = 15.0;     // ... measured along at most this many
            const double MaxTiltDeg = 35.0;           // the stroke's end points at most this far off the radius

            // 1. skeleton ends: skeleton pixels with exactly one skeleton neighbour
            bool[] skeleton = Skeleton(curve, size);
            double minLength = Math.Max(8.0, MinLengthStrokeWidths * strokeWidth);
            int walk = (int)Math.Max(60.0, WalkStrokeWidths * strokeWidth);
            double ahead = 1.5 * strokeWidth + 2.0;
            int box = Math.Max(2, (int)Math.Round(0.5 * strokeWidth));
            double cosTilt = Math.Cos(MaxTiltDeg * Math.PI / 180.0);
            List<(int Column, double AzimuthDeg, double Row, int Length)> tips = new List<(int Column, double AzimuthDeg, double Row, int Length)>();
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    if (!skeleton[y * size + x] || SkeletonNeighbours(skeleton, size, y, x, -1).Count != 1) continue;

                    // 2. walk along the skeleton while it does not branch
                    int py = y;
                    int px = x;
                    int previous = -1;
                    int length = 0;
                    while (length < walk)
                    {
                        List<int> next = SkeletonNeighbours(skeleton, size, py, px, previous);
                        if (next.Count != 1) break;
                        previous = py * size + px;
                        py = next[0] / size;
                        px = next[0] % size;
                        length++;
                    }
                    if (length < minLength) continue;

                    // 3. the end points along a radius (direction from the walk's last pixel to the end) inside the plot
                    double dx = x - px;
                    double dy = y - py;
                    double norm = Math.Max(Math.Sqrt(dx * dx + dy * dy), 1e-9);
                    dx /= norm;
                    dy /= norm;
                    double rx = x + 0.5 - half;
                    double ry = y + 0.5 - half;
                    double r = Math.Sqrt(rx * rx + ry * ry);
                    if (r < InnerFraction * rOuterWork || r > rOuterWork) continue;
                    if (Math.Abs(dx * rx + dy * ry) / Math.Max(r, 1e-9) < cosTilt) continue;

                    // 4. and ends in paper: no ink in a small box a little ahead of it
                    int aheadX = (int)Math.Round(x + ahead * dx);
                    int aheadY = (int)Math.Round(y + ahead * dy);
                    if (aheadX < box || aheadX >= size - box || aheadY < box || aheadY >= size - box) continue;
                    bool inkAhead = false;
                    for (int by = aheadY - box; by <= aheadY + box && !inkAhead; by++)
                    {
                        for (int bx = aheadX - box; bx <= aheadX + box && !inkAhead; bx++)
                        {
                            inkAhead = ink[by * size + bx];
                        }
                    }
                    if (inkAhead) continue;
                    double azimuth = ((Math.Atan2(rx, -ry) * 180.0 / Math.PI) % 360.0 + 360.0) % 360.0;
                    tips.Add(((int)Math.Round(azimuth * ColumnCount / 360.0) % ColumnCount, azimuth, r, length));
                }
            }
            return tips.OrderByDescending(t => t.Length).ThenBy(t => t.AzimuthDeg).Take(3 * TipMax)
                       .Select(t => (t.Column, t.AzimuthDeg, t.Row)).ToList();
        }
        #endregion

        #region Helper Function (Skeleton Neighbours)
        /// <summary>
        /// indices [y * size + x] of the skeleton pixels among the 8 neighbours of (y, x), row by row, without the index excluded (-1 -> none)
        /// </summary>
        private static List<int> SkeletonNeighbours(bool[] skeleton, int size, int y, int x, int excluded)
        {
            List<int> neighbours = new List<int>();
            for (int a = -1; a <= 1; a++)
            {
                for (int b = -1; b <= 1; b++)
                {
                    int ny = y + a;
                    int nx = x + b;
                    if ((a == 0 && b == 0) || ny < 0 || ny >= size || nx < 0 || nx >= size || ny * size + nx == excluded) continue;
                    if (skeleton[ny * size + nx]) neighbours.Add(ny * size + nx);
                }
            }
            return neighbours;
        }
        #endregion

        #region Helper Function (Colour Mask)
        /// <summary>
        /// disc pixels of the candidate's colour: clearly coloured, close to its hue and of its shades, 0 / 255 (port of
        /// trace._colour_mask; the shades are not in the original). bgr = the pixels, chroma = max - min channel and
        /// hue = OpenCV hue 0..179 of every pixel
        /// </summary>
        private static byte[] ColourMask(byte[] bgr, byte[] chroma, byte[] hue, bool[] disc, ColourStroke stroke)
        {
            int[] meanRgb = stroke.MeanRgb;
            bool hasAllShades = stroke.ShadeFrom <= 0.0 && stroke.ShadeTo > 255.0; // the only line of its hue
            const double ChromaRelative = 0.4; // chroma >= this * the candidate's own chroma ...
            const double ChromaLow = 30.0;     // ... clipped to ChromaLow .. ChromaHigh
            const double ChromaHigh = 60.0;
            const double HueTolerance = 30.0;  // hue within this of the candidate's hue, degrees 0..360

            // 1. chroma and hue of the mean colour
            int candidateChroma = Math.Max(meanRgb[0], Math.Max(meanRgb[1], meanRgb[2])) - Math.Min(meanRgb[0], Math.Min(meanRgb[1], meanRgb[2]));
            using Mat pixel = new Mat(1, 1, MatType.CV_8UC3, new Scalar(meanRgb[2], meanRgb[1], meanRgb[0]));
            using Mat pixelHsv = new Mat();
            Cv2.CvtColor(pixel, pixelHsv, ColorConversionCodes.BGR2HSV);
            double candidateHue = pixelHsv.Get<Vec3b>(0, 0).Item0 * 2.0;
            double threshold = Math.Clamp(ChromaRelative * candidateChroma, ChromaLow, ChromaHigh);

            // 2. pixels with that colour
            byte[] mask = new byte[chroma.Length];
            for (int i = 0; i < mask.Length; i++)
            {
                double hueDifference = Math.Abs((hue[i] * 2.0 - candidateHue + 540.0) % 360.0 - 180.0);
                if (!disc[i] || chroma[i] < threshold || hueDifference > HueTolerance) continue;
                double shade = hasAllShades ? 0.0 : NumericHelpers.Shade(bgr[3 * i], bgr[3 * i + 1], bgr[3 * i + 2]);
                if (hasAllShades || (shade >= stroke.ShadeFrom && shade < stroke.ShadeTo)) mask[i] = 255;
            }
            return mask;
        }
        #endregion

        #region Helper Function (Drop Text Fringes)
        /// <summary>
        /// removes small colour specks that hug dark ink, 0 / 255 (port of trace._drop_text_fringes): font smoothing and JPEG ringing put
        /// thin blue and orange edges round black text; a real curve piece is long or mostly away from dark ink
        /// </summary>
        private static byte[] DropTextFringes(byte[] curve, bool[] dark, int size, int k, double rOuterWork)
        {
            const double FringeDistance = 1.5;     // specks within this many original px of dark ink ...
            const double FringeNearFraction = 0.6; // ... for at least this share of their pixels ...
            const double BlobFraction = 0.075;     // ... and smaller than this * R0 are text fringes

            // 1. pieces of the colour mask, distance of every pixel to the nearest dark pixel
            (int count, int[] labels, int[] stats) = NumericHelpers.Components(curve, size);
            if (count <= 1) return curve;
            byte[] notDark = new byte[dark.Length];
            for (int i = 0; i < dark.Length; i++)
            {
                notDark[i] = dark[i] ? (byte)0 : (byte)255;
            }
            using Mat notDarkMat = NumericHelpers.MaskMat(notDark, size);
            using Mat distanceMat = new Mat();
            Cv2.DistanceTransform(src: notDarkMat, dst: distanceMat, distanceType: DistanceTypes.L2, maskSize: DistanceTransformMasks.Mask3);
            float[] distance = new float[dark.Length];
            Marshal.Copy(distanceMat.Data, distance, 0, distance.Length);

            // 2. share of each piece near dark ink -> small pieces mostly near it are dropped
            int[] near = new int[count];
            for (int i = 0; i < curve.Length; i++)
            {
                if (curve[i] != 0 && distance[i] <= FringeDistance * k) near[labels[i]]++;
            }
            bool[] drop = new bool[count];
            for (int c = 1; c < count; c++)
            {
                int area = stats[c * 5 + (int)ConnectedComponentsTypes.Area];
                int extent = Math.Max(stats[c * 5 + (int)ConnectedComponentsTypes.Width], stats[c * 5 + (int)ConnectedComponentsTypes.Height]);
                drop[c] = (double)near[c] / Math.Max(area, 1) >= FringeNearFraction && extent < BlobFraction * rOuterWork;
            }
            byte[] kept = new byte[curve.Length];
            for (int i = 0; i < curve.Length; i++)
            {
                if (curve[i] != 0 && !drop[labels[i]]) kept[i] = 255;
            }
            return kept;
        }
        #endregion

        #region Helper Function (Stroke Width)
        /// <summary>
        /// mean stroke width of a mask: area / skeleton length (port of trace._stroke_width)
        /// </summary>
        internal static double StrokeWidth(byte[] mask, int size)
        {
            int area = 0;
            int length = 0;
            bool[] skeleton = Skeleton(mask, size);
            for (int i = 0; i < mask.Length; i++)
            {
                if (mask[i] != 0) area++;
                if (skeleton[i]) length++;
            }
            return (area == 0) ? 2.0 : Math.Max(1.5, (double)area / Math.Max(1, length));
        }
        #endregion

        #region Helper Function (Skeleton)
        /// <summary>
        /// one-pixel-wide skeleton of a square mask (port of skimage.morphology.skeletonize in 2-D, _fast_skeletonize: Zhang-Suen
        /// thinning with scikit-image's table; OpenCV's ximgproc Zhang-Suen thinning gives 14-18 % longer skeletons on the samples)
        /// </summary>
        private static bool[] Skeleton(byte[] mask, int size)
        {
            // 1. the mask with a one-pixel background border
            int width = size + 2;
            byte[] skeleton = new byte[width * width];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    skeleton[(y + 1) * width + x + 1] = (mask[y * size + x] != 0) ? (byte)1 : (byte)0;
                }
            }
            byte[] cleaned = (byte[])skeleton.Clone();

            // 2. rounds of two passes until a round removes nothing; a pass decides on the state at its start
            bool removed = true;
            while (removed)
            {
                removed = false;
                for (int pass = 1; pass <= 2; pass++)
                {
                    for (int row = 1; row < width - 1; row++)
                    {
                        for (int col = 1; col < width - 1; col++)
                        {
                            int i = row * width + col;
                            if (skeleton[i] == 0) continue;
                            int code = SkeletonCodes[skeleton[i - width - 1] + 2 * skeleton[i - width] + 4 * skeleton[i - width + 1] +
                                                     8 * skeleton[i + 1] + 16 * skeleton[i + width + 1] + 32 * skeleton[i + width] +
                                                     64 * skeleton[i + width - 1] + 128 * skeleton[i - 1]];
                            if (code == 3 || code == pass)
                            {
                                cleaned[i] = 0;
                                removed = true;
                            }
                        }
                    }
                    Array.Copy(cleaned, skeleton, skeleton.Length);
                }
            }

            // 3. without the border
            bool[] result = new bool[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    result[y * size + x] = skeleton[(y + 1) * width + x + 1] != 0;
                }
            }
            return result;
        }
        #endregion

        #region Helper Function (Relax Column)
        /// <summary>
        /// one column of the dynamic programme (port of trace._vert with E = D + C, V = C + lambda from trace._run): the path enters at
        /// row a paying C(a), then travels radially to its exit row b paying C + lambda for every cell after a up to b. d: cost per exit
        /// row of the previous column in, of this column out; entry[entryStart + b] = a. ties: the nearest a, upward travel before
        /// downward. running sums as in the Python, so the floating-point sums are the same
        /// </summary>
        private static void RelaxColumn(double[] d, double[] cost, int costStart, int rows, int[] entry, int entryStart, double[] runningSum, double[] upCost)
        {
            const double Lambda = 0.004; // extra cost per working px of radial travel

            // 1. running sum S of C + lambda
            double sum = 0.0;
            for (int r = 0; r < rows; r++)
            {
                sum += cost[costStart + r] + Lambda;
                runningSum[r] = sum;
            }

            // 2. upward travel: S(b) + min over a <= b of (E(a) - S(a))
            double best = double.PositiveInfinity;
            int bestRow = 0;
            for (int b = 0; b < rows; b++)
            {
                double x = d[b] + cost[costStart + b] - runningSum[b];
                if (x <= best)
                {
                    best = x;
                    bestRow = b;
                }
                upCost[b] = runningSum[b] + best;
                entry[entryStart + b] = bestRow;
            }

            // 3. downward travel: min over a >= b of (E(a) + S(a - 1)) - S(b - 1); the cheaper direction wins, upward on a tie
            best = double.PositiveInfinity;
            bestRow = rows - 1;
            for (int b = rows - 1; b >= 0; b--)
            {
                double before = (b > 0) ? runningSum[b - 1] : 0.0;
                double y = d[b] + cost[costStart + b] + before;
                if (y <= best)
                {
                    best = y;
                    bestRow = b;
                }
                if (upCost[b] <= best - before)
                {
                    d[b] = upCost[b];
                }
                else
                {
                    d[b] = best - before;
                    entry[entryStart + b] = bestRow;
                }
            }
        }
        #endregion

        #region Helper Function (Run)
        /// <summary>
        /// forward pass over the given columns from a start cost per row (port of trace._run).
        /// returns the cost per exit row after the last column and the entry rows [t * rows + exit row] of every column t
        /// </summary>
        private static (double[] Cost, int[] Entry) Run(double[] cost, int rows, int[] columns, double[] start)
        {
            double[] d = (double[])start.Clone();
            int[] entry = new int[columns.Length * rows];
            double[] runningSum = new double[rows];
            double[] upCost = new double[rows];
            for (int t = 0; t < columns.Length; t++)
            {
                RelaxColumn(d, cost, columns[t] * rows, rows, entry, t * rows, runningSum, upCost);
            }
            return (d, entry);
        }
        #endregion

        #region Helper Function (Backtrack)
        /// <summary>
        /// path back from endRow after the last column of a run: entry and exit row of every column t (port of trace._backtrack)
        /// </summary>
        private static (int[] EntryRows, int[] ExitRows) Backtrack(int[] entry, int rows, int endRow)
        {
            int count = entry.Length / rows;
            int[] entryRows = new int[count];
            int[] exitRows = new int[count];
            int b = endRow;
            for (int t = count - 1; t >= 0; t--)
            {
                int a = entry[t * rows + b];
                entryRows[t] = a;
                exitRows[t] = b;
                b = a;
            }
            return (entryRows, exitRows);
        }
        #endregion

        #region Helper Function (Seed Row)
        /// <summary>
        /// row at 0 deg of the cheapest unconstrained closed path: three turns with every start row free, the middle turn read
        /// (port of trace._seed_row with seed column 0)
        /// </summary>
        private static int SeedRow(double[] cost, int rows)
        {
            int[] columns = new int[3 * ColumnCount];
            for (int t = 0; t < columns.Length; t++)
            {
                columns[t] = t % ColumnCount;
            }
            (double[] final, int[] entry) = Run(cost, rows, columns, new double[rows]);
            int end = 0; // cheapest end row, the first one on a tie like np.argmin
            for (int r = 1; r < rows; r++)
            {
                if (final[r] < final[end]) end = r;
            }
            (_, int[] exitRows) = Backtrack(entry, rows, end);
            return exitRows[ColumnCount];
        }
        #endregion

        #region Helper Function (Span)
        /// <summary>
        /// cheapest path that leaves startColumn at startRow and arrives at endRow in endColumn, clockwise, up to one full turn
        /// (port of trace._span). covers the columns startColumn + 1 .. endColumn
        /// </summary>
        private static SpanPath Span(double[] cost, int rows, int startColumn, int startRow, int endColumn, int endRow)
        {
            const double Big = 1e12; // start cost of every row but the start row

            // 1. the columns after startColumn up to endColumn; the same column -> one full turn
            int length = ((endColumn - startColumn) % ColumnCount + ColumnCount) % ColumnCount;
            if (length == 0)
            {
                length = ColumnCount;
            }
            int[] columns = new int[length];
            for (int t = 0; t < length; t++)
            {
                columns[t] = (startColumn + 1 + t) % ColumnCount;
            }

            // 2. one forward pass from the start row, back from the end row
            double[] start = new double[rows];
            Array.Fill(start, Big);
            start[startRow] = 0.0;
            (double[] final, int[] entry) = Run(cost, rows, columns, start);
            (int[] entryRows, int[] exitRows) = Backtrack(entry, rows, endRow);
            return new SpanPath(startColumn, startRow, endColumn, endRow, columns, entryRows, exitRows, final[endRow]);
        }
        #endregion

        #region Helper Function (Span With Tips)
        /// <summary>
        /// one span between fixed ends, split at every tip candidate inside it that the path misses by more than about one stroke width
        /// when forcing the path through it costs about what travelling along curve ink would (port of trace._span_with_tips). the
        /// decision uses only this span, so it does not depend on anchors elsewhere; a candidate on an end column is left to the anchor
        /// there. returns the pieces in order and the accepted tips (column, row)
        /// </summary>
        private static (List<SpanPath> Pieces, List<(int Column, int Row)> Tips) SpanWithTips(TracePreparation preparation, int startColumn, int startRow,
                                                                                            int endColumn, int endRow, IReadOnlyList<double> rejectedTipsDeg)
        {
            const double MinDetourStrokeWidths = 1.0; // a candidate the path misses by less than this many stroke widths is on it already
            const double CostPerPx = 0.12;            // a pin may add this much cost per px of detour, plus a stroke width of paper
            const double RejectedWithinDeg = 0.5;     // a candidate this close to a rejected azimuth is not pinned

            double[] cost = preparation.Cost;
            int rows = preparation.Rows;
            double strokeWidth = preparation.StrokeWidth;
            int length = ((endColumn - startColumn) % ColumnCount + ColumnCount) % ColumnCount;
            if (length == 0)
            {
                length = ColumnCount;
            }
            List<SpanPath> pieces = new List<SpanPath> { Span(cost, rows, startColumn, startRow, endColumn, endRow) };
            List<(int Column, int Row)> accepted = new List<(int Column, int Row)>();
            foreach ((int column, double azimuthDeg, double row) in preparation.TipCandidates)
            {
                // 1. strictly inside this span, not rejected, at most TipMax, inside the traced radius range
                int offset = ((column - startColumn) % ColumnCount + ColumnCount) % ColumnCount;
                if (offset == 0 || offset >= length) continue;
                if (rejectedTipsDeg.Any(z => Math.Abs(((azimuthDeg - z + 180.0) % 360.0 + 360.0) % 360.0 - 180.0) <= RejectedWithinDeg)) continue;
                if (accepted.Count >= TipMax) break;
                int tipRow = (int)Math.Round(row);
                if (tipRow < preparation.LowestRow || tipRow >= rows) continue;

                // 2. how far the path of the piece holding the candidate's column misses it
                int index = 0;
                int into = ((column - pieces[0].StartColumn) % ColumnCount + ColumnCount) % ColumnCount;
                while (into == 0 || into > pieces[index].Columns.Length)
                {
                    index++;
                    into = ((column - pieces[index].StartColumn) % ColumnCount + ColumnCount) % ColumnCount;
                }
                SpanPath piece = pieces[index];
                int t = into - 1;
                int low = Math.Min(piece.EntryRows[t], piece.ExitRows[t]);
                int high = Math.Max(piece.EntryRows[t], piece.ExitRows[t]);
                double detour = Math.Max(0.0, Math.Max(low - tipRow, tipRow - high));
                if (detour < Math.Max(2.0, MinDetourStrokeWidths * strokeWidth)) continue;

                // 3. the piece through the candidate -> two pieces, kept when the extra cost is small
                SpanPath before = Span(cost, rows, piece.StartColumn, piece.StartRow, column, tipRow);
                SpanPath after = Span(cost, rows, column, tipRow, piece.EndColumn, piece.EndRow);
                if (before.Cost + after.Cost - piece.Cost <= CostPerPx * detour + strokeWidth * CostPaper)
                {
                    pieces[index] = before;
                    pieces.Insert(index + 1, after);
                    accepted.Add((column, tipRow));
                }
            }
            return (pieces, accepted);
        }
        #endregion

        #region Helper Function (Refine)
        /// <summary>
        /// sub-pixel radius per column in working px: the centroid of the curve-cost run round the path where it is not steep,
        /// the stroke centre weighted most; elsewhere the middle of entry and exit row (port of trace._refine)
        /// </summary>
        private static double[] Refine(double[] cost, int rows, int[] entryRows, int[] exitRows, double strokeWidth)
        {
            const double RunStrokeWidths = 4.0; // centring only on radial ink runs shorter than this many stroke widths

            int limit = Math.Max(6, (int)Math.Round(RunStrokeWidths * strokeWidth));
            double[] radii = new double[ColumnCount];
            for (int j = 0; j < ColumnCount; j++)
            {
                // 1. steep column or not on curve ink -> the middle of entry and exit row
                double middle = (entryRows[j] + exitRows[j]) / 2.0;
                radii[j] = middle;
                int start = j * rows;
                int m = (int)Math.Round(middle);
                if (Math.Abs(exitRows[j] - entryRows[j]) > 1 || cost[start + m] > CurveInkCost) continue;

                // 2. the run of curve cost round the path; a long radial run is a steep stroke -> keep the middle
                int a = m;
                while (a - 1 >= 0 && cost[start + a - 1] <= CurveInkCost && m - a < limit) a--;
                int b = m;
                while (b + 1 < rows && cost[start + b + 1] <= CurveInkCost && b - m < limit) b++;
                if (m - a >= limit || b - m >= limit) continue;

                // 3. the centroid of the run
                radii[j] = InkCentroid(cost, start, a, b) ?? middle;
            }
            return radii;
        }
        #endregion

        #region Helper Function (Radius At Column)
        /// <summary>
        /// radius of the path at the azimuth of one column in working px, for the per-degree values (no Python counterpart: Python
        /// takes refined[column], the middle of a steep column, so a pinned null tip read about 6 dB short). not steep -> refined[column];
        /// steep with a turnaround at one end of the column's run (the path moves back after the exit or came the other way into the
        /// entry, flat columns skipped) -> that end's row, the tip, the lower one if both ends turn; a steep flank -> where the stroke
        /// centre crosses this azimuth, the centroid of the curve ink on the run; a run over no curve ink (a jump) -> its middle
        /// </summary>
        private static double RadiusAtColumn(double[] cost, int rows, int[] entryRows, int[] exitRows, double[] refined, int column)
        {
            // 1. not steep
            int entry = entryRows[column];
            int exit = exitRows[column];
            if (Math.Abs(exit - entry) <= 1) return refined[column];

            // 2. a tip at an end of the run
            int direction = Math.Sign(exit - entry);
            bool exitTurns = PathDirection(entryRows, exitRows, column, 1) == -direction;
            bool entryTurns = PathDirection(entryRows, exitRows, column, -1) == -direction;
            if (exitTurns && entryTurns) return Math.Min(entry, exit);
            if (exitTurns) return exit;
            if (entryTurns) return entry;

            // 3. a flank
            return InkCentroid(cost, column * rows, Math.Min(entry, exit), Math.Max(entry, exit)) ?? (entry + exit) / 2.0;
        }
        #endregion

        #region Helper Function (Path Direction)
        /// <summary>
        /// radial direction (+1 outward, -1 inward) of the first column after (step +1) or before (step -1) the given one whose path
        /// moves; 0 if none moves
        /// </summary>
        private static int PathDirection(int[] entryRows, int[] exitRows, int column, int step)
        {
            for (int n = 1; n < ColumnCount; n++)
            {
                int j = ((column + step * n) % ColumnCount + ColumnCount) % ColumnCount;
                if (exitRows[j] != entryRows[j]) return Math.Sign(exitRows[j] - entryRows[j]);
            }
            return 0;
        }
        #endregion

        #region Helper Function (Ink Centroid)
        /// <summary>
        /// centroid of the rows a .. b of one polar column (from index start) that are curve ink, each weighted by how far its cost is
        /// below CurveInkCost, so the stroke centre weighs most (the centring of trace._refine); null if none is curve ink
        /// </summary>
        private static double? InkCentroid(double[] cost, int start, int a, int b)
        {
            double weightSum = 0.0;
            double moment = 0.0;
            for (int r = a; r <= b; r++)
            {
                if (cost[start + r] > CurveInkCost) continue;
                double weight = CurveInkCost - cost[start + r] + 1e-4;
                weightSum += weight;
                moment += r * weight;
            }
            return (weightSum > 0.0) ? moment / weightSum : null;
        }
        #endregion
    }
}
