using System.IO;
using AntennaReader.Infrastructure;
using AntennaReader.Models;
using OpenCvSharp;

namespace AntennaReader.Services
{
    /// <summary>
    /// Pictures of a trace for the debug folder (Ctrl+Alt+H).
    /// </summary>
    public static class TraceDebugService
    {
        #region Helper Function (Write Traced Curve)
        /// <summary>
        /// the dense traced curve as red dots on the image
        /// </summary>
        public static void WriteTracedCurve(Mat image, GridCalibration calibration, TraceResult trace)
        {
            using Mat traced = image.Clone();
            for (int j = 0; j < trace.RadiiDense.Length; j++)
            {
                (double x, double y) = calibration.ToImagePoint(j * 360.0 / trace.RadiiDense.Length, trace.RadiiDense[j]);
                Cv2.Circle(traced, new Point((int)x, (int)y), 1, new Scalar(0, 0, 255, 255), -1);
            }
            Cv2.ImWrite(Path.Combine(AppPaths.DebugFolder, "traced_curve.png"), traced);
        }
        #endregion
    }
}
