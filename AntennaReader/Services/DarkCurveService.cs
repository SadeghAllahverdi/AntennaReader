using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using AntennaReader.Models;
using OpenCvSharp;

namespace AntennaReader.Services
{
    /// <summary>
    /// Tells curve from grid when the pattern curve is black or grey like the grid itself (GridCalibration.DarkCurve): run-length filter,
    /// grid model, bridges and blobs for CurveTracerService. Port of the dark-candidate steps of engine/antenna_engine/trace.py.
    /// Frames as in CurveTracerService; working masks are [y * size + x], polar masks [column * rows + row].
    /// Every pixel constant is a multiple of the outer radius or of the measured stroke width.
    /// </summary>
    internal static class DarkCurveService
    {
        #region Attributes
        private const int ColumnCount = CurveTracerService.ColumnCount;
        private const double ColumnsPerRadian = ColumnCount / (2 * Math.PI);
        // one spoke: its polar column (fractional, may lie past the last one) and the half-width in columns of the zone round it per row
        private readonly record struct SpokeZone(double Column, double[] HalfWidths);
        #endregion

        #region Helper Function (Keep Long Runs)
        /// <summary>
        /// ink on a straight all-ink run of 0.05 R0 in one of 24 directions, 0 / 255: no dotted grid lines, dots or text (port of
        /// trace._keep_long_runs). runs are looked for in the ink grown by one pixel, so that a thin, slowly bending curve still holds one
        /// </summary>
        public static byte[] KeepLongRuns(bool[] ink, int size, double rOuterWork)
        {
            const double RunLengthFraction = 0.05; // run length, fraction of R0 ...
            const int MinRunLength = 5;            // ... and at least this many working px
            const int DirectionCount = 24;

            // 1. the ink grown by one pixel
            byte[] kept = new byte[size * size];
            for (int i = 0; i < ink.Length; i++)
            {
                if (ink[i]) kept[i] = 255;
            }
            using Mat inkMat = NumericHelpers.MaskMat(kept, size);
            using Mat cross = Cv2.GetStructuringElement(MorphShapes.Cross, new OpenCvSharp.Size(3, 3));
            using Mat grown = new Mat();
            Cv2.Dilate(src: inkMat, dst: grown, element: cross);

            // 2. opened with a straight line in every direction
            int length = Math.Max((int)Math.Round(RunLengthFraction * rOuterWork) | 1, MinRunLength);
            double centre = (length - 1) / 2.0;
            using Mat runs = new Mat(size, size, MatType.CV_8UC1, Scalar.Black);
            using Mat opened = new Mat();
            for (int i = 0; i < DirectionCount; i++)
            {
                double dx = centre * Math.Cos(Math.PI * i / DirectionCount);
                double dy = centre * Math.Sin(Math.PI * i / DirectionCount);
                using Mat line = new Mat(length, length, MatType.CV_8UC1, Scalar.Black);
                Cv2.Line(img: line, pt1: new OpenCvSharp.Point((int)Math.Round(centre - dx), (int)Math.Round(centre - dy)),
                         pt2: new OpenCvSharp.Point((int)Math.Round(centre + dx), (int)Math.Round(centre + dy)), color: Scalar.White, thickness: 1);
                Cv2.MorphologyEx(src: grown, dst: opened, op: MorphTypes.Open, element: line);
                Cv2.BitwiseOr(runs, opened, runs);
            }

            // 3. only original ink
            Cv2.BitwiseAnd(runs, inkMat, runs);
            Marshal.Copy(runs.Data, kept, 0, kept.Length);
            return kept;
        }
        #endregion

