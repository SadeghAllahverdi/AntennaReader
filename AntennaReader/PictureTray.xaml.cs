using System;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

namespace AntennaReader
{
    /// <summary>
    /// the strip at the bottom with one card per open picture: click a card to work on it, x removes it, + adds pictures,
    /// Save All saves the traced ones. it only shows the pictures; the main window does the work
    /// </summary>
    public partial class PictureTray : UserControl
    {
        #region Attributes
        public ObservableCollection<TrayPicture> Pictures { get; } = new ObservableCollection<TrayPicture>();
        public event Action<TrayPicture>? PictureChosen;   // a card was clicked
        public event Action<TrayPicture>? RemoveRequested; // the x of a card was clicked
        public event Action? AddRequested;
        public event Action? SaveAllRequested;
        #endregion

        #region Constructor
        public PictureTray()
        {
            InitializeComponent();
            PictureList.ItemsSource = this.Pictures;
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
