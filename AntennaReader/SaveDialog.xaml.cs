using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace AntennaReader
{
    /// <summary>
    /// Interaction logic for SaveDialog.xaml
    /// </summary>
    public partial class SaveDialog : Window
    {
        #region Attributes
        public string antennaName { get; private set; } = string.Empty;
        public string owner { get; private set; } = string.Empty;
        public string state { get; private set; } = string.Empty;
        public string city { get; private set; } = string.Empty;
        #endregion

        #region Constructor1
        /// <summary>
        /// default empty dialog for saving brand new entries to the database.
        /// </summary>
        public SaveDialog()
        {
            InitializeComponent();
        }
        #endregion

        #region Constructor2
        /// <summary>
        /// special save dialog used by to modify an existing entry. it has prefilled components and diffrent button texts
        /// </summary>
        public SaveDialog(string name, string owner, string state, string city)
        {
            InitializeComponent();
            AntennaNameBox.Text = name;
            OwnerBox.Text = owner;
            StateBox.Text = state;
            CityBox.Text = city;
            this.Title = "Edit Antenna";
            SaveButton.Content = "Update";
        }
        #endregion

        #region Text Changed -> Antenna Name
        /// <summary>
        /// Save works only with an antenna name
        /// </summary>
        private void AntennaNameBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            SaveButton.IsEnabled = !string.IsNullOrWhiteSpace(AntennaNameBox.Text);
        }
        #endregion

        #region Function Click Save
        /// <summary>
        /// handles save click
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void Save_Click(object sender, RoutedEventArgs e)
        {
            string name = AntennaNameBox.Text.Trim();
            // return if antenna name is empty (the button is off then)
            if (string.IsNullOrWhiteSpace(name)) return;
            this.antennaName = name;
            this.owner = OwnerBox.Text.Trim();
            this.state = StateBox.Text.Trim();
            this.city = CityBox.Text.Trim();
            this.DialogResult = true;
        }
        #endregion
    }
}