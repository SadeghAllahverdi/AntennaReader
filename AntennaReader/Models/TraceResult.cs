using System.Collections.Generic;

namespace AntennaReader.Models
{
    /// <summary>
    /// Pattern curve traced by CurveTracerService (the r_dense_px / r_px output of engine/antenna_engine/trace.py).
    /// Radii are distances from the grid centre in the straightened frame, in pixels of the original image;
    /// azimuths are compass angles of the grid: 0 deg = up, clockwise.
    /// </summary>
    public class TraceResult
    {
        #region Attributes
        public double[] RadiiDense { get; set; } = new double[3600];   // one per 0.1 deg column, column j at azimuth j / 10
        public double[] RadiiPerDegree { get; set; } = new double[360]; // RadiiDense at every whole degree
        public int UpscaleFactor { get; set; } = 1;                    // k > 1: traced on a k times enlarged copy
        public List<(double AzimuthDeg, double RadiusPx)> Anchors { get; set; } = new List<(double AzimuthDeg, double RadiusPx)>(); // enforced: on the 0.1 deg column, radius clamped to the traced range
        public List<string> Warnings { get; set; } = new List<string>();
        #endregion
    }
}