        #region Helper Function (Structural Grid)
        /// <summary>
        /// ink pixels of the solid grid, ring bands and spokes, found in the polar ink (port of trace._structural_grid with _detect_grid
        /// and _to_polar_index; Python numbers the grid elements, but of dark ink it only uses whether a pixel is grid)
        /// </summary>
        public static bool[] StructuralGrid(byte[] ink, int half, int rows, int k, double rOuterWork, GridCalibration calibration, double strokeWidth)
        {
            // 1. polar ink
            int size = 2 * half;
            using Mat inkMat = NumericHelpers.MaskMat(ink, size);
            using Mat inkFloat = new Mat();
            inkMat.ConvertTo(inkFloat, MatType.CV_32FC1);
            float[] polar = NumericHelpers.PolarUnwrap(inkFloat, half, rows, ColumnCount, 0.0f);
            bool[] polarInk = new bool[polar.Length];
            for (int i = 0; i < polar.Length; i++)
            {
                polarInk[i] = polar[i] >= 127.5f;
            }

            // 2. polar grid: the spokes, and the ink of the ring rows
            List<double> calibratedRows = calibration.RingRadiiY.Concat(CurveTracerService.ExtraRings(calibration)).Select(r => r * k).ToList();
            bool[] ringRow = RingRows(polarInk, rows, calibratedRows, strokeWidth);
            List<SpokeZone> zones = SpokeZones(polarInk, rows, ringRow, rOuterWork, strokeWidth, calibration);
            bool[] polarGrid = SpokeInk(polarInk, rows, zones, rOuterWork);
            for (int i = 0; i < polarGrid.Length; i++)
            {
                polarGrid[i] |= polarInk[i] && ringRow[i % rows];
            }

            // 3. back to the working frame, nearest polar pixel (float, as the Python)
            byte[] grid = new byte[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x + 0.5f - half;
                    float dy = y + 0.5f - half;
                    int row = (int)MathF.Round(MathF.Sqrt(dx * dx + dy * dy));
                    float azimuth = MathF.Atan2(dx, -dy);
                    int column = (int)MathF.Round(((azimuth < 0) ? azimuth + MathF.Tau : azimuth) * (float)ColumnsPerRadian) % ColumnCount;
                    if (row < rows && polarGrid[column * rows + row]) grid[y * size + x] = 255;
                }
            }

            // 4. grown by one pixel to swallow the resampling fringe; ink only
            using Mat gridMat = NumericHelpers.MaskMat(grid, size);
            using Mat square = Cv2.GetStructuringElement(MorphShapes.Rect, new OpenCvSharp.Size(3, 3));
            Cv2.Dilate(src: gridMat, dst: gridMat, element: square);
            Cv2.BitwiseAnd(gridMat, inkMat, gridMat);
            Marshal.Copy(gridMat.Data, grid, 0, grid.Length);
            return Array.ConvertAll(grid, value => value != 0);
        }
        #endregion

        #region Helper Function (Ring Rows)
        /// <summary>
        /// polar rows with a high ink fraction; near a calibrated ring less is enough (ring part of trace._detect_grid)
        /// </summary>
        private static bool[] RingRows(bool[] polarInk, int rows, List<double> calibratedRows, double strokeWidth)
        {
            const double FreeFraction = 0.50;       // a ring anywhere: at least this share of the row is ink
            const double CalibratedFraction = 0.30; // a calibrated ring: at least this share of the best row near it
            const double WindowStrokeWidths = 1.5;  // near = within this many stroke widths, at least 4 rows
            const double MarginStrokeWidths = 0.3;  // rows added on either side of a ring band, at least 1

            // 1. ink fraction per row
            double[] fraction = new double[rows];
            for (int i = 0; i < polarInk.Length; i++)
            {
                if (polarInk[i]) fraction[i % rows] += 1.0;
            }
            bool[] candidate = new bool[rows];
            for (int r = 0; r < rows; r++)
            {
                fraction[r] /= ColumnCount;
                candidate[r] = fraction[r] >= FreeFraction;
            }

            // 2. near every calibrated ring the rows with at least half the ink of the best one
            int window = Math.Max(4, (int)Math.Round(WindowStrokeWidths * strokeWidth));
            foreach (double calibratedRow in calibratedRows)
            {
                int first = (int)Math.Max(0, Math.Floor(calibratedRow - window));
                int end = (int)Math.Min(rows, Math.Ceiling(calibratedRow + window + 1));
                double best = 0.0;
                for (int r = first; r < end; r++)
                {
                    best = Math.Max(best, fraction[r]);
                }
                for (int r = first; r < end && best >= CalibratedFraction; r++)
                {
                    candidate[r] |= fraction[r] >= 0.5 * best;
                }
            }

            // 3. with a margin
            int margin = Math.Max(1, (int)Math.Round(MarginStrokeWidths * strokeWidth));
            bool[] ringRow = new bool[rows];
            foreach ((int start, int end) in Runs(candidate))
            {
                for (int r = Math.Max(0, start - margin); r < Math.Min(rows, end + margin); r++)
                {
                    ringRow[r] = true;
                }
            }
            return ringRow;
        }
        #endregion

