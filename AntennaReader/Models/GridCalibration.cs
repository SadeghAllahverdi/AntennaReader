using System;
using System.Collections.Generic;
using System.Linq;

namespace AntennaReader.Models
{
    /// <summary>
    /// Scale law suggested by the ring spacing alone (calibrate.classify_scale). Only the printed labels can confirm it.
    /// </summary>
    public enum ScaleHypothesis
    {
        Unknown,              // fewer than 3 rings, or neither law fits the rings
        Field,                // rings at rOuter * 10^(-dB/20) with an integer dB value each -> RingValuesDb
        EquidistantAmbiguous, // equally spaced rings: linear E/Emax or linear dB, only the labels can tell
    }

    /// <summary>
    /// Ring-like ink outside the outermost detected ring, such as a 0 dB ring cut off by the crop.
    /// </summary>
    public class OuterRingInk
    {
        public double Radius { get; set; }          // px, vertical semi-axis
        public double VisibleFraction { get; set; } // below 0.995 the arc runs out of the image
    }

    /// <summary>
    /// Coloured pixels of one hue inside the plot disc: a candidate for the pattern curve. When the hue holds a bright and a dark
    /// line (a red curve and a dark red limit line), each is a stroke of its own with its part of the shades.
    /// </summary>
    public class ColourStroke
    {
        public string Name { get; set; } = "";          // red, orange, yellow, green, cyan, blue, purple or magenta; "dark red" for the darker line of a hue
        public int[] MeanRgb { get; set; } = new int[3];
        public int PixelCount { get; set; }
        public double AngularCoverage { get; set; }     // fraction of the 360 whole degrees that hold a pixel of the stroke
        public double ShadeFrom { get; set; } = 0.0;    // its pixels have a shade (NumericHelpers.Shade) from this ...
        public double ShadeTo { get; set; } = 256.0;    // ... to below this: all shades, unless the hue holds two lines
    }

    /// <summary>
    /// Polar grid found in an image by GridDetectionService (the calibration of engine/antenna_engine/calibrate.py).
    /// Pixel values are continuous image coordinates: x right, y down, pixel k spans [k, k+1), the same as WPF image coordinates.
    /// Angles are compass angles: 0 deg = up, clockwise. There is no confidence value; Warnings is the only signal.
    /// </summary>
    public class GridCalibration
    {
        #region Attributes
        public const int DarkCurve = -1; // in place of an index into ColourStrokes: the pattern curve is the black or grey line
        public bool Found { get; set; }
        public double CentreX { get; set; }
        public double CentreY { get; set; }
        public double AspectXOverY { get; set; } = 1.0;  // x scale / y scale of the rings
        public double RotationDeg { get; set; }          // clockwise grid rotation, 0 unless the spokes form a regular lattice
        public List<double> RingRadiiY { get; set; } = new List<double>();     // vertical semi-axes, outermost first = radii of the straightened frame
        public List<double> RingRadiiX { get; set; } = new List<double>();     // horizontal semi-axes, same order
        public List<double> RingLineWidths { get; set; } = new List<double>(); // px, same order
        public int SpokeCount { get; set; }
        public double? SpokeStepDeg { get; set; }        // null with fewer than 3 spokes
        public bool SpokesRegular { get; set; }
        public List<double> SpokeAnglesDeg { get; set; } = new List<double>(); // of a regular lattice, RotationDeg included; else as detected
        public ScaleHypothesis ScaleHypothesis { get; set; } = ScaleHypothesis.Unknown;
        public List<int> RingValuesDb { get; set; } = new List<int>();         // Field only: dB at every ring, outermost first (0)
        public List<OuterRingInk> RingInkBeyondOuter { get; set; } = new List<OuterRingInk>();
        public List<ColourStroke> ColourStrokes { get; set; } = new List<ColourStroke>(); // most pixels first
        public List<string> Warnings { get; set; } = new List<string>();
        public int UpscaleFactor { get; set; } = 1;      // k > 1: the grid was measured on a k times enlarged copy
        #endregion

