using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using AntennaReader.Infrastructure;
using AntennaReader.Models;
using OpenCvSharp;

namespace AntennaReader.Services
{
    /// <summary>
    /// Pictures of every stage of a trace for the debug folder (Ctrl+Alt+H), painted from what the engine keeps anyway:
    /// the grid, the cost map, the path and the check.
    /// </summary>
    public static class TraceDebugService
    {
        #region Attributes
        private const int ColumnCount = CurveTracerService.ColumnCount;
        // colours, BGR
        private static readonly Scalar Black = new Scalar(0, 0, 0);
        private static readonly Scalar White = new Scalar(255, 255, 255);
        private static readonly Scalar Grey = new Scalar(150, 150, 150);
        private static readonly Scalar Red = new Scalar(0, 0, 255);
        private static readonly Scalar Green = new Scalar(0, 160, 0);
        private static readonly Scalar Blue = new Scalar(255, 120, 0);
        private static readonly Scalar LightBlue = new Scalar(255, 200, 120);
        private static readonly Scalar Purple = new Scalar(200, 0, 200);
        private static readonly Scalar Yellow = new Scalar(0, 200, 255);
        private static readonly Scalar Orange = new Scalar(0, 110, 255);
        private static readonly Scalar Blocked = new Scalar(200, 230, 255);
        #endregion

        #region Helper Function (Write Pictures)
        /// <summary>
        /// writes the stage pictures of a trace into a folder of their own, named after the picture, and returns that folder.
        /// a small plot is drawn k times enlarged, as the engine works on it
        /// </summary>
        public static string WritePictures(Mat image, string pictureName, TracePreparation preparation, TraceResult trace, TraceCheck check)
        {
            string folder = Path.Combine(AppPaths.DebugFolder, pictureName);
            Directory.CreateDirectory(folder);
            int k = preparation.UpscaleFactor;
            using Mat imageBgr = NumericHelpers.AsBgr(image);
            using Mat scan = new Mat();
            Cv2.Resize(src: imageBgr, dst: scan, dsize: new Size(image.Width * k, image.Height * k), fx: 0, fy: 0, interpolation: InterpolationFlags.Cubic);

            Save(folder, "1_grid.png", GridPicture(scan, preparation.Calibration, k));
            Save(folder, "2_ink_classes.png", InkClassPicture(scan.Size(), preparation));
            Save(folder, "3_cost_map.png", CostMapPicture(preparation, trace));
            Save(folder, "4_traced_curve.png", TracePicture(scan, preparation.Calibration, trace, k));
            Save(folder, "5_check.png", CheckPicture(scan, preparation.Calibration, trace, check, k));
            File.WriteAllLines(Path.Combine(folder, "5_check.txt"), check.Sectors.Select(sector => sector.Message).Concat(check.Blockers));
            return folder;
        }
        #endregion

        #region Helper Function (Grid Picture)
        /// <summary>
        /// stage 1, the grid found on the scan: centre, rings (ring ink beyond the outer ring lighter) and spokes
        /// </summary>
        private static Mat GridPicture(Mat scan, GridCalibration grid, int k)
        {
            Mat picture = scan.Clone();
            Point centre = new Point(grid.CentreX * k, grid.CentreY * k);
            foreach (double angleDeg in grid.SpokeAnglesDeg)
            {
                // the spoke angles hold the grid rotation already
                Cv2.Line(picture, centre, ImagePoint(grid, angleDeg - grid.RotationDeg, grid.RingRadiiY[0], k), Green, 1, LineTypes.AntiAlias);
            }
            for (int i = 0; i < grid.RingRadiiY.Count; i++)
            {
                DrawRing(picture, grid, grid.RingRadiiX[i], grid.RingRadiiY[i], k, Blue);
            }
            foreach (OuterRingInk ring in grid.RingInkBeyondOuter)
            {
                DrawRing(picture, grid, ring.Radius * grid.AspectXOverY, ring.Radius, k, LightBlue);
            }
            Cv2.DrawMarker(picture, centre, Red, MarkerTypes.Cross, 20, 2);
            DrawLegend(picture, ("centre", Red), ($"{grid.RingRadiiY.Count} rings", Blue), ("ring ink outside", LightBlue), ($"{grid.SpokeAnglesDeg.Count} spokes", Green));
            return picture;
        }
        #endregion

        #region Helper Function (Ink Class Picture)
        /// <summary>
        /// stage 2, what the engine takes every pixel of the scan for: the cost map laid back onto the scan, a colour per kind of ink
        /// </summary>
        private static Mat InkClassPicture(Size size, TracePreparation preparation)
        {
            byte[] pixels = new byte[size.Height * size.Width * 3];
            int k = preparation.UpscaleFactor;
            for (int y = 0; y < size.Height; y++)
            {
                for (int x = 0; x < size.Width; x++)
                {
                    (double azimuthDeg, double radius) = preparation.Calibration.ToPlotPolar((double)x / k, (double)y / k);
                    int row = (int)Math.Round(radius * k);
                    Scalar colour = (row < preparation.Rows) ? ClassColour(preparation.Cost[CurveTracerService.Column(azimuthDeg) * preparation.Rows + row]) : White;
                    SetPixel(pixels, (y * size.Width + x) * 3, colour);
                }
            }
            Mat picture = PixelMat(pixels, size);
            DrawClassLegend(picture);
            return picture;
        }
        #endregion