        #region Helper Function (Spoke Zones)
        /// <summary>
        /// zones round the polar columns that are mostly ink over the outer part of the plot, ring rows excluded, and lie on a spoke of the
        /// calibration: the flanks of a narrow null are radial too and must stay curve (spoke search of trace._detect_grid, _spoke_lattice)
        /// </summary>
        private static List<SpokeZone> SpokeZones(bool[] polarInk, int rows, bool[] ringRow, double rOuterWork, double strokeWidth, GridCalibration calibration)
        {
            const double BandInner = 0.30;          // the outer part, fractions of R0
            const double BandOuter = 0.97;
            const int Grow = 2;                     // columns on either side that count as the same column
            const double InkFraction = 0.45;        // a spoke column is ink on at least this share of the rows
            const double LatticeToleranceDeg = 1.5; // farther than this from every calibrated spoke -> no spoke
            const double SlackStrokeWidths = 1.0;   // the zone is this much wider than the spoke on either side, at least 2 px

            // 1. rows of the outer part between the rings
            List<SpokeZone> zones = new List<SpokeZone>();
            List<int> bandRows = new List<int>();
            for (int r = (int)(BandInner * rOuterWork); r < (int)Math.Min(rows, BandOuter * rOuterWork); r++)
            {
                if (!ringRow[r]) bandRows.Add(r);
            }
            if (bandRows.Count == 0) return zones;

            // 2. columns that are ink on enough of them
            bool[] spokeColumn = new bool[ColumnCount];
            for (int j = 0; j < ColumnCount; j++)
            {
                int inkCount = 0;
                foreach (int r in bandRows)
                {
                    bool isInk = false;
                    for (int offset = -Grow; offset <= Grow && !isInk; offset++)
                    {
                        isInk = polarInk[Mod(j + offset, ColumnCount) * rows + r];
                    }
                    if (isInk) inkCount++;
                }
                spokeColumn[j] = (double)inkCount / bandRows.Count >= InkFraction;
            }

            // 3. every run of such columns on the lattice -> a zone as wide as the spoke plus the slack
            int shift = FirstFalse(spokeColumn);
            double slack = Math.Max(2.0, SlackStrokeWidths * strokeWidth);
            double meanRow = bandRows.Average();
            foreach ((int start, int end) in Runs(Rolled(spokeColumn, shift)))
            {
                double column = (start + end - 1) / 2.0 + shift;
                double azimuth = column * 360.0 / ColumnCount + calibration.RotationDeg;
                if (calibration.SpokeAnglesDeg.Count > 0 && calibration.SpokeAnglesDeg.Min(a => AngleDifference(azimuth, a)) > LatticeToleranceDeg) continue;
                double widthPx = Math.Max(1.0, end - start - 2 * Grow) / ColumnsPerRadian * meanRow;
                double[] halfWidths = new double[rows];
                for (int r = 0; r < rows; r++)
                {
                    halfWidths[r] = Math.Min((widthPx / 2 + slack) / Math.Max(r, 1) * ColumnsPerRadian, ColumnCount / 8);
                }
                zones.Add(new SpokeZone(column, halfWidths));
            }
            return zones;
        }
        #endregion

        #region Helper Function (Spoke Ink)
        /// <summary>
        /// polar ink on the spokes' lines, at the radii where half of the spokes exist or the spoke and its partners at 90, 180 and 270 deg
        /// do; a lone radial run on a spoke's extension, a null stem, stays curve (spoke part of trace._detect_grid)
        /// </summary>
        private static bool[] SpokeInk(bool[] polarInk, int rows, List<SpokeZone> zones, double rOuterWork)
        {
            const double PartnerToleranceDeg = 1.5;

            // 1. every spoke's ink, the rows it is present in, and in how many spokes each row is
            bool[] radialInk = RadialInk(polarInk, rows, rOuterWork);
            bool[] candidate = SpokeCandidates(polarInk, radialInk, rows, zones);
            List<List<int>> pixels = new List<List<int>>();
            List<bool[]> present = new List<bool[]>();
            int[] presentCount = new int[rows];
            foreach (SpokeZone zone in zones)
            {
                (List<int> spokePixels, bool[] spokeRows) = FitSpoke(candidate, radialInk, rows, zone, rOuterWork);
                pixels.Add(spokePixels);
                present.Add(spokeRows);
                for (int r = 0; r < rows; r++)
                {
                    if (spokeRows[r]) presentCount[r]++;
                }
            }

            // 2. the ink at the accepted rows
            double[] azimuths = zones.Select(zone => zone.Column % ColumnCount * 360.0 / ColumnCount).ToArray();
            bool[] spokeInk = new bool[polarInk.Length];
            for (int i = 0; i < zones.Count; i++)
            {
                List<bool[]> partners = new List<bool[]>();
                for (int turn = 90; turn <= 270; turn += 90)
                {
                    double[] distances = azimuths.Select(azimuth => AngleDifference(azimuth - azimuths[i], turn)).ToArray();
                    int nearest = Array.IndexOf(distances, distances.Min());
                    if (distances[nearest] <= PartnerToleranceDeg) partners.Add(present[nearest]);
                }
                foreach (int pixel in pixels[i])
                {
                    int r = pixel % rows;
                    spokeInk[pixel] |= 2 * presentCount[r] >= zones.Count ||
                                       (partners.Count == 3 && present[i][r] && partners[0][r] && partners[1][r] && partners[2][r]);
                }
            }
            return spokeInk;
        }
        #endregion

