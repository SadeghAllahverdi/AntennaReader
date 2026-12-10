using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using AntennaReader.Models;

namespace AntennaReader
{
    /// <summary>
    /// the strip on the right of the canvas: the dB value at every 10 degrees of the picture on show, read from its measurements
    /// </summary>
    public partial class ValueList : UserControl
    {
        #region Attributes
        public record ValueRow(string Angle, string Value, bool IsDoubtful); // one line of the list
        #endregion

        #region Constructor
        public ValueList()
        {
            InitializeComponent();
        }
        #endregion

        #region Helper Function (Show)
        /// <summary>
        /// one row per 10 degrees: the measured dB value, a dash where there is none; orange inside a sector the check doubts
        /// </summary>
        public void Show(Dictionary<int, (double, Point)> measurements, TraceCheck? check)
        {
            const int Step = 10;
            List<ValueRow> rows = new List<ValueRow>();
            for (int angle = 0; angle < 360; angle += Step)
            {
                string value = measurements.TryGetValue(angle, out (double Db, Point) measured) ? $"{Math.Round(measured.Db, 1) + 0.0:0.0}" : "–"; // + 0.0 turns -0 into 0
                rows.Add(new ValueRow($"{angle}°", value, IsDoubtful(angle, check)));
            }
            Rows.ItemsSource = rows;
        }
        #endregion

        #region Helper Function (Is Doubtful)
        /// <summary>
        /// inside one of the check's sectors (clockwise, both ends included, may pass 0)
        /// </summary>
        private static bool IsDoubtful(int angle, TraceCheck? check)
        {
            if (check == null)
            {
                return false;
            }
            return check.Sectors.Any(sector => (sector.FromDeg <= sector.ToDeg)
                ? angle >= sector.FromDeg && angle <= sector.ToDeg
                : angle >= sector.FromDeg || angle <= sector.ToDeg);
        }
        #endregion
    }
}
