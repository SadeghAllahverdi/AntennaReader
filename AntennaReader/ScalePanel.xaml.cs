using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AntennaReader.Models;
using AntennaReader.Services;

namespace AntennaReader
{
    /// <summary>
    /// part of the toolbar, shown after a grid was detected: the numbers of the outermost ring and the next ring inward, checked
    /// live against all detected rings (a warning sign tells what does not fit), and one dot per line that can be the pattern
    /// </summary>
    public partial class ScalePanel : UserControl
    {
        #region Attributes
        public Func<GridCalibration>? CurrentGrid { get; private set; }    // the detected grid with the user's current ellipse as outer ring
        public GridCalibration? Calibration => this.CurrentGrid?.Invoke(); // the grid the scale is for, read at every check
        public RadialScale? Scale { get; private set; }          // set when both numbers can be read
        public int CurveStrokeIndex { get; private set; } = GridCalibration.DarkCurve; // the curve to trace: index into the calibration's ColourStrokes or DarkCurve
        public bool IsOpen => this.CurrentGrid != null;           // a detected grid waits for its scale
        public bool IsReady => this.Scale != null && (CurveDots.Children.Count == 0 || CurveDots.Children.OfType<RadioButton>().Any(dot => dot.IsChecked == true));
        public string OuterText => OuterBox.Text;                // the typed numbers, kept with the picture when another is shown
        public string NextText => NextBox.Text;
        public int? ChosenCurve => CurveDots.Children.OfType<RadioButton>().FirstOrDefault(dot => dot.IsChecked == true)?.Tag as int?; // null -> no dot picked
        public event Action? ReadyChanged;                       // the scale or the chosen curve changed
        private List<string> _outerRingWarnings = new List<string>(); // the detection's doubts about the outer ring, shown with the check
        #endregion

        #region Constructor
        public ScalePanel()
        {
            InitializeComponent();
        }
        #endregion

        #region Helper Function (Open)
        /// <summary>
        /// shows the panel for a grid: what the ring spacing suggests, the outer-ring warnings, empty boxes (a pre-filled guess gets
        /// confirmed without looking at the plot) and the curves; a curve is pre-selected only when it is clear.
        /// currentGrid gives the grid with the user's current ellipse, so a corrected ellipse counts in every check.
        /// a picture shown again brings back what was typed and picked for it
        /// </summary>
        public void Open(GridCalibration calibration, Func<GridCalibration> currentGrid, string outerText = "", string nextText = "", int? chosenCurve = null)
        {
            const double CurveMinCoverage = 0.3;  // offered: a coloured stroke on at least this share of the circle (annotations in the samples: at most 20 %)
            const double CurveSureCoverage = 0.5; // pre-selected: the only one offered, on at least half the circle (a scan's paper tint reached 43 %)

            // 1. fresh state
            this.CurrentGrid = currentGrid;
            this.Scale = null;
            this.CurveStrokeIndex = GridCalibration.DarkCurve;
            CurveDots.Children.Clear();

            // 2. hint and outer-ring warnings
            ScaleIcon.ToolTip = "Type the numbers of the two magenta rings, outer first.\n" + SpacingHint(calibration);
            this._outerRingWarnings = calibration.Warnings
                .Where(w => w.StartsWith(GridDetectionService.WarnCutOff, StringComparison.Ordinal) ||
                            w.StartsWith(GridDetectionService.WarnRingMissing, StringComparison.Ordinal))
                .ToList();

            // 3. curves: the coloured lines that go round much of the plot, plus the black line; no coloured line -> the black line, not asked
            List<int> curves = Enumerable.Range(0, calibration.ColourStrokes.Count)
                .Where(i => calibration.ColourStrokes[i].AngularCoverage >= CurveMinCoverage)
                .ToList();
            if (curves.Count > 0)
            {
                foreach (int i in curves)
                {
                    ColourStroke stroke = calibration.ColourStrokes[i];
                    Color colour = Color.FromRgb((byte)stroke.MeanRgb[0], (byte)stroke.MeanRgb[1], (byte)stroke.MeanRgb[2]);
                    AddCurveDot(i, colour, $"{stroke.Name} line ({100 * stroke.AngularCoverage:0} % of the circle)");
                }
                AddCurveDot(GridCalibration.DarkCurve, Colors.Black, "black or grey line");
                RadioButton? picked = CurveDots.Children.OfType<RadioButton>().FirstOrDefault(dot => (int)dot.Tag == chosenCurve);
                if (picked != null)
                {
                    picked.IsChecked = true;
                }
                else if (curves.Count == 1 && calibration.ColourStrokes[curves[0]].AngularCoverage >= CurveSureCoverage)
                {
                    ((RadioButton)CurveDots.Children[0]).IsChecked = true;
                }
            }

            // 4. the boxes last: setting them runs the check
            OuterBox.Text = outerText;
            NextBox.Text = nextText;
            CheckRingLabels();
            this.Visibility = Visibility.Visible;
            OuterBox.Focus();
        }
        #endregion

