using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AntennaReader
{
    /// <summary>
    /// the strip at the bottom with one card per open picture: click a card to work on it, x removes it, + adds pictures,
    /// Save All saves the traced ones. a PDF file is a slim tab followed by its pages, faint until one is clicked and opened.
    /// it only shows the cards; the main window does the work
    /// </summary>
    public partial class PictureTray : UserControl
    {
        #region Attributes
        public ObservableCollection<TrayPicture> Pictures { get; } = new ObservableCollection<TrayPicture>();
        public event Action<TrayPicture>? PictureChosen;   // a card was clicked
        public event Action<TrayPicture>? RemoveRequested; // the x of a card was clicked
        public event Action<TrayPicture>? DuplicateRequested; // the duplicate button of a card was clicked
        public event Action<TrayPage>? PageChosen;         // a page that is not opened yet was clicked
        private readonly List<TrayPdf> _pdfs = new List<TrayPdf>();                                 // the PDF files, in the order they were opened
        private readonly ObservableCollection<object> _cards = new ObservableCollection<object>(); // what the strip shows: pictures, tabs and pages
        public event Action? AddRequested;
        public event Action? SaveAllRequested;
        #endregion

        #region Constructor
        public PictureTray()
        {
            InitializeComponent();
            PictureList.ItemsSource = this._cards;
            this.Pictures.CollectionChanged += (sender, e) => ShowCards();
        }
        #endregion

        #region Helper Function (Has Pdf / Add Pdf)
        public bool HasPdf(string filePath)
        {
            return this._pdfs.Any(pdf => string.Equals(pdf.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// puts a PDF file at the end of the strip: its tab and its pages
        /// </summary>
        public void AddPdf(TrayPdf pdf)
        {
            this._pdfs.Add(pdf);
            ShowCards();
            PictureList.ScrollIntoView(pdf);
        }
        #endregion

        #region Helper Function (Show Cards)
        /// <summary>
        /// the strip from left to right: the pictures that are no page of a PDF in the tray, then each PDF: its tab and its pages in
        /// page order, an opened page as its picture (or pictures, when duplicated), the others faint (or left out when folded).
        /// the tray hides when it is empty
        /// </summary>
        private void ShowCards()
        {
            // 1. what the strip should show
            List<object> cards = new List<object>(this.Pictures.Where(picture => picture.Page == null || !this._pdfs.Contains(picture.Page.Pdf)));
            foreach (TrayPdf pdf in this._pdfs)
            {
                cards.Add(pdf);
                foreach (TrayPage page in pdf.Pages)
                {
                    List<TrayPicture> opened = this.Pictures.Where(picture => picture.Page == page).ToList();
                    cards.AddRange(opened);
                    if (opened.Count == 0 && !pdf.IsFolded)
                    {
                        cards.Add(page);
                    }
                }
            }

            // 2. only the differences are changed, so the strip stays where it was scrolled to
            for (int i = this._cards.Count - 1; i >= 0; i--)
            {
                if (!cards.Contains(this._cards[i]))
                {
                    this._cards.RemoveAt(i);
                }
            }
            for (int i = 0; i < cards.Count; i++)
            {
                if (i >= this._cards.Count || !ReferenceEquals(this._cards[i], cards[i]))
                {
                    this._cards.Remove(cards[i]); // further right after a PDF was removed
                    this._cards.Insert(i, cards[i]);
                }
            }
            this.Visibility = (cards.Count > 0) ? Visibility.Visible : Visibility.Collapsed;
        }
        #endregion

        #region Helper Function (Select)
        /// <summary>
        /// rings the card of the picture on show; null -> none (the blank picture)
        /// </summary>
        public void Select(TrayPicture? picture)
        {
            PictureList.SelectedItem = picture;
            if (picture != null)
            {
                PictureList.ScrollIntoView(picture);
            }
        }
        #endregion

        #region Selection Changed -> Picture List
        private void PictureList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (PictureList.SelectedItem is TrayPicture picture)
            {
                PictureChosen?.Invoke(picture);
            }
        }
        #endregion

        #region Click -> Remove
        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            RemoveRequested?.Invoke((TrayPicture)((Button)sender).DataContext);
        }
        #endregion

        #region Press -> Page
        /// <summary>
        /// a page that is not opened yet: the main window opens it. the press stops here, the list has nothing to select
        /// </summary>
        private void Page_Press(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            PageChosen?.Invoke((TrayPage)((FrameworkElement)sender).DataContext);
        }
        #endregion

        #region Press -> Pdf Tab
        /// <summary>
        /// folds the pages that were not opened away, or brings them back
        /// </summary>
        private void Pdf_Press(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            TrayPdf pdf = (TrayPdf)((FrameworkElement)sender).DataContext;
            pdf.IsFolded = !pdf.IsFolded;
            ShowCards();
        }
        #endregion

        #region Click -> Remove Pdf
        /// <summary>
        /// takes the PDF's tab and its unopened pages out of the tray; opened pages stay as pictures
        /// </summary>
        private void RemovePdf_Click(object sender, RoutedEventArgs e)
        {
            this._pdfs.Remove((TrayPdf)((FrameworkElement)sender).DataContext);
            ShowCards();
        }
        #endregion

        #region Click -> Duplicate
        private void Duplicate_Click(object sender, RoutedEventArgs e)
        {
            DuplicateRequested?.Invoke((TrayPicture)((Button)sender).DataContext);
        }
        #endregion

        #region Click -> Add
        private void Add_Click(object sender, RoutedEventArgs e)
        {
            AddRequested?.Invoke();
        }
        #endregion

        #region Click -> Save All
        private void SaveAll_Click(object sender, RoutedEventArgs e)
        {
            SaveAllRequested?.Invoke();
        }
        #endregion
    }
}
