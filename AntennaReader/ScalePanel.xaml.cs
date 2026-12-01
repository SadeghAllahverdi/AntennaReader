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
    /// panel on the main window (not a dialog, so the user can zoom while reading the plot): asks for the numbers of the outermost
    /// ring and the next ring inward, checks them live against all detected rings and, when coloured lines go round much of the
    /// plot, asks which line is the pattern
    /// </summary>
    public partial class ScalePanel : UserControl
    {
        #region Attributes
        public Func<GridCalibration>? CurrentGrid { get; private set; }    // the detected grid with the user's current ellipse as outer ring
        public GridCalibration? Calibration => this.CurrentGrid?.Invoke(); // the grid the scale is for, read at every check
        public RadialScale? Scale { get; private set; }          // set when both numbers can be read
        public int CurveStrokeIndex { get; private set; } = GridCalibration.DarkCurve; // the curve to trace: index into the calibration's ColourStrokes or DarkCurve
        public event Action? Applied;                            // the user accepted the scale (and the curve)
        #endregion

        #region Constructor
        public ScalePanel()
        {
            InitializeComponent();
        }
        #endregion

        #region Helper Function (Open)
        /// <summary>
        /// shows the panel for a new grid: what the ring spacing suggests, the outer-ring warnings, empty boxes (a pre-filled guess gets
        /// confirmed without looking at the plot) and the curves; a curve is pre-selected only when it is clear.
        /// currentGrid gives the grid with the user's current ellipse, so a corrected ellipse counts in every check
        /// </summary>
        public void Open(GridCalibration calibration, Func<GridCalibration> currentGrid)
        {
            const double CurveMinCoverage = 0.3;  // offered: a coloured stroke on at least this share of the circle (annotations in the samples: at most 20 %)
            const double CurveSureCoverage = 0.5; // pre-selected: the only one offered, on at least half the circle (a scan's paper tint reached 43 %)

            // 1. fresh state
            this.CurrentGrid = currentGrid;
            this.Scale = null;
            this.CurveStrokeIndex = GridCalibration.DarkCurve;
            OuterBox.Text = string.Empty;
            NextBox.Text = string.Empty;
            CheckText.Text = string.Empty;
            CurveBox.Items.Clear();
            CurveLabel.Visibility = Visibility.Collapsed;
            CurveBox.Visibility = Visibility.Collapsed;

            // 2. hint and outer-ring warnings
            HintText.Text = SpacingHint(calibration);
            List<string> outerRingWarnings = calibration.Warnings
                .Where(w => w.StartsWith(GridDetectionService.WarnCutOff, StringComparison.Ordinal) ||
                            w.StartsWith(GridDetectionService.WarnRingMissing, StringComparison.Ordinal))
                .ToList();
            WarningText.Text = string.Join("\n", outerRingWarnings);
            WarningText.Visibility = (outerRingWarnings.Count > 0) ? Visibility.Visible : Visibility.Collapsed;

            // 3. curves: the coloured lines that go round much of the plot, plus the black line; no coloured line -> the black line, not asked
            List<int> curves = Enumerable.Range(0, calibration.ColourStrokes.Count)
                .Where(i => calibration.ColourStrokes[i].AngularCoverage >= CurveMinCoverage)
                .ToList();
            if (curves.Count > 0)
            {
                foreach (int i in curves)
                {
                    ColourStroke stroke = calibration.ColourStrokes[i];
                    CurveBox.Items.Add(new ComboBoxItem { Content = $"{stroke.Name} line ({100 * stroke.AngularCoverage:0} % of the circle)", Tag = i });
                }
                CurveBox.Items.Add(new ComboBoxItem { Content = "black or grey line", Tag = GridCalibration.DarkCurve });
                CurveLabel.Visibility = Visibility.Visible;
                CurveBox.Visibility = Visibility.Visible;
                if (curves.Count == 1 && calibration.ColourStrokes[curves[0]].AngularCoverage >= CurveSureCoverage)
                {
                    CurveBox.SelectedIndex = 0;
                }
            }
            UpdateApplyButton();
            this.Visibility = Visibility.Visible;
            OuterBox.Focus();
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
        /// scale from the two numbers and the rings of the current grid (the user's ellipse counts), with what does not fit
        /// </summary>
        private void CheckRingLabels()
        {
            this.Scale = null;
            CheckText.Text = string.Empty;
            GridCalibration? calibration = this.Calibration;
            if (calibration != null && TryReadNumber(OuterBox.Text, out double outer) && TryReadNumber(NextBox.Text, out double next))
            {
                try
                {
                    List<string> problems = new List<string>();
                    RadialScale scale = RadialScale.FromOuterRings(calibration.RingRadiiY, outer, next, problems);
                    string law = (scale.Law == ScaleLaw.Field)
                        ? "Field strength scale (radius proportional to E/Emax)"
                        : $"Evenly spaced dB scale ({scale.InnerDb - scale.OuterDb:0.##} dB per ring)";
                    CheckText.Foreground = (problems.Count == 0) ? Brushes.Green : Brushes.DarkRed;
                    CheckText.Text = (problems.Count == 0)
                        ? $"{law}: fits all {calibration.RingRadiiY.Count} rings."
                        : $"{law}. Please check:\n" + string.Join("\n", problems);
                    this.Scale = scale;
                }
                catch (Exception ex)
                {
                    CheckText.Foreground = Brushes.DarkRed;
                    CheckText.Text = ex.Message;
                }
            }
            UpdateApplyButton();
        }
        #endregion

        #region Selection Changed -> Curve
        /// <summary>
        /// the curve the user picked
        /// </summary>
        private void CurveBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            this.CurveStrokeIndex = (CurveBox.SelectedItem is ComboBoxItem item && item.Tag is int strokeIndex) ? strokeIndex : GridCalibration.DarkCurve;
            UpdateApplyButton();
        }
        #endregion

        #region Helper Function (Update Apply Button)
        /// <summary>
        /// Apply needs a readable scale and, when curves are offered, a chosen one (the black line counts)
        /// </summary>
        private void UpdateApplyButton()
        {
            ApplyButton.IsEnabled = this.Scale != null && (CurveBox.Items.Count == 0 || CurveBox.SelectedItem != null);
        }
        #endregion

        #region Click -> Apply
        /// <summary>
        /// accepts the scale; checked once more first, because the user may have moved the ellipse after typing. problems do not block
        /// </summary>
        private void Apply_Click(object sender, RoutedEventArgs e)
        {
            CheckRingLabels();
            if (!ApplyButton.IsEnabled)
            {
                return;
            }
            this.Visibility = Visibility.Collapsed;
            Applied?.Invoke();
        }
        #endregion

        #region Click -> Close
        /// <summary>
        /// closes the panel without a scale -> the manual workflow (Ctrl+M, Ctrl+L)
        /// </summary>
        private void Close_Click(object sender, RoutedEventArgs e)
        {
            this.Visibility = Visibility.Collapsed;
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
