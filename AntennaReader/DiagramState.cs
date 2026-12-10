using AntennaReader.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

namespace AntennaReader
{
    /// <summary>
    /// Saves the state of the diagram 
    /// </summary>
    public class DiagramState
    {
        #region Attributes
        public Point? StartPoint { get; set; }
        public Point? EndPoint { get; set; }
        public Dictionary<int, (double, Point)> Measurements { get; set; }
        public List<(double AzimuthDeg, double RadiusPx)> Anchors { get; set; } // anchors of the traced curve
        public List<(double AzimuthDeg, double RadiusPx)> AutoTips { get; set; } // null tips the tracer pinned by itself
        public List<double> RejectedTipsDeg { get; set; } // azimuths of null tips the user removed or moved
        public Dictionary<int, double> DrawnRadii { get; set; } // what the user drew with the pen: 0.1 deg column -> radius the curve keeps
        public TraceCheck? Check { get; set; } // doubtful places of the traced curve, never changed
        public bool IsLocked { get; set; }
        public DrawingCanvasSetting Setting { get; set; }
        #endregion

        #region Constructor 1
        /// <summary>
        /// Default constructor
        /// </summary>
        public DiagramState()
        {
            this.StartPoint = null;
            this.EndPoint = null;
            this.Measurements = new Dictionary<int, (double, Point)>();
            this.Anchors = new List<(double AzimuthDeg, double RadiusPx)>();
            this.AutoTips = new List<(double AzimuthDeg, double RadiusPx)>();
            this.RejectedTipsDeg = new List<double>();
            this.DrawnRadii = new Dictionary<int, double>();
            this.IsLocked = false;
            this.Setting = new DrawingCanvasSetting();
        }
        #endregion

        #region Constructor 2
        /// <summary>
        /// Constructor with measurements, anchors, tips and settings as copy, used for undo/redo and saving/loading
        /// </summary>
        public DiagramState(Point? startPoint, Point? endPoint, Dictionary<int, (double, Point)> measurements, IReadOnlyList<(double AzimuthDeg, double RadiusPx)> anchors,
                            IReadOnlyList<(double AzimuthDeg, double RadiusPx)> autoTips, IReadOnlyList<double> rejectedTipsDeg, IReadOnlyDictionary<int, double> drawnRadii, TraceCheck? check, bool isLocked, DrawingCanvasSetting setting)
        {
            this.StartPoint = startPoint;
            this.EndPoint = endPoint;
            this.Measurements = new Dictionary<int, (double, Point)>(measurements);
            this.Anchors = new List<(double AzimuthDeg, double RadiusPx)>(anchors);
            this.AutoTips = new List<(double AzimuthDeg, double RadiusPx)>(autoTips);
            this.RejectedTipsDeg = new List<double>(rejectedTipsDeg);
            this.DrawnRadii = new Dictionary<int, double>(drawnRadii);
            this.Check = check;
            this.IsLocked = isLocked;
            this.Setting = setting.Clone();
        }
        #endregion
    }
}