        #region Helper Function (Close)
        /// <summary>
        /// hides the panel: no detected grid -> the manual workflow
        /// </summary>
        public void Close()
        {
            this.CurrentGrid = null;
            this.Visibility = Visibility.Collapsed;
            ReadyChanged?.Invoke();
        }
        #endregion

        #region Helper Function (Add Curve Dot)
        /// <summary>
        /// one dot in the colour of a line that can be the pattern; clicking it chooses the line
        /// </summary>
        private void AddCurveDot(int strokeIndex, Color colour, string description)
        {
            RadioButton dot = new RadioButton
            {
                Style = (Style)FindResource("CurveDot"),
                Background = new SolidColorBrush(colour),
                ToolTip = "Trace the " + description,
                Tag = strokeIndex
            };
            dot.Checked += CurveDot_Checked;
            CurveDots.Children.Add(dot);
        }
        #endregion

        #region Helper Function (Spacing Hint)
        /// <summary>
        /// what the ring spacing alone says about the scale
        /// </summary>
        private static string SpacingHint(GridCalibration calibration)
        {
            int count = calibration.RingRadiiY.Count;
            switch (calibration.ScaleHypothesis)
            {
                case ScaleHypothesis.Field:
                    return $"{count} rings found. Their spacing looks like a dB scale: {string.Join(", ", calibration.RingValuesDb)} dB.";
                case ScaleHypothesis.EquidistantAmbiguous:
                    return $"{count} evenly spaced rings found. That can be field strength (for example 1, 0.9, ...) or dB (for example 0, -1, ...); only the printed numbers can tell.";
                default:
                    return $"{count} rings found. Their spacing does not tell the scale.";
            }
        }
        #endregion

        #region Text Changed -> Ring Labels
        /// <summary>
        /// checks the two numbers while the user types
        /// </summary>
        private void RingLabels_TextChanged(object sender, TextChangedEventArgs e)
        {
            CheckRingLabels();
        }
        #endregion

        #region Helper Function (Check Ring Labels)
        /// <summary>
        /// scale from the two numbers and the rings of the current grid (the user's ellipse counts), with what does not fit: a green
        /// sign when all fits, a warning sign with the reasons on hover otherwise. public: Apply checks once more, because the user
        /// may have moved the ellipse after typing
        /// </summary>
        public void CheckRingLabels()
        {
            // 1. the scale, and what does not fit
            this.Scale = null;
            List<string> problems = new List<string>(this._outerRingWarnings);
            string law = string.Empty;
            GridCalibration? calibration = this.Calibration;
            if (calibration != null && TryReadNumber(OuterBox.Text, out double outer) && TryReadNumber(NextBox.Text, out double next))
            {
                try
                {
                    this.Scale = RadialScale.FromOuterRings(calibration.RingRadiiY, outer, next, problems);
                    law = (this.Scale.Law == ScaleLaw.Field)
                        ? "Field strength scale (radius proportional to E/Emax)"
                        : $"Evenly spaced dB scale ({this.Scale.InnerDb - this.Scale.OuterDb:0.##} dB per ring)";
                }
                catch (Exception ex)
                {
                    problems.Add(ex.Message);
                }
            }

            // 2. the sign: nothing before both numbers are read, unless the detection already doubts the outer ring
            bool fits = this.Scale != null && problems.Count == 0;
            CheckIcon.Visibility = (fits || problems.Count > 0) ? Visibility.Visible : Visibility.Collapsed;
            CheckPath.Data = (Geometry)FindResource(fits ? "IconFits" : "IconWarning");
            CheckPath.Fill = (Brush)FindResource(fits ? "FitsBrush" : "WarningBrush");
            CheckIcon.ToolTip = fits
                ? $"{law}: fits all {calibration!.RingRadiiY.Count} rings."
                : string.Join("\n", new[] { law }.Concat(problems).Where(line => line.Length > 0));
            ReadyChanged?.Invoke();
        }
        #endregion

        #region Checked -> Curve Dot
        /// <summary>
        /// the curve the user picked
        /// </summary>
        private void CurveDot_Checked(object sender, RoutedEventArgs e)
        {
            this.CurveStrokeIndex = (int)((RadioButton)sender).Tag;
            ReadyChanged?.Invoke();
        }
        #endregion

        #region Helper Function (Try Read Number)
        /// <summary>
        /// reads "0.1", "0,1", "-18" and "−18" (typographic minus)
        /// </summary>
        private static bool TryReadNumber(string text, out double value)
        {
            string normalized = text.Trim().Replace(',', '.').Replace('−', '-');
            return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
        #endregion
    }
}
