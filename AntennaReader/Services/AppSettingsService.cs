using System;
using System.IO;
using System.Text.Json;
using AntennaReader.Infrastructure;
using AntennaReader.Models;

namespace AntennaReader.Services
{
    /// <summary>
    /// Reads and writes the app-wide settings file (settings.json beside the database).
    /// </summary>
    public static class AppSettingsService
    {
        #region Helper Function (Load)
        /// <summary>
        /// the stored settings; the defaults when there is no file yet or it cannot be read
        /// </summary>
        public static AppSettings Load()
        {
            try
            {
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsPath)) ?? new AppSettings();
            }
            catch (Exception exception) when (exception is IOException || exception is JsonException || exception is UnauthorizedAccessException)
            {
                return new AppSettings();
            }
        }
        #endregion

        #region Helper Function (Save)
        /// <summary>
        /// stores the settings; a file that cannot be written only means they are not remembered
        /// </summary>
        public static void Save(AppSettings settings)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.BaseFolder);
                File.WriteAllText(AppPaths.SettingsPath, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
            }
        }
        #endregion
    }
}
