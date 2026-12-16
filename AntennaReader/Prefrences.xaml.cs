using AntennaReader.Infrastructure;
using AntennaReader.Models;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace AntennaReader
{
    /// <summary>
    /// Interaction logic for PreferencesWindow.xaml
    /// Browse, apply, edit, rename and delete saved diagram preferences.
    /// </summary>
    public partial class Prefrences : Window
    {
        // attributes
        private ICollectionView? _preferenceView;

        #region Constructor
        public Prefrences()
        {
            InitializeComponent();
            LoadPreferenceListFromDatabase();
            UpdateButtons();
        }
        #endregion

        #region Selection Changed -> Preference List
        private void PreferenceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateButtons();
        }
        #endregion

        #region Helper -> Update Buttons
        /// <summary>
        /// every button and menu item works on the selected preference: off while none is selected
        /// </summary>
        private void UpdateButtons()
        {
            bool isSelected = GetSelectedPreference() != null;
            ApplyButton.IsEnabled = isSelected;
            EditButton.IsEnabled = isSelected;
            RenameButton.IsEnabled = isSelected;
            DeleteButton.IsEnabled = isSelected;
            PreferenceMenu.IsEnabled = isSelected;
        }
        #endregion

        #region Helper -> Load Preference List From Database
        /// <summary>
        /// reads all saved preferences from the database and shows them in the list
        /// </summary>
        private void LoadPreferenceListFromDatabase()
        {
            try
            {
                using (AppDbContext db = new AppDbContext())
                {
                    List<DrawingCanvasSetting> preferences = db.GetAllDCSettings().ToList();
                    PreferenceList.ItemsSource = preferences;

                    // Set up the CollectionView for search filtering
                    _preferenceView = CollectionViewSource.GetDefaultView(preferences);
                    _preferenceView.Filter = this.PreferenceFilter;
                }
            }
            catch (Exception ex)
            {
                AppDialog.Tell(this, AppDialog.Kind.Error, "Loading Failed", $"Failed to load preferences: {ex.Message}");
            }
        }
        #endregion

        #region Helper -> Preference Filter
        /// <summary>
        /// Filter function for preferences based on search text box input
        /// </summary>
        private bool PreferenceFilter(object row)
        {
            DrawingCanvasSetting? pref = row as DrawingCanvasSetting;
            if (pref == null) return false;

            string searchText = SearchBar.Text;
            if (string.IsNullOrEmpty(searchText)) return true;

            return pref.Name != null && pref.Name.ToLower().Contains(searchText.ToLower());
        }
        #endregion

        #region Text Changed -> Search Bar
        /// <summary>
        /// refreshes the preference list based on search bar input
        /// </summary>
        private void SearchBar_TextChanged(object sender, TextChangedEventArgs e)
        {
            _preferenceView?.Refresh();
        }
        #endregion

        #region Helper -> Get Selected Preference
        /// <summary>
        /// returns the currently selected preference, or null if nothing is selected
        /// </summary>
        private DrawingCanvasSetting? GetSelectedPreference()
        {
            return PreferenceList.SelectedItem as DrawingCanvasSetting;
        }
        #endregion

        #region Click -> Apply
        /// <summary>
        /// pushes the selected preference into the main canvas
        /// </summary>
        private void Apply_Click(object sender, RoutedEventArgs e)
        {
            DrawingCanvasSetting? selectedPreference = GetSelectedPreference();
            if (selectedPreference == null) return; // the button is off then

            if (this.Owner is MainWindow mainWindow)
            {
                mainWindow.LoadPreference(selectedPreference.Id);
            }
            this.Close();
        }
        #endregion

        #region Click -> Edit
        /// <summary>
        /// opens the settings window pre-loaded with the selected preference,
        /// then writes the edits back to the same preference row on save
        /// </summary>
        private void Edit_Click(object sender, RoutedEventArgs e)
        {
            DrawingCanvasSetting? selectedPreference = GetSelectedPreference();
            if (selectedPreference == null) return; // the button is off then

            SettingsWindow settingsWindow = new SettingsWindow(selectedPreference.Clone());
            settingsWindow.Owner = this;

            if (this.Owner is MainWindow mainWindow)
            {
                settingsWindow.SettingChanged += s => mainWindow.LoadPreference(s.Id);
            }

            bool? settingsResult = settingsWindow.ShowDialog();
            if (settingsResult != true) return;

            // write the edited values back to the same named row
            try
            {
                using (AppDbContext db = new AppDbContext())
                {
                    db.SaveDrawingCanvasSetting(selectedPreference.Name, settingsWindow.currentSetting.Clone());
                }
                LoadPreferenceListFromDatabase();
            }
            catch (Exception ex)
            {
                AppDialog.Tell(this, AppDialog.Kind.Error, "Saving Failed", $"Failed to save preference: {ex.Message}");
            }
        }
        #endregion

        #region Click -> Rename
        /// <summary>
        /// renames the selected preference
        /// </summary>
        private void Rename_Click(object sender, RoutedEventArgs e)
        {
            DrawingCanvasSetting? selectedPreference = GetSelectedPreference();
            if (selectedPreference == null) return; // the button is off then

            SettingNameInputDialog nameDialog = new SettingNameInputDialog();
            nameDialog.Owner = this;
            if (nameDialog.ShowDialog() != true || string.IsNullOrWhiteSpace(nameDialog.EnteredName))
            {
                return;
            }

            string newName = nameDialog.EnteredName.Trim();
            try
            {
                using (AppDbContext db = new AppDbContext())
                {
                    DrawingCanvasSetting? rowToRename = db.DrawingCanvasSettings.FirstOrDefault(s => s.Id == selectedPreference.Id);
                    if (rowToRename != null)
                    {
                        rowToRename.Name = newName;
                        rowToRename.LastModified = DateTime.Now;
                        db.SaveChanges();
                    }
                }
                LoadPreferenceListFromDatabase();
            }
            catch (Exception ex)
            {
                AppDialog.Tell(this, AppDialog.Kind.Error, "Rename Failed", $"Failed to rename: {ex.Message}");
            }
        }
        #endregion

        #region Click -> Delete
        /// <summary>
        /// deletes the selected preference after confirmation
        /// </summary>
        private void Delete_Click(object sender, RoutedEventArgs e)
        {
            DrawingCanvasSetting? selectedPreference = GetSelectedPreference();
            if (selectedPreference == null) return; // the button is off then

            bool confirmed = AppDialog.Ask(
                owner: this,
                caption: "Delete Preference",
                message: $"Delete preference '{selectedPreference.Name}'? This cannot be undone.",
                confirmText: "Delete",
                isDanger: true);
            if (!confirmed) return;

            try
            {
                using (AppDbContext db = new AppDbContext())
                {
                    db.DeleteDrawingCanvasSetting(selectedPreference.Name);
                }
                LoadPreferenceListFromDatabase();
            }
            catch (Exception ex)
            {
                AppDialog.Tell(this, AppDialog.Kind.Error, "Delete Failed", $"Failed to delete: {ex.Message}");
            }
        }
        #endregion

        #region Click -> Close
        private void Close_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }
        #endregion
    }
}