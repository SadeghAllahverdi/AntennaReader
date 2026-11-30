using System;
using System.Collections.Generic;

namespace AntennaReader.Models
{
    /// <summary>
    /// Polar cost map of one curve that CurveTracerService.PrepareTrace makes once per image, grid centre and curve, so that an
    /// anchor click only runs the path search (the prep of engine/antenna_engine/trace.py _prepare, colour candidates only).
    /// Rows are working px: original px times UpscaleFactor.
    /// </summary>
    public class TracePreparation
    {
        #region Attributes
        public GridCalibration Calibration { get; set; } = new GridCalibration(); // the grid about the centre the cost map was made for
        public double[] Cost { get; set; } = Array.Empty<double>();               // [column * Rows + row], column j at azimuth j / 10 deg
        public int Rows { get; set; }
        public int UpscaleFactor { get; set; } = 1;  // k
        public double StrokeWidth { get; set; }      // working px
        public int LowestRow { get; set; }           // innermost row the path and the anchors may use
        public List<(int Column, double AzimuthDeg, double Row)> TipCandidates { get; set; } = new List<(int Column, double AzimuthDeg, double Row)>(); // stroke dead ends pointing along a radius, longest first; Row in working px
        #endregion
    }
}
