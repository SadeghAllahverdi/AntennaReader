using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenCvSharp;

namespace AntennaReader.Services
{
    /// <summary>
    /// Steps that more than one service needs, written once.
    /// </summary>
    internal static class NumericHelpers
    {
        #region Helper Function (As BGR)
        /// <summary>
        /// 8-bit grey, BGR or BGRA image -> new 8-bit BGR copy, alpha dropped (port of calibrate._as_bgr; WPF decodes most PNGs
        /// as Bgr32 -> BGRA). the caller disposes it
        /// </summary>
        public static Mat AsBgr(Mat image)
        {
            Mat imageBgr = new Mat();
            if (image.Channels() == 4)
            {
                Cv2.CvtColor(image, imageBgr, ColorConversionCodes.BGRA2BGR);
            }
            else if (image.Channels() == 1)
            {
                Cv2.CvtColor(image, imageBgr, ColorConversionCodes.GRAY2BGR);
            }
            else
            {
                image.CopyTo(imageBgr);
            }
            return imageBgr;
        }
        #endregion

        #region Helper Function (Components)
        /// <summary>
        /// 8-connected pieces of a square mask: count (label 0 = background), label per pixel, stats [label * 5 + ConnectedComponentsTypes]
        /// </summary>
        public static (int Count, int[] Labels, int[] Stats) Components(byte[] mask, int size)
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
        public static Mat MaskMat(byte[] mask, int size)
        {
            Mat mat = new Mat(size, size, MatType.CV_8UC1);
            Marshal.Copy(mask, 0, mat.Data, mask.Length);
            return mat;
        }
        #endregion

        #region Helper Function (Polar Unwrap)
        /// <summary>
        /// float image of the working frame sampled bilinearly at radius r = 0 .. rows - 1 working px and azimuth j * 360 / columnCount deg,
        /// [j * rows + r]; outside the image -> borderValue (port of trace._unwrap with the polar maps of trace._frame)
        /// </summary>
        public static float[] PolarUnwrap(Mat image, int half, int rows, int columnCount, float borderValue)
        {
            // 1. x = half + r sin(azimuth), y = half - r cos(azimuth), OpenCV pixel-centre coordinates
            float[] mapX = new float[columnCount * rows];
            float[] mapY = new float[columnCount * rows];
            for (int j = 0; j < columnCount; j++)
            {
                double azimuth = j * 360.0 / columnCount * (Math.PI / 180.0);
                double sin = Math.Sin(azimuth);
                double cos = Math.Cos(azimuth);
                for (int r = 0; r < rows; r++)
                {
                    mapX[j * rows + r] = (float)(half + r * sin - 0.5);
                    mapY[j * rows + r] = (float)(half - r * cos - 0.5);
                }
            }

            // 2. one remap
            using Mat matX = new Mat(columnCount, rows, MatType.CV_32FC1);
            using Mat matY = new Mat(columnCount, rows, MatType.CV_32FC1);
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

        #region Helper Function (Percentile)
        /// <summary>
        /// q-th percentile with linear interpolation, like np.percentile; q = 50 is the median
        /// </summary>
        public static double Percentile(double[] values, double q)
        {
            double[] sorted = (double[])values.Clone();
            Array.Sort(sorted);
            double index = q / 100.0 * (sorted.Length - 1);
            int below = (int)Math.Floor(index);
            int above = Math.Min(below + 1, sorted.Length - 1);
            double t = index - below;
            double difference = sorted[above] - sorted[below];
            // numpy interpolates from the nearer of the two values
            return (t >= 0.5) ? sorted[above] - difference * (1 - t) : sorted[below] + difference * t;
        }
        #endregion

        #region Helper Function (Runs)
        /// <summary>
        /// start and exclusive end of every run of true values (port of trace._runs)
        /// </summary>
        public static List<(int Start, int End)> Runs(bool[] values)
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
        public static bool[] Rolled(bool[] values, int shift)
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
        public static int FirstFalse(bool[] values)
        {
            return Math.Max(0, Array.IndexOf(values, false));
        }
        #endregion

        #region Helper Function (Mod)
        /// <summary>
        /// value modulo count, 0 .. count - 1 also for a negative value
        /// </summary>
        public static int Mod(int value, int count)
        {
            return (value % count + count) % count;
        }
        #endregion

        #region Helper Function (Shade)
        /// <summary>
        /// how bright the colour of a pixel is, 0 .. 255, with the white of the paper taken out. at the soft edge of a line the
        /// colour is mixed with white, which leaves this value as it is: a bright red and its edge give 255, a dark red and its
        /// edge about 120
        /// </summary>
        public static double Shade(int blue, int green, int red)
        {
            int low = Math.Min(blue, Math.Min(green, red));
            int high = Math.Max(blue, Math.Max(green, red));
            return (low == 255) ? 255.0 : 255.0 * (high - low) / (255 - low);
        }
        #endregion

        #region Helper Function (Angle Difference)
        /// <summary>
        /// size of the angle between two azimuths, 0 .. 180 deg
        /// </summary>
        public static double AngleDifference(double a, double b)
        {
            double turned = (a - b + 180.0) % 360.0;
            return Math.Abs(((turned < 0) ? turned + 360.0 : turned) - 180.0);
        }
        #endregion
    }
}
