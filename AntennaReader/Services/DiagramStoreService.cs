using System;
using System.Collections.Generic;
using System.Linq;
using AntennaReader.Infrastructure;
using AntennaReader.Models;
using Microsoft.EntityFrameworkCore;

namespace AntennaReader.Services
{
    /// <summary>
    /// writes one antenna diagram to the database: a new one, or in place of the one with the same name
    /// </summary>
    public static class DiagramStoreService
    {
        #region Helper Function (Save)
        /// <summary>
        /// saves the measured and the interpolated values under the name; an antenna with the same name (any case) is replaced.
        /// returns true when one was replaced
        /// </summary>
        public static bool Save(string name, string owner, string state, string city,
                                Dictionary<int, double> measured, Dictionary<int, double> interpolated)
        {
            using AppDbContext db = new AppDbContext();

            // 1. the antenna with this name, emptied; or a new one
            AntennaDiagram? diagram = db.AntennaDiagrams
                .Include(d => d.Measurements)
                .Include(d => d.InterpolatedMeasurements)
                .FirstOrDefault(d => d.AntennaName.ToLower() == name.ToLower());
            bool isReplaced = diagram != null;
            if (diagram != null)
            {
                db.AntennaMeasurements.RemoveRange(diagram.Measurements);
                db.AntennaInterpolatedMeasurements.RemoveRange(diagram.InterpolatedMeasurements);
                diagram.Measurements.Clear();
                diagram.InterpolatedMeasurements.Clear();
            }
            else
            {
                diagram = new AntennaDiagram { AntennaName = name };
                db.AntennaDiagrams.Add(diagram);
            }

            // 2. details and values
            diagram.AntennaOwner = owner;
            diagram.State = state;
            diagram.City = city;
            diagram.CreateDate = DateTime.Now;
            foreach (KeyValuePair<int, double> value in measured)
            {
                diagram.Measurements.Add(new AntennaMeasurement { Angle = value.Key, DbValue = value.Value });
            }
            foreach (KeyValuePair<int, double> value in interpolated)
            {
                diagram.InterpolatedMeasurements.Add(new AntennaInterpolatedMeasurement { Angle = value.Key, DbValue = value.Value });
            }
            db.SaveChanges();
            return isReplaced;
        }
        #endregion
    }
}
