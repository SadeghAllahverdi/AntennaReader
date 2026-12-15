using System;
using System.ComponentModel;
using System.IO;
using System.Windows.Media.Imaging;
using AntennaReader.Models;

namespace AntennaReader
{
    /// <summary>
    /// how far a picture in the tray is: shown as a small sign on its thumbnail
    /// </summary>
    public enum PictureStatus { Open, Detecting, Traced, Doubtful, Saved }

    /// <summary>
    /// one picture of the tray with everything that belongs to it: its own canvas (diagram, curve, zoom, undo), the detected grid
    /// with the ring numbers typed for it, and the antenna name. the picture on show is the main window's current one
    /// </summary>
    public class TrayPicture : INotifyPropertyChanged
    {
        #region Attributes
        public DrawingCanvas Canvas { get; }
        public string FilePath { get; }                     // empty for a picture without an image: the blank one before any is opened, or a saved antenna
        public TrayPage? Page { get; }                      // the PDF page this picture was opened from; null -> an image file or no image
        public BitmapImage? Thumbnail { get; }
        public GridCalibration? DetectedGrid { get; set; }  // the grid found on the image; null -> none found or not detected yet
        public GridCalibration? AppliedGrid { get; set; }   // the detected grid as Apply read it; null -> no detected scale applied
        public string OuterRing { get; set; } = string.Empty; // the ring numbers typed for the detected grid
        public string NextRing { get; set; } = string.Empty;
        public int? CurveStrokeIndex { get; set; }          // the curve picked for the detected grid; null -> none picked
        private string _name = string.Empty;
        public string Name                                  // antenna name; empty -> not named yet
        {
            get => this._name;
            set { this._name = value; this.Changed(nameof(Name)); this.Changed(nameof(Label)); this.Changed(nameof(IsNamed)); }
        }
        public bool IsNamed => this.Name.Length > 0;
        public string Label => this.IsNamed ? this.Name                                    // shown under the thumbnail
                             : this.Page != null ? $"{this.Page.Label} {this.Page.Pdf.Name}" // the page number first: the card cuts long text
                             : Path.GetFileNameWithoutExtension(this.FilePath);
        public bool IsDetecting { get; set; }
        public bool IsSaved { get; set; }                   // saved, and not traced again since
        public PictureStatus Status => this.IsDetecting ? PictureStatus.Detecting
                                     : this.IsSaved ? PictureStatus.Saved
                                     : (this.Canvas.Check?.Blockers.Count ?? 0) > 0 ? PictureStatus.Doubtful
                                     : this.Canvas.measurements.Count >= 2 ? PictureStatus.Traced
                                     : PictureStatus.Open;
        public event PropertyChangedEventHandler? PropertyChanged;
        #endregion

        #region Constructor
        public TrayPicture(DrawingCanvas canvas, string filePath, TrayPage? page = null)
        {
            this.Canvas = canvas;
            this.FilePath = filePath;
            this.Page = page;
            this.Thumbnail = (filePath.Length > 0) ? LoadThumbnail(filePath) : null;
        }
        #endregion

        #region Helper Function (Refresh Status)
        /// <summary>
        /// tells the tray to show the status again
        /// </summary>
        public void RefreshStatus()
        {
            this.Changed(nameof(Status));
        }
        #endregion

        #region Helper Function (Load Thumbnail)
        /// <summary>
        /// the image, decoded small
        /// </summary>
        private static BitmapImage LoadThumbnail(string filePath)
        {
            const int ThumbnailHeight = 120; // twice the shown height, sharp on high-DPI screens
            BitmapImage thumbnail = new BitmapImage();
            thumbnail.BeginInit();
            thumbnail.UriSource = new Uri(filePath, UriKind.Absolute);
            thumbnail.DecodePixelHeight = ThumbnailHeight;
            thumbnail.CacheOption = BitmapCacheOption.OnLoad;
            thumbnail.EndInit();
            thumbnail.Freeze();
            return thumbnail;
        }
        #endregion

        #region Helper Function (Changed)
        private void Changed(string property)
        {
            this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        }
        #endregion
    }
}
