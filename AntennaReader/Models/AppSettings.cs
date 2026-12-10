namespace AntennaReader.Models
{
    /// <summary>
    /// What the app remembers between runs for the whole app, not for one diagram. Stored by AppSettingsService.
    /// </summary>
    public class AppSettings
    {
        #region Attributes
        public string PictureFolder { get; set; } = ""; // the folder pictures were opened from last; empty -> none yet
        #endregion
    }
}
