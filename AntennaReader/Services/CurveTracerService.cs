using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AntennaReader.Models;
using OpenCvSharp;

namespace AntennaReader.Services
{
    /// <summary>
    /// Traces the closed pattern curve of one coloured stroke of a polar plot: cost map, closed-path dynamic programme, sub-pixel radius.
    /// Port of the colour-candidate path of engine/antenna_engine/trace.py (trace_curve without null tips and checks). Frames:
    /// - straightened: the grid's x/y aspect and rotation removed, centre kept; distance = plot radius in original px, angle = azimuth;
    /// - working: the straightened frame enlarged k times, a square of 2 * half px around the centre, made by one warp;
    /// - polar: column j = azimuth j / 10 deg, row r = radius r working px, stored column by column [j * rows + r].
    /// Every pixel constant is a multiple of the outer radius or of the measured stroke width.
    /// </summary>
    public static class CurveTracerService
    {
        #region Attributes
        private const int ColumnCount = 3600;      // polar columns of 0.1 deg
        private const double InnerFraction = 0.01; // rows below this * R0 are blocked; anchors are clamped to them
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
        /// polar cost map of calibration.ColourStrokes[colourStrokeIndex] in an 8-bit grey, BGR or BGRA image, made once per image,
        /// grid centre and curve; every anchor click reuses it (port of trace._prepare for colour candidates)
        /// </summary>
        public static TracePreparation PrepareTrace(Mat image, GridCalibration calibration, int colourStrokeIndex)
        {
            // 1. a plot and a colour stroke to trace
            if (!calibration.Found || calibration.RingRadiiY.Count == 0)
            {
                throw new ArgumentException("the calibration has no plot (no rings found)");
            }
            if (colourStrokeIndex < 0 || colourStrokeIndex >= calibration.ColourStrokes.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(colourStrokeIndex), $"the calibration has no colour stroke {colourStrokeIndex}");
            }

            // 2. working frame -> polar cost map of the stroke
            using Mat imageBgr = NumericHelpers.AsBgr(image);
            using Mat work = new Mat();
            (int k, int half, int rows) = Frame(imageBgr, calibration, work);
            double rOuterWork = k * calibration.RingRadiiY[0];
            (double[] cost, double strokeWidth) = CostMap(work, k, half, rows, rOuterWork, calibration.ColourStrokes[colourStrokeIndex].MeanRgb);
            return new TracePreparation
            {
                Calibration = calibration,
                Cost = cost,
                Rows = rows,
                UpscaleFactor = k,
                StrokeWidth = strokeWidth,
                LowestRow = (int)Math.Round(InnerFraction * rOuterWork),
            };
        }
        #endregion

        #region Helper Function (Trace Curve)
        /// <summary>
        /// closed curve through the anchors (azimuth, radius in original px of the straightened frame) on a prepared cost map
        /// (port of trace.trace_curve without tips and checks). the circle is cut at the anchor columns into spans, each solved on its
        /// own from anchor row to anchor row, so a new anchor changes only the span between its neighbours. no anchor -> one closed
        /// span through the seed row at 0 deg; one anchor -> one closed span through it
        /// </summary>
        public static TraceResult TraceCurve(TracePreparation preparation, IReadOnlyList<(double AzimuthDeg, double RadiusPx)> anchors)
        {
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
                int column = (int)((Math.Round(azimuthDeg * ColumnCount / 360.0) % ColumnCount + ColumnCount) % ColumnCount);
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

            // 3. each span from its end to the next one's, spliced into entry and exit row per column
            int[] entryRows = new int[ColumnCount];
            int[] exitRows = new int[ColumnCount];
            for (int i = 0; i < ends.Count; i++)
            {
                (int startColumn, int startRow) = ends[i];
                (int endColumn, int endRow) = ends[(i + 1) % ends.Count];
                (int[] columns, int[] spanEntryRows, int[] spanExitRows) = Span(preparation.Cost, rows, startColumn, startRow, endColumn, endRow);
                for (int t = 0; t < columns.Length; t++)
                {
                    entryRows[columns[t]] = spanEntryRows[t];
                    exitRows[columns[t]] = spanExitRows[t];
                }
            }

            // 4. sub-pixel radius per column, working px -> original px; an anchor column is the anchor radius; per degree = the value at the whole degree
            double[] radii = Refine(preparation.Cost, rows, entryRows, exitRows, preparation.StrokeWidth);
            for (int j = 0; j < ColumnCount; j++)
            {
                result.RadiiDense[j] = radii[j] / k;
            }
            foreach (KeyValuePair<int, (int Row, double Radius)> pin in pins)
            {
                result.RadiiDense[pin.Key] = pin.Value.Radius;
                result.Anchors.Add((pin.Key * 360.0 / ColumnCount, pin.Value.Radius));
            }
            for (int degree = 0; degree < 360; degree++)
            {
                result.RadiiPerDegree[degree] = result.RadiiDense[degree * (ColumnCount / 360)];
            }
            return result;
        }
        #endregion