        #region Helper Function (Radial Ink)
        /// <summary>
        /// polar ink in or next to a radial stretch that is mostly ink (V of trace._detect_grid)
        /// </summary>
        private static bool[] RadialInk(bool[] polarInk, int rows, double rOuterWork)
        {
            const double LengthFraction = 0.06; // length of the stretch, fraction of R0
            const double Density = 0.6;         // share of it that is ink

            int length = Math.Max(9, (int)(LengthFraction * rOuterWork) | 1);
            int reach = length / 8;
            bool[] radialInk = new bool[polarInk.Length];
            int[] inkBefore = new int[rows + 1];
            bool[] dense = new bool[rows];
            for (int start = 0; start < polarInk.Length; start += rows)
            {
                // 1. rows with enough ink round them; outside the column there is none
                for (int r = 0; r < rows; r++)
                {
                    inkBefore[r + 1] = inkBefore[r] + (polarInk[start + r] ? 1 : 0);
                }
                for (int r = 0; r < rows; r++)
                {
                    int inkCount = inkBefore[Math.Min(rows, r + length / 2 + 1)] - inkBefore[Math.Max(0, r - length / 2)];
                    dense[r] = (double)inkCount / length >= Density;
                }

                // 2. ink within reach of one
                for (int r = 0; r < rows; r++)
                {
                    if (!polarInk[start + r]) continue;
                    for (int near = Math.Max(0, r - reach); near <= Math.Min(rows - 1, r + reach); near++)
                    {
                        radialInk[start + r] |= dense[near];
                    }
                }
            }
            return radialInk;
        }
        #endregion

        #region Helper Function (Spoke Candidates)
        /// <summary>
        /// polar ink inside the zones whose run across the columns holds radial ink (candm of trace._detect_grid)
        /// </summary>
        private static bool[] SpokeCandidates(bool[] polarInk, bool[] radialInk, int rows, List<SpokeZone> zones)
        {
            // 1. the zones, and the first column that none touches: no run crosses it
            bool[] inZone = new bool[polarInk.Length];
            bool[] zoneColumn = new bool[ColumnCount];
            foreach (SpokeZone zone in zones)
            {
                for (int r = 0; r < rows; r++)
                {
                    for (int j = (int)Math.Ceiling(zone.Column - zone.HalfWidths[r]); j <= zone.Column + zone.HalfWidths[r]; j++)
                    {
                        inZone[Mod(j, ColumnCount) * rows + r] = true;
                        zoneColumn[Mod(j, ColumnCount)] = true;
                    }
                }
            }
            int shift = FirstFalse(zoneColumn);

            // 2. per row the runs of zone ink that hold radial ink
            bool[] candidate = new bool[polarInk.Length];
            bool[] zoneInk = new bool[ColumnCount];
            for (int r = 0; r < rows; r++)
            {
                for (int j = 0; j < ColumnCount; j++)
                {
                    zoneInk[j] = polarInk[j * rows + r] && inZone[j * rows + r];
                }
                foreach ((int start, int end) in Runs(Rolled(zoneInk, shift)))
                {
                    bool isRadial = false;
                    for (int j = start; j < end; j++)
                    {
                        isRadial |= radialInk[(j + shift) % ColumnCount * rows + r];
                    }
                    for (int j = start; j < end; j++)
                    {
                        candidate[(j + shift) % ColumnCount * rows + r] = isRadial;
                    }
                }
            }
            return candidate;
        }
        #endregion