        #region Helper Function (Cost Map Picture)
        /// <summary>
        /// stage 3, the cost map as the path search sees it, unrolled: left to right 0 to 360 deg, bottom to top centre to rim,
        /// and the cheapest path found in it
        /// </summary>
        private static Mat CostMapPicture(TracePreparation preparation, TraceResult trace)
        {
            int rows = preparation.Rows;
            byte[] pixels = new byte[rows * ColumnCount * 3];
            for (int column = 0; column < ColumnCount; column++)
            {
                for (int row = 0; row < rows; row++)
                {
                    SetPixel(pixels, ((rows - 1 - row) * ColumnCount + column) * 3, ClassColour(preparation.Cost[column * rows + row]));
                }
            }
            Mat picture = PixelMat(pixels, new Size(ColumnCount, rows));
            for (int column = 0; column + 1 < ColumnCount; column++)
            {
                Cv2.Line(picture, new Point(column, rows - 1 - trace.RadiiDense[column] * preparation.UpscaleFactor),
                         new Point(column + 1, rows - 1 - trace.RadiiDense[column + 1] * preparation.UpscaleFactor), Red, 2, LineTypes.AntiAlias);
            }
            DrawClassLegend(picture, ("cheapest path", Red));
            return picture;
        }
        #endregion

        #region Helper Function (Trace Picture)
        /// <summary>
        /// stage 4, the traced curve on the scan: the path, the stretches the user drew with the pen, the tips the engine pinned
        /// and the user's anchors
        /// </summary>
        private static Mat TracePicture(Mat scan, GridCalibration grid, TraceResult trace, int k)
        {
            Mat picture = scan.Clone();
            DrawPath(picture, grid, trace, k, Red, 2, column => !trace.DrawnRadii.ContainsKey(column));
            DrawPath(picture, grid, trace, k, Yellow, 2, column => trace.DrawnRadii.ContainsKey(column));
            foreach ((double azimuthDeg, double radiusPx, TipSource source) in trace.Tips.Where(tip => tip.Source == TipSource.Auto))
            {
                Cv2.Circle(picture, ImagePoint(grid, azimuthDeg, radiusPx, k), 7, Blue, 2, LineTypes.AntiAlias);
            }
            foreach ((double azimuthDeg, double radiusPx) in trace.Anchors)
            {
                Cv2.Circle(picture, ImagePoint(grid, azimuthDeg, radiusPx, k), 7, Green, 2, LineTypes.AntiAlias);
            }
            DrawLegend(picture, ("traced curve", Red), ("drawn with the pen", Yellow), ("tip pinned by the engine", Blue), ("your anchor", Green));
            return picture;
        }
        #endregion

        #region Helper Function (Check Picture)
        /// <summary>
        /// stage 5, the check: the traced curve, thick where it is doubtful (the reasons are in 5_check.txt)
        /// </summary>
        private static Mat CheckPicture(Mat scan, GridCalibration grid, TraceResult trace, TraceCheck check, int k)
        {
            bool[] isDoubtful = new bool[360];
            foreach ((int fromDeg, int toDeg, string _) in check.Sectors)
            {
                for (int degree = fromDeg; degree != (toDeg + 1) % 360; degree = (degree + 1) % 360)
                {
                    isDoubtful[degree] = true;
                }
            }
            int perDegree = ColumnCount / 360;
            Mat picture = scan.Clone();
            DrawPath(picture, grid, trace, k, Green, 1, column => !isDoubtful[(column + perDegree / 2) / perDegree % 360]);
            DrawPath(picture, grid, trace, k, Orange, 5, column => isDoubtful[(column + perDegree / 2) / perDegree % 360]);
            DrawLegend(picture, ("fine", Green), ($"doubtful: {check.Sectors.Count} places", Orange), ($"reasons to ask before saving: {check.Blockers.Count}", Black));
            return picture;
        }
        #endregion

        #region Helper Function (Class Colour)
        /// <summary>
        /// the colour of the kind of pixel a cost stands for
        /// </summary>
        private static Scalar ClassColour(double cost)
        {
            const double Slack = 1e-3; // the costs are floats, and between two kinds the unrolled map holds values in between

            if (cost <= CurveTracerService.CurveInkCost) return Black;
            if (cost <= CurveTracerService.CostBridge + Slack) return Blue;
            if (cost <= CurveTracerService.CostBlob + Slack) return Purple;
            if (cost <= CurveTracerService.CostOtherInk + Slack) return Grey;
            if (cost <= CurveTracerService.CostPaper + Slack) return White;
            return Blocked;
        }
        #endregion