        #region Helper Function (Frame)
        /// <summary>
        /// warps the image once into the working frame: straightened, enlarged k times (cubic), white outside the image; the rows reach
        /// a cut-off ring arc beyond the outer ring (port of trace._frame with trace._extra_rings). returns k, the half size and the rows
        /// </summary>
        private static (int K, int Half, int Rows) Frame(Mat imageBgr, GridCalibration calibration, Mat work)
        {
            const double WorkRadius = 500.0;         // enlarge the image so the outer ring has at least this radius ...
            const double UpscaleBelowRadius = 450.0; // ... when it is smaller than this
            const int MaxUpscale = 6;                // ... by at most this factor
            const double MaxWorkPixels = 30e6;       // ... and to at most this many working pixels
            const double PadFraction = 0.03;         // rows beyond the outermost ring, fraction of its radius
            const double OuterSearchMax = 1.3;       // a ring arc outside the outer ring within this * R0 extends the search

            // 1. enlargement and polar rows
            double r0 = calibration.RingRadiiY[0];
            double rSearch = r0;
            foreach (OuterRingInk ink in calibration.RingInkBeyondOuter)
            {
                if (ink.Radius <= OuterSearchMax * r0) rSearch = Math.Max(rSearch, ink.Radius);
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

        #region Helper Function (Cost Map)
        /// <summary>
        /// polar cost of a colour candidate and the stroke width of its ink (port of the colour branch of trace._prepare and of
        /// trace._build_cost, which has no grid model, bridges or blobs for it): curve ink cheap, cheapest on its centre line;
        /// other ink cheap to cross; paper expensive
        /// </summary>
        private static (double[] Cost, double StrokeWidth) CostMap(Mat work, int k, int half, int rows, double rOuterWork, int[] meanRgb)
        {
            const int ChromaColoured = 30;      // max - min channel from which a pixel counts as coloured
            const double SpeckArea = 0.5;       // curve pieces smaller than this * stroke width^2 (and than 4 px) are specks
            const float CostPaper = 1.0f;       // paper, and outside the image
            const float CostOtherInk = 0.30f;   // dark ink, other colours, text
            const float CostCurve0 = 0.01f;     // curve cost = CostCurve0 + CostCurve1 / dt^2, dt = distance to the stroke edge ...
            const float CostCurve1 = 0.03f;     // ... so 0.04 at the edge and less towards the centre line
            const double HubStrokeWidths = 3.0; // within this many stroke widths of the centre curve ink costs CostOtherInk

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

            // 3. curve ink: the candidate's colour without text fringes, and its stroke width
            byte[] curve = DropTextFringes(ColourMask(chroma, hue, disc, meanRgb), dark, size, k, rOuterWork);
            double strokeWidth = StrokeWidth(curve, size);

            // 4. curve ink without specks, and its distance to the stroke edge
            (_, int[] labels, int[] stats) = Components(curve, size);
            double minArea = Math.Max(4.0, SpeckArea * strokeWidth * strokeWidth);
            byte[] kept = new byte[size * size];
            for (int i = 0; i < curve.Length; i++)
            {
                if (curve[i] != 0 && stats[labels[i] * 5 + (int)ConnectedComponentsTypes.Area] >= minArea) kept[i] = 255;
            }
            using Mat keptMat = MaskMat(kept, size);
            using Mat distanceMat = new Mat();
            Cv2.DistanceTransform(src: keptMat, dst: distanceMat, distanceType: DistanceTypes.L2, maskSize: DistanceTransformMasks.Mask5);
            float[] distance = new float[size * size];
            Marshal.Copy(distanceMat.Data, distance, 0, distance.Length);

            // 5. cartesian cost (float, as the Python)
            float[] cartesian = new float[size * size];
            for (int i = 0; i < cartesian.Length; i++)
            {
                if (kept[i] != 0)
                {
                    float edge = Math.Max(distance[i], 1.0f);
                    cartesian[i] = CostCurve0 + CostCurve1 / (edge * edge);
                }
                else
                {
                    cartesian[i] = (dark[i] || coloured[i] || curve[i] != 0) ? CostOtherInk : CostPaper;
                }
            }

            // 6. polar cost: at the hub, where lobes meet, ink is only cheap to cross (else a path round the centre would win); centre blocked
            using Mat cartesianMat = new Mat(size, size, MatType.CV_32FC1);
            Marshal.Copy(cartesian, 0, cartesianMat.Data, cartesian.Length);
            float[] polar = PolarUnwrap(cartesianMat, half, rows, CostPaper);
            int hubRows = (int)Math.Round(HubStrokeWidths * strokeWidth);
            int blockedRows = (int)Math.Round(InnerFraction * rOuterWork);
            double[] cost = new double[polar.Length];
            for (int index = 0; index < polar.Length; index++)
            {
                int row = index % rows;
                float value = (row < hubRows) ? Math.Max(polar[index], CostOtherInk) : polar[index];
                cost[index] = (row < blockedRows) ? 4 * CostPaper : value;
            }
            return (cost, strokeWidth);
        }
        #endregion

        #region Helper Function (Colour Mask)
        /// <summary>
        /// disc pixels of the candidate's colour: clearly coloured and close to its hue, 0 / 255 (port of trace._colour_mask).
        /// chroma = max - min channel and hue = OpenCV hue 0..179 of every pixel
        /// </summary>
        private static byte[] ColourMask(byte[] chroma, byte[] hue, bool[] disc, int[] meanRgb)
        {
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
                if (disc[i] && chroma[i] >= threshold && hueDifference <= HueTolerance) mask[i] = 255;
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
            (int count, int[] labels, int[] stats) = Components(curve, size);
            if (count <= 1) return curve;
            byte[] notDark = new byte[dark.Length];
            for (int i = 0; i < dark.Length; i++)
            {
                notDark[i] = dark[i] ? (byte)0 : (byte)255;
            }
            using Mat notDarkMat = MaskMat(notDark, size);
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
        private static double StrokeWidth(byte[] mask, int size)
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

        #region Helper Function (Components)
        /// <summary>
        /// 8-connected pieces of a square mask: count (label 0 = background), label per pixel, stats [label * 5 + ConnectedComponentsTypes]
        /// </summary>
        private static (int Count, int[] Labels, int[] Stats) Components(byte[] mask, int size)
        {
            using Mat maskMat = MaskMat(mask, size);
            using Mat labels = new Mat();
            using Mat stats = new Mat();
            using Mat centroids = new Mat();
            int count = Cv2.ConnectedComponentsWithStats(image: maskMat, labels: labels, stats: stats, centroids: centroids,
                                                         connectivity: PixelConnectivity.Connectivity8, ltype: MatType.CV_32S);
            int[] labelValues = new int[mask.Length];
            int[] statValues = new int[count * 5];
            Marshal.Copy(labels.Data, labelValues, 0, labelValues.Length);
            Marshal.Copy(stats.Data, statValues, 0, statValues.Length);
            return (count, labelValues, statValues);
        }
        #endregion

        #region Helper Function (Mask Mat)
        /// <summary>
        /// square mask -> new 8-bit Mat with the same pixels. the caller disposes it
        /// </summary>
        private static Mat MaskMat(byte[] mask, int size)
        {
            Mat mat = new Mat(size, size, MatType.CV_8UC1);
            Marshal.Copy(mask, 0, mat.Data, mask.Length);
            return mat;
        }
        #endregion

        #region Helper Function (Polar Unwrap)
        /// <summary>
        /// float image of the working frame sampled bilinearly at radius r = 0 .. rows - 1 working px and azimuth j / 10 deg,
        /// [j * rows + r]; outside the image -> borderValue (port of trace._unwrap with the polar maps of trace._frame)
        /// </summary>
        private static float[] PolarUnwrap(Mat image, int half, int rows, float borderValue)
        {
            // 1. x = half + r sin(azimuth), y = half - r cos(azimuth), OpenCV pixel-centre coordinates
            float[] mapX = new float[ColumnCount * rows];
            float[] mapY = new float[ColumnCount * rows];
            for (int j = 0; j < ColumnCount; j++)
            {
                double azimuth = j * 360.0 / ColumnCount * (Math.PI / 180.0);
                double sin = Math.Sin(azimuth);
                double cos = Math.Cos(azimuth);
                for (int r = 0; r < rows; r++)
                {
                    mapX[j * rows + r] = (float)(half + r * sin - 0.5);
                    mapY[j * rows + r] = (float)(half - r * cos - 0.5);
                }
            }

            // 2. one remap
            using Mat matX = new Mat(ColumnCount, rows, MatType.CV_32FC1);
            using Mat matY = new Mat(ColumnCount, rows, MatType.CV_32FC1);
            using Mat polar = new Mat();
            Marshal.Copy(mapX, 0, matX.Data, mapX.Length);
            Marshal.Copy(mapY, 0, matY.Data, mapY.Length);
            Cv2.Remap(src: image, dst: polar, map1: matX, map2: matY, interpolation: InterpolationFlags.Linear,
                      borderMode: BorderTypes.Constant, borderValue: new Scalar(borderValue));
            float[] values = new float[mapX.Length];
            Marshal.Copy(polar.Data, values, 0, values.Length);
            return values;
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
        /// (port of trace._span). returns the columns startColumn + 1 .. endColumn and the entry and exit row of each
        /// </summary>
        private static (int[] Columns, int[] EntryRows, int[] ExitRows) Span(double[] cost, int rows, int startColumn, int startRow, int endColumn, int endRow)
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
            (_, int[] entry) = Run(cost, rows, columns, start);
            (int[] entryRows, int[] exitRows) = Backtrack(entry, rows, endRow);
            return (columns, entryRows, exitRows);
        }
        #endregion

        #region Helper Function (Refine)
        /// <summary>
        /// sub-pixel radius per column in working px: the centroid of the curve-cost run round the path where it is not steep,
        /// the stroke centre weighted most; elsewhere the middle of entry and exit row (port of trace._refine)
        /// </summary>
        private static double[] Refine(double[] cost, int rows, int[] entryRows, int[] exitRows, double strokeWidth)
        {
            const double Threshold = 0.01 + 0.03 + 1e-3; // curve cost at the stroke edge, plus 0.001
            const double RunStrokeWidths = 4.0;          // centring only on radial ink runs shorter than this many stroke widths

            int limit = Math.Max(6, (int)Math.Round(RunStrokeWidths * strokeWidth));
            double[] radii = new double[ColumnCount];
            for (int j = 0; j < ColumnCount; j++)
            {
                // 1. steep column or not on curve ink -> the middle of entry and exit row
                double middle = (entryRows[j] + exitRows[j]) / 2.0;
                radii[j] = middle;
                int start = j * rows;
                int m = (int)Math.Round(middle);
                if (Math.Abs(exitRows[j] - entryRows[j]) > 1 || cost[start + m] > Threshold) continue;

                // 2. the run of curve cost round the path; a long radial run is a steep stroke -> keep the middle
                int a = m;
                while (a - 1 >= 0 && cost[start + a - 1] <= Threshold && m - a < limit) a--;
                int b = m;
                while (b + 1 < rows && cost[start + b + 1] <= Threshold && b - m < limit) b++;
                if (m - a >= limit || b - m >= limit) continue;

                // 3. centroid weighted by how far below the threshold each row is
                double weightSum = 0.0;
                double moment = 0.0;
                for (int r = a; r <= b; r++)
                {
                    double weight = Threshold - cost[start + r] + 1e-4;
                    weightSum += weight;
                    moment += r * weight;
                }
                radii[j] = moment / weightSum;
            }
            return radii;
        }
        #endregion
    }
}
