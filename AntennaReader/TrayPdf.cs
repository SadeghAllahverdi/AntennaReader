using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;

namespace AntennaReader
{
    /// <summary>
    /// a PDF file in the tray: a slim tab followed by its pages. a page is only a small picture until the user clicks it; then it
    /// is opened as a picture of its own. the tab folds the pages that were not opened away
    /// </summary>
    public class TrayPdf : INotifyPropertyChanged
    {
        #region Attributes
        public string FilePath { get; }
        public string Name => Path.GetFileNameWithoutExtension(this.FilePath);
        public string Hint => $"{Path.GetFileName(this.FilePath)}, {this.Pages.Count} pages. Click to hide or show the pages you did not open; right-click to remove.";
        public List<TrayPage> Pages { get; }
        private bool _isFolded = false;
        public bool IsFolded                                // the pages that were not opened are hidden
        {
            get => this._isFolded;
            set { this._isFolded = value; this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsFolded))); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        #endregion

        #region Constructor
        public TrayPdf(string filePath, List<BitmapSource> thumbnails)
        {
            this.FilePath = filePath;
            this.Pages = thumbnails.Select((thumbnail, index) => new TrayPage(this, index + 1, thumbnail)).ToList();
        }
        #endregion
    }

    /// <summary>
    /// one page of a PDF in the tray
    /// </summary>
    public class TrayPage
    {
        public TrayPdf Pdf { get; }
        public int Number { get; }                          // counted from 1
        public BitmapSource Thumbnail { get; }
        public string Label => $"p. {this.Number}";
        public bool IsOpening { get; set; }                 // being made into a picture: a second click does nothing

        public TrayPage(TrayPdf pdf, int number, BitmapSource thumbnail)
        {
            this.Pdf = pdf;
            this.Number = number;
            this.Thumbnail = thumbnail;
        }
    }
}
