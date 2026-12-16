using System;
using System.Collections.Generic;

namespace AntennaReader.Models
{
    /// <summary>
    /// Polar cost map of one curve that CurveTracerService.PrepareTrace makes once per image, grid centre and curve, so that an
    /// anchor click only runs the path search (the prep of engine/antenna_engine/trace.py _prepare).
    /// Rows are working px: original px times UpscaleFactor.
    /// </summary>
    public class TracePreparation
    {
        #region Attributes
        public GridCalibration Calibration { get; set; } = new GridCalibration(); // the grid about the centre the cost map was made for
        public double[] Cost { get; set; } = Array.Empty<double>();               // [column * Rows + row], column j at azimuth j / 10 deg
        public int Rows { get; set; }
        public bool[] Ink { get; set; } = Array.Empty<bool>(); // curve ink and bridges in the working frame, [y * 2 * Half + x]
        public int Half { get; set; }                // the working frame is 2 * Half px wide and high, the grid centre in its middle
        public bool IsDark { get; set; }             // the black or grey line, not a colour stroke
        public int UpscaleFactor { get; set; } = 1;  // k
        public double StrokeWidth { get; set; }      // working px
        public int LowestRow { get; set; }           // innermost row the path and the anchors may use
        public List<(int Column, double AzimuthDeg, double Row)> TipCandidates { get; set; } = new List<(int Column, double AzimuthDeg, double Row)>(); // stroke dead ends pointing along a radius, longest first; Row in working px
        #endregion

        #region Helper Function (With Cost)
        /// <summary>
        /// the same preparation with another cost map, such as one the painted strokes changed; the kept one stays as it is
        /// </summary>
        public TracePreparation WithCost(double[] cost)
        {
            TracePreparation copy = (TracePreparation)this.MemberwiseClone();
            copy.Cost = cost;
            return copy;
        }
        #endregion
    }
}
