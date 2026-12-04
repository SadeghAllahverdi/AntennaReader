using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows.Controls;
using AntennaReader.Infrastructure;

namespace AntennaReader.Services
{
    /// <summary>
    /// antenna names that are safe everywhere they go (database, PAT and CSV file names): only A-Z, a-z, 0-9, _ and -,
    /// and a free name like Windows suggests one when the name is taken
    /// </summary>
    public static class AntennaNameService
    {
        #region Helper Function (Clean)
        /// <summary>
        /// the typed name with umlauts written out (ä -> ae), spaces as _, every other character left out
        /// </summary>
        public static string Clean(string typed)
        {
            StringBuilder clean = new StringBuilder();
            foreach (char c in typed)
            {
                string? spelled = c switch
                {
                    'ä' => "ae", 'ö' => "oe", 'ü' => "ue", 'Ä' => "Ae", 'Ö' => "Oe", 'Ü' => "Ue", 'ß' => "ss",
                    ' ' => "_",
                    _ => null
                };
                if (spelled != null)
                {
                    clean.Append(spelled);
                }
                else if (IsAllowed(c))
                {
                    clean.Append(c);
                }
            }
            return clean.ToString();
        }
        #endregion

        #region Helper Function (Has Dropped)
        /// <summary>
        /// true when Clean would leave a character out (a space or an umlaut is written differently, not left out)
        /// </summary>
        public static bool HasDropped(string typed)
        {
            return typed.Any(c => !IsAllowed(c) && !" äöüÄÖÜß".Contains(c));
        }
        #endregion

        #region Helper Function (Clean Box)
        /// <summary>
        /// cleans a name box while the user types; the caret stays behind the kept characters. returns true when something was changed
        /// </summary>
        public static bool CleanBox(TextBox box)
        {
            string clean = Clean(box.Text);
            if (clean == box.Text)
            {
                return false;
            }
            int caret = Clean(box.Text.Substring(0, box.CaretIndex)).Length;
            box.Text = clean;
            box.CaretIndex = caret;
            return true;
        }
        #endregion

        #region Helper Function (Is Allowed)
        /// <summary>
        /// A-Z, a-z, 0-9, _ and -
        /// </summary>
        private static bool IsAllowed(char c)
        {
            return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-';
        }
        #endregion

        #region Helper Function (Free Name)
        /// <summary>
        /// name-2, name-3, ... : the first that is not taken (taken names compared without case, as the database does)
        /// </summary>
        public static string FreeName(string name, IEnumerable<string> taken)
        {
            HashSet<string> takenNames = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
            int number = 2;
            while (takenNames.Contains($"{name}-{number}"))
            {
                number++;
            }
            return $"{name}-{number}";
        }
        #endregion

        #region Helper Function (Names In Database)
        /// <summary>
        /// the names of all saved antennas
        /// </summary>
        public static List<string> NamesInDatabase()
        {
            using AppDbContext db = new AppDbContext();
            return db.AntennaDiagrams.Select(d => d.AntennaName).ToList();
        }
        #endregion
    }
}
