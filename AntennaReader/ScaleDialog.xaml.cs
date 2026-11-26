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
    /// asks for the numbers printed on the outermost and the innermost detected ring and checks them live against all detected rings
    /// </summary>
    public partial class ScaleDialog : Window
    {
        #region Attributes
        private readonly GridCalibration _calibration;
        public RadialScale? Scale { get; private set; } // set when both numbers can be read
        #endregion

        #region Constructor
        /// <summary>
        /// shows what the ring spacing suggests and the outer-ring warnings. the boxes start empty on purpose:
        /// a pre-filled guess gets confirmed without looking at the plot
        /// </summary>
        public ScaleDialog(GridCalibration calibration)
        {
            InitializeComponent();
            this._calibration = calibration;
            HintText.Text = SpacingHint(calibration);
            List<string> outerRingWarnings = calibration.Warnings
                .Where(w => w.StartsWith(GridDetectionService.WarnCutOff, StringComparison.Ordinal) ||
                            w.StartsWith(GridDetectionService.WarnRingMissing, StringComparison.Ordinal))
                .ToList();
            if (outerRingWarnings.Count > 0)
            {
                WarningText.Text = string.Join("\n", outerRingWarnings);
                WarningText.Visibility = Visibility.Visible;
            }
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
                    return $"{count} evenly spaced rings found. That can be field strength (for example 1 ... 0.1) or dB (for example 0 ... -18); only the printed numbers can tell.";
                default:
                    return $"{count} rings found. Their spacing does not tell the scale.";
            }
        }
        #endregion

        #region Text Changed -> Ring Labels
        /// <summary>
        /// checks the two numbers against all detected rings while the user types
        /// </summary>
        private void RingLabels_TextChanged(object sender, TextChangedEventArgs e)
        {
            this.Scale = null;
            OkButton.IsEnabled = false;
            CheckText.Text = string.Empty;
            if (!TryReadNumber(OuterBox.Text, out double outer) || !TryReadNumber(InnerBox.Text, out double inner))
            {
                return;
            }
            try
            {
                List<string> problems = new List<string>();
                RadialScale scale = RadialScale.FromRingLabels(_calibration.RingRadiiY, outer, inner, problems);
                string law = (scale.Law == ScaleLaw.Field)
                    ? "Field strength scale (radius proportional to E/Emax)"
                    : $"Evenly spaced dB scale ({scale.OuterDb:0.##} to {scale.InnerDb:0.##} dB)";
                CheckText.Foreground = (problems.Count == 0) ? Brushes.Green : Brushes.DarkRed;
                CheckText.Text = (problems.Count == 0)
                    ? $"{law}: fits all {_calibration.RingRadiiY.Count} rings."
                    : $"{law}. Please check:\n" + string.Join("\n", problems);
                this.Scale = scale;
                OkButton.IsEnabled = true;
            }
            catch (Exception ex)
            {
                CheckText.Foreground = Brushes.DarkRed;
                CheckText.Text = ex.Message;
            }
        }
        #endregion

        #region Click -> OK
        /// <summary>
        /// accepts the scale; problems do not block, the user has looked at them
        /// </summary>
        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            if (this.Scale == null)
            {
                return;
            }
            this.DialogResult = true;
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
