using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace AntennaReader
{
    /// <summary>
    /// a short note at the bottom of a window that fades away by itself: what just happened, or what is missing.
    /// in place of a message box the user has to click away
    /// </summary>
    public partial class StatusNote : UserControl
    {
        #region Constructor
        public StatusNote()
        {
            InitializeComponent();
        }
        #endregion

        #region Helper Function (Show)
        /// <summary>
        /// shows the note: a green tick for something done, an orange warning for something missing (stays twice as long)
        /// </summary>
        public void Show(string message, bool isWarning = false)
        {
            const double DoneSeconds = 4.0;
            const double FadeSeconds = 0.5;

            NoteIcon.Data = (Geometry)FindResource(isWarning ? "IconWarning" : "IconFits");
            NoteIcon.Fill = (Brush)FindResource(isWarning ? "WarningBrush" : "FitsBrush");
            NoteText.Text = message;

            double seconds = isWarning ? 2 * DoneSeconds : DoneSeconds;
            DoubleAnimationUsingKeyFrames fade = new DoubleAnimationUsingKeyFrames();
            fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds))));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds + FadeSeconds))));
            this.BeginAnimation(OpacityProperty, fade);
        }
        #endregion
    }
}