        #region Helper Function (Draw Class Legend)
        /// <summary>
        /// the legend of the pixel kinds, with their costs, and further entries after it
        /// </summary>
        private static void DrawClassLegend(Mat picture, params (string Text, Scalar Colour)[] further)
        {
            (string Text, Scalar Colour)[] kinds =
            {
                ($"curve ink (cost {CurveTracerService.CostCurve0} to {CurveTracerService.CostCurve0 + CurveTracerService.CostCurve1})", Black),
                ($"bridge under a grid line ({CurveTracerService.CostBridge})", Blue),
                ($"blob: small piece ({CurveTracerService.CostBlob})", Purple),
                ($"other ink: grid, text ({CurveTracerService.CostOtherInk})", Grey),
                ($"blocked: the centre ({4 * CurveTracerService.CostPaper})", Blocked),
            };
            DrawLegend(picture, kinds.Concat(further).ToArray());
        }
        #endregion

        #region Helper Function (Draw Legend)
        /// <summary>
        /// a legend in the upper left corner: a colour patch and a text per entry, on a white box
        /// </summary>
        private static void DrawLegend(Mat picture, params (string Text, Scalar Colour)[] entries)
        {
            const int LineHeight = 22;
            const double FontScale = 0.5;

            int width = entries.Max(entry => Cv2.GetTextSize(entry.Text, HersheyFonts.HersheySimplex, FontScale, 1, out int _).Width) + 44;
            Cv2.Rectangle(picture, new Rect(0, 0, width, entries.Length * LineHeight + 8), White, -1);
            for (int i = 0; i < entries.Length; i++)
            {
                int y = 8 + i * LineHeight;
                Cv2.Rectangle(picture, new Rect(8, y, 20, 14), entries[i].Colour, -1);
                Cv2.Rectangle(picture, new Rect(8, y, 20, 14), Grey, 1);
                Cv2.PutText(picture, entries[i].Text, new Point(36, y + 12), HersheyFonts.HersheySimplex, FontScale, Black, 1, LineTypes.AntiAlias);
            }
        }
        #endregion

        #region Helper Function (Draw Path)
        /// <summary>
        /// the traced path on a picture of the scan, only the 0.1 deg columns asked for
        /// </summary>
        private static void DrawPath(Mat picture, GridCalibration grid, TraceResult trace, int k, Scalar colour, int thickness, Func<int, bool> isDrawn)
        {
            for (int column = 0; column < ColumnCount; column++)
            {
                if (!isDrawn(column)) continue;
                int next = (column + 1) % ColumnCount;
                Cv2.Line(picture, ImagePoint(grid, column * 360.0 / ColumnCount, trace.RadiiDense[column], k),
                         ImagePoint(grid, next * 360.0 / ColumnCount, trace.RadiiDense[next], k), colour, thickness, LineTypes.AntiAlias);
            }
        }
        #endregion

        #region Helper Function (Draw Ring)
        /// <summary>
        /// a ring of the grid: an ellipse about the grid centre, turned with the grid
        /// </summary>
        private static void DrawRing(Mat picture, GridCalibration grid, double radiusX, double radiusY, int k, Scalar colour)
        {
            Cv2.Ellipse(picture, new Point(grid.CentreX * k, grid.CentreY * k), new Size(radiusX * k, radiusY * k), grid.RotationDeg, 0, 360, colour, 1, LineTypes.AntiAlias);
        }
        #endregion

        #region Helper Function (Image Point)
        /// <summary>
        /// (azimuth, radius) of the plot -> pixel of the k times enlarged scan
        /// </summary>
        private static Point ImagePoint(GridCalibration grid, double azimuthDeg, double radius, int k)
        {
            (double x, double y) = grid.ToImagePoint(azimuthDeg, radius);
            return new Point(x * k, y * k);
        }
        #endregion

        #region Helper Function (Set Pixel)
        private static void SetPixel(byte[] pixels, int index, Scalar colour)
        {
            pixels[index] = (byte)colour.Val0;
            pixels[index + 1] = (byte)colour.Val1;
            pixels[index + 2] = (byte)colour.Val2;
        }
        #endregion

        #region Helper Function (Pixel Mat)
        /// <summary>
        /// BGR bytes, row after row -> picture. the caller disposes it
        /// </summary>
        private static Mat PixelMat(byte[] pixels, Size size)
        {
            Mat picture = new Mat(size.Height, size.Width, MatType.CV_8UC3);
            Marshal.Copy(pixels, 0, picture.Data, pixels.Length);
            return picture;
        }
        #endregion

        #region Helper Function (Save)
        private static void Save(string folder, string fileName, Mat picture)
        {
            using (picture)
            {
                Cv2.ImWrite(Path.Combine(folder, fileName), picture);
            }
        }
        #endregion
    }
}