        #region Helper Function (Fit Spoke)
        /// <summary>
        /// candidate pixels on a robust straight line through one zone's radial ink, which need not pass the centre, and the rows that ink
        /// is in; hardly any radial ink -> none (spoke loop of trace._detect_grid)
        /// </summary>
        private static (List<int> Pixels, bool[] Present) FitSpoke(bool[] candidate, bool[] radialInk, int rows, SpokeZone zone, double rOuterWork)
        {
            const int MinPixels = 20;        // radial ink pixels a line fit needs
            const double HubFraction = 0.02; // the zone is no wider than at this radius, fraction of R0
            const int FitRounds = 3;
            const int PresentGrow = 3;       // a spoke is present this many rows beyond its ink

            // 1. the zone's candidates, working px about the centre
            int centre = (int)Math.Round(zone.Column);
            int span = (int)Math.Ceiling(zone.HalfWidths[Math.Max(3, (int)(HubFraction * rOuterWork))]) + 1;
            List<(int Pixel, double X, double Y)> zonePixels = new List<(int Pixel, double X, double Y)>();
            for (int j = centre - span; j <= centre + span; j++)
            {
                int start = Mod(j, ColumnCount) * rows;
                double sin = Math.Sin(j / ColumnsPerRadian);
                double cos = Math.Cos(j / ColumnsPerRadian);
                for (int r = 0; r < rows; r++)
                {
                    if (candidate[start + r] && Math.Abs(j - zone.Column) <= zone.HalfWidths[r]) zonePixels.Add((start + r, r * sin, r * cos));
                }
            }
            List<(int Pixel, double X, double Y)> radial = zonePixels.Where(p => radialInk[p.Pixel]).ToList();
            bool[] present = new bool[rows];
            if (radial.Count < MinPixels) return (new List<int>(), present);

            // 2. total-least-squares line, refitted to the pixels within its half-width
            double meanX = 0.0;
            double meanY = 0.0;
            double direction = 0.0;
            double halfWidth = 0.0;
            double Distance((int Pixel, double X, double Y) p) => Math.Abs((p.Y - meanY) * Math.Cos(direction) - (p.X - meanX) * Math.Sin(direction));
            List<(int Pixel, double X, double Y)> line = radial;
            for (int round = 0; round < FitRounds; round++)
            {
                meanX = line.Average(p => p.X);
                meanY = line.Average(p => p.Y);
                double xx = line.Sum(p => (p.X - meanX) * (p.X - meanX));
                double yy = line.Sum(p => (p.Y - meanY) * (p.Y - meanY));
                double xy = line.Sum(p => (p.X - meanX) * (p.Y - meanY));
                direction = 0.5 * Math.Atan2(2 * xy, xx - yy);
                halfWidth = 2.0 * NumericHelpers.Percentile(line.Select(Distance).ToArray(), 50.0) + 1.0;
                line = radial.Where(p => Distance(p) <= halfWidth).ToList();
            }

            // 3. the rows of the line's radial ink, and every candidate on the line
            foreach ((int pixel, _, _) in line)
            {
                for (int r = Math.Max(0, pixel % rows - PresentGrow); r <= Math.Min(rows - 1, pixel % rows + PresentGrow); r++)
                {
                    present[r] = true;
                }
            }
            return (zonePixels.Where(p => Distance(p) <= halfWidth).Select(p => p.Pixel).ToList(), present);
        }
        #endregion