        #region Helper Function (To Plot Polar)
        /// <summary>
        /// image point -> (azimuth, radius) in the straightened frame: aspect and rotation removed (port of verify.straighten_points)
        /// </summary>
        public (double AzimuthDeg, double Radius) ToPlotPolar(double x, double y)
        {
            // 1. undo the x/y aspect about the centre
            double dx = (x - this.CentreX) / this.AspectXOverY;
            double dy = y - this.CentreY;
            // 2. undo the clockwise grid rotation (y points down, so clockwise is the positive screen rotation)
            double rotation = this.RotationDeg * Math.PI / 180.0;
            double straightX = dx * Math.Cos(rotation) + dy * Math.Sin(rotation);
            double straightY = -dx * Math.Sin(rotation) + dy * Math.Cos(rotation);
            // 3. compass angle and distance about the centre
            double azimuthDeg = Math.Atan2(straightX, -straightY) * 180.0 / Math.PI;
            if (azimuthDeg < 0)
            {
                azimuthDeg += 360.0;
            }
            return (azimuthDeg, Math.Sqrt(straightX * straightX + straightY * straightY));
        }
        #endregion

        #region Helper Function (To Image Point)
        /// <summary>
        /// (azimuth, radius) in the straightened frame -> image point (port of verify.polar_to_pixel)
        /// </summary>
        public (double X, double Y) ToImagePoint(double azimuthDeg, double radius)
        {
            double angle = (azimuthDeg + this.RotationDeg) * Math.PI / 180.0;
            return (this.CentreX + this.AspectXOverY * radius * Math.Sin(angle), this.CentreY - radius * Math.Cos(angle));
        }
        #endregion

        #region Helper Function (With Outer Ellipse)
        /// <summary>
        /// the grid with the user's ellipse as its outermost ring (centre, size and x/y aspect from the ellipse), when the user moved or
        /// resized it by more than a pixel; detected rings within half a ring gap of it are the same ring and give way, the inner ones stay
        /// </summary>
        public GridCalibration WithOuterEllipse(double centreX, double centreY, double radiusX, double radiusY)
        {
            const double SamePlacePx = 1.0; // closer than this to the detected outer ring -> the user did not change the ellipse

            // 1. unchanged ellipse -> the detection as it is
            if (Math.Abs(centreX - this.CentreX) <= SamePlacePx && Math.Abs(centreY - this.CentreY) <= SamePlacePx &&
                Math.Abs(radiusY - this.RingRadiiY[0]) <= SamePlacePx)
            {
                return this;
            }

            // 2. the user's ring first, then the detected rings clearly inside it (more than half the median ring gap)
            List<double> gaps = new List<double>();
            for (int i = 1; i < this.RingRadiiY.Count; i++)
            {
                gaps.Add(this.RingRadiiY[i - 1] - this.RingRadiiY[i]);
            }
            gaps.Sort();
            double halfGap = (gaps.Count > 0) ? 0.5 * gaps[gaps.Count / 2] : 0.0;
            double aspect = radiusX / radiusY;
            GridCalibration adjusted = this.WithCentre(centreX, centreY);
            adjusted.AspectXOverY = aspect;
            adjusted.RingRadiiY = new List<double> { radiusY };
            adjusted.RingLineWidths = new List<double> { this.RingLineWidths[0] };
            for (int i = 0; i < this.RingRadiiY.Count; i++)
            {
                if (this.RingRadiiY[i] < radiusY - halfGap)
                {
                    adjusted.RingRadiiY.Add(this.RingRadiiY[i]);
                    adjusted.RingLineWidths.Add(this.RingLineWidths[i]);
                }
            }
            adjusted.RingRadiiX = adjusted.RingRadiiY.Select(r => r * aspect).ToList();
            adjusted.RingInkBeyondOuter = this.RingInkBeyondOuter.Where(ink => ink.Radius > radiusY + halfGap).ToList();
            return adjusted;
        }
        #endregion

        #region Helper Function (With Centre)
        /// <summary>
        /// the same grid about another centre, such as the ellipse after the user moved it; the lists are shared, not copied
        /// </summary>
        public GridCalibration WithCentre(double centreX, double centreY)
        {
            GridCalibration moved = (GridCalibration)this.MemberwiseClone();
            moved.CentreX = centreX;
            moved.CentreY = centreY;
            return moved;
        }
        #endregion
    }
}
