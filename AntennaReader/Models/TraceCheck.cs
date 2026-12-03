using System.Collections.Generic;

namespace AntennaReader.Models
{
    /// <summary>
    /// What TraceCheckService found doubtful in a traced curve (the reduced audit of engine/antenna_engine/checks.py).
    /// </summary>
    public class TraceCheck
    {
        #region Attributes
        public List<(int FromDeg, int ToDeg, string Message)> Sectors { get; set; } = new List<(int FromDeg, int ToDeg, string Message)>(); // places to look at, clockwise, both ends included
        public List<string> Blockers { get; set; } = new List<string>(); // reasons to ask before the curve is saved
        #endregion
    }
}