        #region Helper Function (Bridges)
        /// <summary>
        /// grid pixels under which the curve goes on: patches of grid near curve ink that touch two different pieces of it
        /// (bridge part of trace._build_cost)
        /// </summary>
        public static bool[] Bridges(byte[] curve, bool[] grid, int size, double strokeWidth)
        {
            const double ReachStrokeWidths = 2.0; // near = within this many stroke widths, at least 3 px

            // 1. patches of grid near curve ink
            int reach = Math.Max(3, (int)Math.Round(ReachStrokeWidths * strokeWidth));
            using Mat curveMat = NumericHelpers.MaskMat(curve, size);
            using Mat ellipse = Cv2.GetStructuringElement(MorphShapes.Ellipse, new OpenCvSharp.Size(2 * reach + 1, 2 * reach + 1));
            using Mat nearMat = new Mat();
            Cv2.Dilate(src: curveMat, dst: nearMat, element: ellipse);
            byte[] near = new byte[size * size];
            Marshal.Copy(nearMat.Data, near, 0, near.Length);
            for (int i = 0; i < near.Length; i++)
            {
                if (!grid[i]) near[i] = 0;
            }
            (_, int[] pieces, _) = NumericHelpers.Components(curve, size);
            (int patchCount, int[] patches, _) = NumericHelpers.Components(near, size);

            // 2. lowest and highest piece among the 8 neighbours of every patch
            int[] lowest = new int[patchCount];
            int[] highest = new int[patchCount];
            Array.Fill(lowest, int.MaxValue);
            for (int y = 1; y < size - 1; y++)
            {
                for (int x = 1; x < size - 1; x++)
                {
                    int patch = patches[y * size + x];
                    if (patch == 0) continue;
                    for (int neighbour = 0; neighbour < 9; neighbour++)
                    {
                        int piece = pieces[(y + neighbour / 3 - 1) * size + x + neighbour % 3 - 1];
                        if (piece == 0) continue;
                        lowest[patch] = Math.Min(lowest[patch], piece);
                        highest[patch] = Math.Max(highest[patch], piece);
                    }
                }
            }

            // 3. the patches that touch two
            bool[] bridge = new bool[size * size];
            for (int i = 0; i < bridge.Length; i++)
            {
                bridge[i] = patches[i] != 0 && highest[patches[i]] > lowest[patches[i]];
            }
            return bridge;
        }
        #endregion

        #region Helper Function (Blobs)
        /// <summary>
        /// curve ink in pieces, joined by their bridges, too small for a curve: labels, clutter (blob part of trace._build_cost)
        /// </summary>
        public static bool[] Blobs(byte[] curve, bool[] bridge, int size, double rOuterWork)
        {
            const double BlobFraction = 0.075; // smaller than this * R0

            byte[] joined = new byte[size * size];
            for (int i = 0; i < joined.Length; i++)
            {
                if (curve[i] != 0 || bridge[i]) joined[i] = 255;
            }
            (_, int[] labels, int[] stats) = NumericHelpers.Components(joined, size);
            bool[] blob = new bool[size * size];
            for (int i = 0; i < blob.Length; i++)
            {
                if (curve[i] == 0) continue;
                int extent = Math.Max(stats[labels[i] * 5 + (int)ConnectedComponentsTypes.Width], stats[labels[i] * 5 + (int)ConnectedComponentsTypes.Height]);
                blob[i] = extent < BlobFraction * rOuterWork;
            }
            return blob;
        }
        #endregion

        #region Helper Function (Runs)
        /// <summary>
        /// start and exclusive end of every run of true values (port of trace._runs)
        /// </summary>
        private static List<(int Start, int End)> Runs(bool[] values)
        {
            List<(int Start, int End)> runs = new List<(int Start, int End)>();
            int start = 0;
            for (int i = 1; i <= values.Length; i++)
            {
                if (i < values.Length && values[i] == values[start]) continue;
                if (values[start]) runs.Add((start, i));
                start = i;
            }
            return runs;
        }
        #endregion

        #region Helper Function (Rolled)
        /// <summary>
        /// the same values starting at index shift, so that a run over the ends becomes one
        /// </summary>
        private static bool[] Rolled(bool[] values, int shift)
        {
            bool[] rolled = new bool[values.Length];
            Array.Copy(values, shift, rolled, 0, values.Length - shift);
            Array.Copy(values, 0, rolled, values.Length - shift, shift);
            return rolled;
        }
        #endregion

        #region Helper Function (First False)
        /// <summary>
        /// index of the first false value; 0 if all are true
        /// </summary>
        private static int FirstFalse(bool[] values)
        {
            return Math.Max(0, Array.IndexOf(values, false));
        }
        #endregion

        #region Helper Function (Mod)
        /// <summary>
        /// value modulo count, 0 .. count - 1 also for a negative value
        /// </summary>
        private static int Mod(int value, int count)
        {
            return (value % count + count) % count;
        }
        #endregion

        #region Helper Function (Angle Difference)
        /// <summary>
        /// size of the angle between two azimuths, 0 .. 180 deg
        /// </summary>
        private static double AngleDifference(double a, double b)
        {
            double turned = (a - b + 180.0) % 360.0;
            return Math.Abs(((turned < 0) ? turned + 360.0 : turned) - 180.0);
        }
        #endregion
    }
}
