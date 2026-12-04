using System.Windows;
using System.Windows.Media;

namespace AntennaReader
{
    /// <summary>
    /// the app's own message box, in the look of the other windows: Tell shows a message, Ask asks before something that cannot be undone
    /// </summary>
    public partial class AppDialog : Window
    {
        #region Attributes
        public enum Kind { Info, Warning, Error }
        #endregion

        #region Constructor
        private AppDialog(Window? owner, Kind kind, string caption, string message)
        {
            InitializeComponent();
            if (owner != null && owner.IsVisible)
            {
                this.Owner = owner;
            }
            else
            {
                this.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            this.Title = caption;
            MessageText.Text = message;
            KindIcon.Data = (Geometry)FindResource(kind switch { Kind.Info => "IconInfo", Kind.Warning => "IconWarning", _ => "IconError" });
            KindIcon.Fill = (Brush)FindResource(kind switch { Kind.Info => "AccentBrush", Kind.Warning => "WarningBrush", _ => "DangerBrush" });
        }
        #endregion

        #region Helper Function (Tell)
        /// <summary>
        /// a message the user only confirms with OK
        /// </summary>
        public static void Tell(Window? owner, Kind kind, string caption, string message)
        {
            AppDialog dialog = new AppDialog(owner, kind, caption, message);
            dialog.ConfirmButton.Content = "OK";
            dialog.ConfirmButton.IsDefault = true;
            dialog.ShowDialog();
        }
        #endregion

        #region Helper Function (Ask)
        /// <summary>
        /// a warning with a confirm and a Cancel button; Enter and Escape cancel. isDanger -> the confirm button is red (deletes)
        /// </summary>
        public static bool Ask(Window? owner, string caption, string message, string confirmText, bool isDanger = false)
        {
            AppDialog dialog = new AppDialog(owner, Kind.Warning, caption, message);
            dialog.ConfirmButton.Content = confirmText;
            dialog.ConfirmButton.Style = (Style)dialog.FindResource(isDanger ? "DangerBtn" : "AccentBtn");
            dialog.CancelButton.Visibility = Visibility.Visible;
            dialog.CancelButton.IsDefault = true;
            dialog.Loaded += (sender, e) => dialog.CancelButton.Focus();
            return dialog.ShowDialog() == true;
        }
        #endregion

        #region Click -> Confirm
        private void Confirm_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = true;
        }
        #endregion
    }
}
