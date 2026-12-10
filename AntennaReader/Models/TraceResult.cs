using System.Collections.Generic;

namespace AntennaReader.Models
{
    /// <summary>
    /// Who pinned a null or lobe tip of the traced curve: the tracer itself, or a user anchor on a tip candidate.
    /// </summary>
    public enum TipSource
    {
        Auto,
        Anchor,
    }

    /// <summary>
    /// Pattern curve traced by CurveTracerService (the r_dense_px / r_px / r_min_px / tips output of engine/antenna_engine/trace.py).
    /// Radii are distances from the grid centre in the straightened frame, in pixels of the original image;
    /// azimuths are compass angles of the grid: 0 deg = up, clockwise.
    /// </summary>
    public class TraceResult
    {
        #region Attributes
        public double[] RadiiDense { get; set; } = new double[3600];   // one per 0.1 deg column, column j at azimuth j / 10
        public double[] RadiiPerDegree { get; set; } = new double[360]; // the curve at every whole degree; a tip there -> the tip radius
        public double[] RadiiMin { get; set; } = new double[360];       // deepest radius the path reaches within +-0.5 deg of every whole degree
        public int UpscaleFactor { get; set; } = 1;                    // k > 1: traced on a k times enlarged copy
        public List<(double AzimuthDeg, double RadiusPx)> Anchors { get; set; } = new List<(double AzimuthDeg, double RadiusPx)>(); // enforced: on the 0.1 deg column, radius clamped to the traced range
        public List<(double AzimuthDeg, double RadiusPx, TipSource Source)> Tips { get; set; } = new List<(double AzimuthDeg, double RadiusPx, TipSource Source)>(); // pinned tips, by azimuth
        public Dictionary<int, double> DrawnRadii { get; set; } = new Dictionary<int, double>(); // 0.1 deg column -> radius of what the user drew with the pen: the next trace keeps it
        public List<string> Warnings { get; set; } = new List<string>();
        #endregion
    }
}
