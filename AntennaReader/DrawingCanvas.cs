using AntennaReader.Models;
using AntennaReader.Services;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AntennaReader
{
    public class DrawingCanvas : Canvas
    {
        #region States
        private bool _isDrawing = false;    // draw state
        private bool _isMoving = false;     // move state
        private bool _isResizing = false;   // resize stateS
        private bool _isDragging = false;   // drag state: a ring of the traced curve follows the mouse
        private bool _isLocked = false;     // locked state
        public bool IsLocked { get => _isLocked; set => _isLocked = value; }
        #endregion

        #region Attributes
        // image
        private BitmapImage? _backgroundImage = null;   // background image
        public bool HasBackgroundImage
        {
            get
            {
                return this._backgroundImage != null;
            }
        }
        private double _backgroundRotation = 0.0;       // background image rotation
        private double _bgDrawX = 0.0;                  // background image draw x position
        private double _bgDrawY = 0.0;                  // background image draw y position
        // diagram
        private Point? _startPoint = null;              // start point for draw
        private Point? _endPoint = null;                // end point for draw
        private Point? _moveStartPoint = null;          // start point for move
        private Point? _moveEndPoint = null;            // end point for move
        private string _resizeDirection = "";           // resize direction
        private (double AzimuthDeg, double RadiusPx)? _draggedRing = null; // anchor or tip being dragged; null -> a new anchor pulled off the curve
        private Point _dragStartPoint;                  // start point for drag
        private Point _mousePoint;                      // last mouse position on the diagram
        private Point _origin = new Point(0.0, 0.0);    // orign of the diagram
        private Point? _panPoint = null;                // screen point the view was last moved to with the middle button; null -> no pan
        private double _zoomFactor = 1.0;               // zoom factor
        public Point? DiagramCenter
        {
            get
            {
                if (this._startPoint == null || this._endPoint == null)
                {
                    return null;
                }
                Rect rect = new Rect(this._startPoint.Value, this._endPoint.Value);
                return new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
            }
        }
        public double DiagramRadiusX
        {
            get
            {
                if (this._startPoint == null || this._endPoint == null)
                {
                    return 0.0;
                }
                Rect rect = new Rect(this._startPoint.Value, this._endPoint.Value);
                return rect.Width / 2;
            }
        }
        public double DiagramRadiusY
        {
            get
            {
                if (this._startPoint == null || this._endPoint == null)
                {
                    return 0.0;
                }
                Rect rect = new Rect(this._startPoint.Value, this._endPoint.Value);
                return rect.Height / 2;
            }
        }
        public BitmapImage? BackgroundImage
        {
            get
            {
                return this._backgroundImage;
            }
        }
        public double BackgroundRotation
        {
            get
            {
                return this._backgroundRotation;
            }
        } 
        public double BackgroundDrawX
        {
            get
            {
                return this._bgDrawX;
            }
        }
        public double BackgroundDrawY
        {
            get
            {
                return this._bgDrawY;
            }
        }
        public bool HasDiagram
        {
            get
            {
                return this._startPoint != null && this._endPoint != null;
            }
        }

        public Dictionary<int, (double, Point)> measurements = new Dictionary<int, (double, Point)>(); // dictionary to store measurements
        private InterpolationMode _interpolationMode = InterpolationMode.Monotone;
        private Dictionary<int, double> _interpolatedMeasurements = new Dictionary<int, double>();
        private List<double> _detectedRingsDb = new List<double>(); // dB of the detected grid rings; empty -> the setting's contours are drawn
        public GridCalibration? DetectedGrid { get; private set; }      // grid found on the background image and confirmed with a scale; null -> none
        public int CurveStrokeIndex { get; private set; } = GridCalibration.DarkCurve; // curve of DetectedGrid that Ctrl+H traces: a colour stroke or DarkCurve
        public TracePreparation? CurvePreparation { get; private set; } // cost map of the traced curve, kept for the next anchor; null -> not traced
        public IReadOnlyList<(double AzimuthDeg, double RadiusPx)> Anchors { get; private set; } = new List<(double AzimuthDeg, double RadiusPx)>(); // replaced, never changed
        public IReadOnlyList<(double AzimuthDeg, double RadiusPx)> AutoTips { get; private set; } = new List<(double AzimuthDeg, double RadiusPx)>(); // null tips the tracer pinned by itself; replaced with the anchors
        public IReadOnlyList<double> RejectedTipsDeg { get; private set; } = new List<double>(); // azimuths of tips the user removed or moved; replaced with the anchors
        public IReadOnlyDictionary<int, double> DrawnRadii { get; private set; } = new Dictionary<int, double>(); // what the user drew with the pen: 0.1 deg column -> radius every later trace keeps; replaced with the anchors
        private bool _isPenMode = false;
        public bool IsPenMode // a press on the plot draws a pen line instead of dragging
        {
            get => this._isPenMode;
            set { this._isPenMode = value; this.InvalidateVisual(); }
        }
        private List<Point>? _penPoints = null;   // the line being drawn; null -> none
        private TraceCheck? _check = null;
        public TraceCheck? Check // doubtful places of the traced curve; null -> no traced curve
        {
            get
            {
                return this._check;
            }
            private set
            {
                this._check = value;
                CheckChanged?.Invoke();
            }
        }
        public event Action? CheckChanged; // a new trace, an undo or other values replaced the check
        public event Action? MeasurementsChanged; // dB values were added, replaced, turned or deleted
        // the user changed the traced curve: the anchors and rejected tips now, the drawn stretches to keep, and the line just drawn (null after a drag)
        public event Action<IReadOnlyList<(double AzimuthDeg, double RadiusPx)>, IReadOnlyList<double>, IReadOnlyDictionary<int, double>, IReadOnlyList<(double AzimuthDeg, double RadiusPx)>?>? CurveEdited;
        private bool _CanEditCurve
        {
            get
            {
                return this._isLocked && this.CurvePreparation != null && this.CurveCalibration() != null;
            }
        }
        public Func<GridCalibration>? ScaleGrid { get; set; } // set while the ring numbers are asked: the grid whose two outer rings they belong to
        private bool _isOverlayHidden = false;
        public bool IsOverlayHidden // only the background image is drawn, so that the plot under the lines can be seen
        {
            get
            {
                return this._isOverlayHidden;
            }
            set
            {
                this._isOverlayHidden = value;
                InvalidateVisual();
            }
        }
        public InterpolationMode InterpolationMode
        {
            get
            {
                return _interpolationMode;
            }

            set
            {
                _interpolationMode = value;
                _UpdateMeasurements();
                InvalidateVisual();
            }
        }
        // default diagram setting: cn change it from here or from the DiagramCanvasSetting.cs
        public DrawingCanvasSetting Setting { get; private set; } = new DrawingCanvasSetting();
        // undo-redo
        private bool _isPerformingUndoRedo = false; // are we doing undo-redo?
        public Stack<DiagramState> UndoStack = new Stack<DiagramState>(); // undo stack
        public Stack<DiagramState> RedoStack = new Stack<DiagramState>(); // redo stack
        private const int maxUndoRedoSteps = 120; // maximum undo-redo steps
        // dragging the traced curve: distances in screen pixels, the same at every zoom
        private const double GrabDistance = 8.0;   // the curve or a ring this close to the mouse can be grabbed
        private const double DragDistance = 3.0;   // a shorter drag is a click and changes nothing
        private const double ShowDistance = 60.0;  // rings this close to the mouse are drawn
        private const double RingRadius = 5.0;     // radius of the drawn anchors and tips
        private const double PenWidth = 6.0;       // width of the pen's line, screen px
        private const double AnchorFreeDeg = 3.0;  // a new anchor frees a drawn stretch this far to each side
        private const double PanStep = 40.0;       // screen px an arrow key moves the view
        // grid labels: dark text on a light see-through pill, readable on any scan
        private static readonly Brush LabelBrush = new SolidColorBrush(Color.FromRgb(0x24, 0x24, 0x24));
        private static readonly Brush LabelBackground = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255));
        #endregion

        #region Constructor 
        /// <summary>
        /// Initializes the canvas Object, sets default background and subscribes to mouse and keyboard events
        /// </summary>
        public DrawingCanvas()
        {
            this.Focusable = true;                 // enable keyboard focus
            // subscribe to mouse and key event handlers
            this.MouseLeftButtonDown += DrawingCanvas_MouseLeftButtonDown; // left click
            this.MouseLeftButtonUp += DrawingCanvas_MouseLeftButtonUp;     // left release
            this.MouseRightButtonDown += DrawingCanvas_MouseRightButtonDown; // right click
            this.MouseDown += DrawingCanvas_MouseDown;   // middle click
            this.MouseUp += DrawingCanvas_MouseUp;       // middle release
            this.MouseMove += DrawingCanvas_MouseMove;   // move
            this.MouseWheel += DrawingCanvas_MouseWheel; // wheel
            this.KeyDown += DrawingCanvas_KeyDown;       // keyboard button push
        }
        #endregion

        #region Event Handler (Mouse Move)
        /// <summary>
        /// handles mouse move events for draw, move , resize states.
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void DrawingCanvas_MouseMove(object sender, MouseEventArgs e)
        {
            Point p = e.GetPosition(this);     // get absolute position of the mouse
            Point pos = this._GetPositions(p); // recalculate position based on current origin and zoom factor
            this._mousePoint = pos;
            // determine the current state
            // 0. if panning -> the view follows the mouse; a release unseen ends the pan
            if (this._panPoint != null)
            {
                if (e.MiddleButton != MouseButtonState.Pressed)
                {
                    this._EndPan();
                    return;
                }
                this._origin += p - this._panPoint.Value;
                this._panPoint = p;
                this.InvalidateVisual();
                return;
            }
            // 0. if painting -> the stroke follows the mouse, in steps of a few screen px; a release unseen ends it without a change
            if (this._penPoints != null)
            {
                if (e.LeftButton != MouseButtonState.Pressed)
                {
                    this._penPoints = null;
                }
                else if ((pos - this._penPoints[^1]).Length * this._zoomFactor >= 3.0)
                {
                    this._penPoints.Add(pos);
                }
                this.InvalidateVisual();
                return;
            }
            // 1. if drag -> the ring follows the mouse; a button released unseen (such as after alt + tab) ends the drag without a change
            if (this._isDragging)
            {
                this._isDragging = e.LeftButton == MouseButtonState.Pressed;
                this.InvalidateVisual();
                return;
            }
            // 1. if not move or draw or resize -> set cursor icon, show the rings and the message near the mouse
            if (!this._isMoving && !this._isDrawing && !this._isResizing)
            {
                this._SetCursorIcon(pos);
                if (this._CanEditCurve)
                {
                    this.InvalidateVisual();
                }
                return;
            }
            // 1. resize -> call helper function for resize -> update visuals
            if (this._isResizing)
            {
                this.Resize(pos);
            }
            // 2. if move -> call helper function for resize -> update visuals
            if (this._isMoving)
            {
                this.Move(pos);
            }
            // 1. if draw -> call helper function for draw -> update visuals
            if (this._isDrawing)
            {
                this.Draw(pos);
            }
        }
        #endregion

        #region Event Handler (Mouse Left Release)
        /// <summary>
        /// handles when mouse left button is released -> reset draw, move, resize so that mouse move does not affect anything.
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void DrawingCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            // check if a stroke was painted
            if (this._penPoints != null)
            {
                this._EndPen();
                return;
            }
            // check if a ring of the traced curve was dragged
            if (this._isDragging)
            {
                this._EndDrag(this._GetPositions(e.GetPosition(this)));
                return;
            }
            // check if diagram is not too small
            if (this._isDrawing && this._startPoint != null && this._endPoint != null)
            { 
                double minimumDiagramSize = 25.0; // in pixel
                double diagramSize = (this._endPoint.Value - this._startPoint.Value).Length * this._zoomFactor;
                if (diagramSize < minimumDiagramSize)
                {
                    this.DeleteDiagram();
                    return;
                }
            }
            this._isDrawing = false;    // reset draw state
            this._isMoving = false;     // reset move state
            this._isResizing = false;   // reset resize state
            this._resizeDirection = ""; // reset resize direction
        }
        #endregion

        #region Event Handler (Mouse Left Click)
        /// <summary>
        /// handels when mouse left button is clicked -> determine operation (measure, resize, move, draw) and set states so 
        /// that mouse move can perform the correct operation.
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void DrawingCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            Point p = e.GetPosition(this); // get absolute position of the mouse
            Point pos = this._GetPositions(p); // recalculate position based on current origin and zoom factor
            if (this._panPoint != null)
            {
                return;
            }
            // determine the correct operation
            // 1. if diagram is locked -> measure angle, dbValue and position; on a traced curve -> start a drag or set an anchor
            if (this._isLocked)
            {
                if (this._CanEditCurve && this._isPenMode)
                {
                    this._penPoints = new List<Point> { pos };
                    this.CaptureMouse();
                    return;
                }
                if (this._CanEditCurve)
                {
                    this._StartDrag(pos);
                    return;
                }
                (int closestAngle, double dbValue, Point point)? result = this.MeasurePoint(pos);
                if (result != null) // if measurement is valid -> store it and update visuals
                {
                    this._SaveState(); // save state

                    int angle = result.Value.closestAngle;
                    double dbValue = result.Value.dbValue;
                    Point point = result.Value.point;
                    this.measurements[angle] = (dbValue, point);
                    this._UpdateMeasurements();
                    this.MeasurementsChanged?.Invoke();
                    this.InvalidateVisual();
                    return;
                }
            }
            // 2. if position of the event is near an edge-> set state: resize
            string rd = this._GetResizeDirection(pos);
            if (rd != "")
            {
                this._SaveState(); // save state

                this._isDrawing = false;
                this._isMoving = false;
                this._isResizing = true;
                this._resizeDirection = rd;
                return;
            }
            // 2. if position of the event is inside the ellipse -> set state: move
            if (this._IsInsideEllipse(pos))
            {
                this._SaveState(); // save state

                this._isDrawing = false;
                this._isResizing = false;
                this._isMoving = true;
                this._moveStartPoint = pos; // set move start point
                return;
            }
            // 3. if there is no start point -> set state: draw and set start point to the event position
            else if (this._startPoint == null)
            {
                this._SaveState(); // save state

                this._isMoving = false;
                this._isResizing = false;
                this._isDrawing = true;
                this._startPoint = pos; // set start point of diagram
                this._endPoint = pos;
                return;
            }
        }
        #endregion

        #region Event Handler (Mouse Right Click)
        /// <summary>
        /// handles when mouse right button is clicked -> removes the anchor or tip of the traced curve under the mouse
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void DrawingCanvas_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!this._CanEditCurve || this._isDragging)
            {
                return;
            }
            (double AzimuthDeg, double RadiusPx)? ring = this._RingAt(this._GetPositions(e.GetPosition(this)));
            if (ring != null)
            {
                this._EditCurve(ring, null);
            }
        }
        #endregion

        #region Event Handler (Middle Click)
        /// <summary>
        /// a press of the middle button starts moving the view (locked or not); the diagram and the picture stay as they are
        /// </summary>
        private void DrawingCanvas_MouseDown(object sender, MouseButtonEventArgs e)
        {
            bool isBusy = this._penPoints != null || this._isDragging || this._isDrawing || this._isMoving || this._isResizing;
            if (e.ChangedButton != MouseButton.Middle || isBusy)
            {
                return;
            }
            this._panPoint = e.GetPosition(this);
            this.Cursor = Cursors.ScrollAll;
            this.CaptureMouse();
            e.Handled = true;
        }
        #endregion

        #region Event Handler (Middle Release)
        /// <summary>
        /// a release of the middle button ends moving the view
        /// </summary>
        private void DrawingCanvas_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Middle && this._panPoint != null)
            {
                this._EndPan();
                e.Handled = true;
            }
        }
        #endregion

        #region Helper Function (End Pan)
        /// <summary>
        /// stops moving the view and gives the cursor back to what is under the mouse
        /// </summary>
        private void _EndPan()
        {
            this._panPoint = null;
            this.ReleaseMouseCapture();
            this._SetCursorIcon(this._mousePoint);
        }
        #endregion

        #region Event Handler (Mouse Wheel)
        /// <summary>
        /// handels when mouse wheel is scrolled -> zoom in or out based on the scroll direction
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void DrawingCanvas_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            // check if the diagram is defined
            if (this._startPoint == null || this._endPoint == null)
            {
                return;
            }

            Point p = e.GetPosition(this); // get absolute position of the mouse

            double delta = e.Delta > 0 ? 1.1 : 0.9; // determine zoom direction
            double zf = this._zoomFactor;           // save current zoom factor

            // recalculate position based on current zoom factor and origin
            Point pos = this._GetPositions(p);

            // update zoom factor
            this._zoomFactor *= delta;
            this._zoomFactor = Math.Clamp(this._zoomFactor, 0.1, 60.0); // clamp zoom factor to a range

            // update origin
            double ox = p.X - pos.X * this._zoomFactor;
            double oy = p.Y - pos.Y * this._zoomFactor;
            this._origin = new Point(ox, oy);

            this.InvalidateVisual();
        }
        #endregion

        #region Event Handler (Key Down)
        /// <summary>
        /// handles keys: the arrows move the view (locked or not); when the diagram is locked E or Q rotates the background image
        /// and A or D turns the measurements by 10°
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void DrawingCanvas_KeyDown(object sender, KeyEventArgs e)
        {
            // the arrows move the view: the picture goes the way the arrow points
            Vector? step = e.Key switch
            {
                Key.Up => new Vector(0.0, -PanStep),
                Key.Down => new Vector(0.0, PanStep),
                Key.Left => new Vector(-PanStep, 0.0),
                Key.Right => new Vector(PanStep, 0.0),
                _ => null,
            };
            if (step != null)
            {
                this._origin += step.Value;
                this.InvalidateVisual();
                e.Handled = true;
                return;
            }
            // check if diagram is defined
            if (this._startPoint == null || this._endPoint == null)
            {
                return;
            }
            // check if diagram is locked
            if (!this._isLocked)
            {
                return;
            }

            bool eventHandled = false;

            // rotate background counter clockwise 
            if (e.Key == Key.Q)
            {
                this._backgroundRotation -= 1.0;
                eventHandled = true;
            }
            // rotate background clockwise
            else if (e.Key == Key.E)
            {
                this._backgroundRotation += 1.0;
                eventHandled = true;
            }

            else if (e.Key == Key.A) // rotate measurements CCW by 10°
            {
                this._SaveState();
                Dictionary<int, (double, Point)> rotated = new Dictionary<int, (double, Point)>();
                foreach (var kvp in this.measurements)
                {
                    int newAngle = (kvp.Key - 10) % 360;
                    if (newAngle < 0) newAngle += 360;
                    rotated[newAngle] = (kvp.Value.Item1, new Point(0, 0));
                }
                this.measurements = rotated;
                this.MeasurementsChanged?.Invoke();
                eventHandled = true;
            }

            else if (e.Key == Key.D) // rotate measurements CW by 10°
            {
                this._SaveState();
                Dictionary<int, (double, Point)> rotated = new Dictionary<int, (double, Point)>();
                foreach (var kvp in this.measurements)
                {
                    int newAngle = (kvp.Key + 10) % 360;
                    rotated[newAngle] = (kvp.Value.Item1, new Point(0, 0));
                }
                this.measurements = rotated;
                this.MeasurementsChanged?.Invoke();
                eventHandled = true;
            }

            if (eventHandled)
            {
                e.Handled = true;
                this._UpdateMeasurements();
                this.InvalidateVisual();
            }

        }
        #endregion

        #region Render
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);

            dc.PushTransform(new TranslateTransform(this._origin.X, this._origin.Y)); // shift coordinate system to origin
            dc.PushTransform(new ScaleTransform(this._zoomFactor, this._zoomFactor)); // multiply coordinate system with zoom factor

            // draw background image if available
            if (this._backgroundImage != null)
            {
                // image width and height
                double bgWidth = this._backgroundImage.PixelWidth;
                double bgHeight = this._backgroundImage.PixelHeight;
                // the start point to draw bg image
                if (this._bgDrawX == 0.0 && this._bgDrawY == 0.0)
                {
                    double screenCenterX = this.ActualWidth / 2;
                    double screenCenterY = this.ActualHeight / 2;

                    double worldCenterx = (screenCenterX - this._origin.X) / _zoomFactor;
                    double worldCenterY = (screenCenterY - this._origin.Y) / _zoomFactor;

                    this._bgDrawX = worldCenterx - (bgWidth / 2);
                    this._bgDrawY = worldCenterY - (bgHeight / 2);
                }
                // center of bg image
                double bgCenterX = this._bgDrawX + bgWidth / 2;
                double bgCenterY = this._bgDrawY + bgHeight / 2;

                dc.PushTransform(new TranslateTransform(bgCenterX, bgCenterY));    // shift coordinate system to image center
                dc.PushTransform(new RotateTransform(this._backgroundRotation));   // rotate coordinate system
                dc.PushTransform(new TranslateTransform(-bgCenterX, -bgCenterY));  // reset coordinate system
                // draw image
                dc.DrawImage(this._backgroundImage, new Rect(this._bgDrawX, this._bgDrawY, bgWidth, bgHeight));
                // remove all transforms
                dc.Pop();
                dc.Pop();
                dc.Pop();
            }
            // check if there is a diagram defined and shown
            if (this._startPoint == null || this._endPoint == null || this._isOverlayHidden)
            {
                // remove all transforms and return
                dc.Pop();
                dc.Pop();
                return;
            }

            // all lines and labels below are in screen pixels (_ScreenPen, _ScreenText): the same at every zoom, so they never hide the plot
            const double SpokeStartFraction = 0.2; // spokes start this far out, the main axes at the centre: there the spokes would cover the curve

            // define rectangle based on start and end points
            Rect rect = new Rect(this._startPoint.Value, this._endPoint.Value);
            // calculate center point
            Point center = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
            // define ellipse based
            EllipseGeometry ellipse = new EllipseGeometry(center, rect.Width / 2, rect.Height / 2);

            dc.DrawRectangle(null, this._ScreenPen(Brushes.Red, 1.0), rect); // draw rectangle
            dc.DrawGeometry(null, this._ScreenPen(Brushes.Blue, 1.5), ellipse); // draw ellipse

            // draw radial lines and labels, turned with the detected grid
            Pen spokePen = this._ScreenPen(new SolidColorBrush(Color.FromArgb(160, 128, 128, 128)), 1.0);
            for (int deg = 0; deg < 360; deg += 10) // every 10 degrees
            {
                double startFraction = (deg % 90 == 0) ? 0.0 : SpokeStartFraction;
                dc.DrawLine(spokePen, this._DiagramPoint(deg, startFraction), this._DiagramPoint(deg, 1.0));
                // label
                FormattedText text = this._ScreenText($"{deg}°", 11, LabelBrush);
                this._DrawLabel(dc, text, this._DiagramPoint(deg, 1.1));
            }
            // while the ring numbers are asked: only those two rings, so the user reads the numbers off the right ones
            if (this.ScaleGrid != null)
            {
                GridCalibration grid = this.ScaleGrid();
                Pen askedPen = this._ScreenPen(Brushes.Magenta, 1.5);
                for (int i = 0; i < Math.Min(2, grid.RingRadiiY.Count); i++)
                {
                    dc.DrawEllipse(null, askedPen, center, grid.RingRadiiX[i], grid.RingRadiiY[i]);
                }
            }
            // draw contour lines and labels: the detected grid rings if the scale came from them, else from drawing canvas setting
            List<double> contours = (this._detectedRingsDb.Count > 0) ? this._detectedRingsDb : Setting.GetContours();
            double lastLabelEnd = double.NegativeInfinity; // labels from the centre outwards; one that would overlap the previous is left out
            IEnumerable<double> shownContours = (this.ScaleGrid != null) ? Enumerable.Empty<double>() : contours.OrderBy(db => this.DistanceFromDb(db));
            foreach (double cr in shownContours)
            {
                // calculate rx and ry based on contour value
                double r = this.DistanceFromDb(cr);
                double rx = (rect.Width / 2) * r;
                double ry = (rect.Height / 2) * r;
                // define ellipse 
                EllipseGeometry contourEllipse = new EllipseGeometry(center, rx, ry);
                // draw contour ellipse
                dc.DrawGeometry(null, this._ScreenPen(Brushes.LightGray, 1.0), contourEllipse);
                // label
                FormattedText text = this._ScreenText($"{Math.Round(cr, 1) + 0.0:0.#}dB", 10, Brushes.Red); // + 0.0 turns -0 into 0

                double tx = center.X + rx; // x component of label
                double ty = center.Y;      // y component of label
                // draw label
                if (tx - text.Width / 2 > lastLabelEnd)
                {
                    lastLabelEnd = this._DrawLabel(dc, text, new Point(tx, ty)).Right;
                }
            }

            // draw raw measured dots; a traced curve has one at every degree and is drawn as a line only
            Brush fillColor = Brushes.Yellow;
            Brush strokeColor = Brushes.Orange;
            Pen strokePen = this._ScreenPen(strokeColor, 1.0);
            double dotRadius = 3.0 / this._zoomFactor;

            if (this.measurements.Count < 360)
            {
                foreach (KeyValuePair<int, (double, Point)> entry in this.measurements)
                {
                    dc.DrawEllipse(fillColor, strokePen, entry.Value.Item2, dotRadius, dotRadius);
                }
            }

            // draw the pen's line under the curve
            this._DrawPenLine(dc);

            // draw interpolated curve from dense 0-359 dictionary
            Pen curvePen = this._ScreenPen(Brushes.Orange, 1.5);
            List<Point> curvePoints = this._CurvePoints();
            for (int i = 0; i < curvePoints.Count; i++)
            {
                dc.DrawLine(curvePen, curvePoints[i], curvePoints[(i + 1) % curvePoints.Count]);
            }

            // draw the doubtful sectors of the traced curve round the diagram
            if (this.Check != null)
            {
                this._DrawSectors(dc, this.Check);
            }

            // draw the rings of the traced curve near the mouse on top: anchors yellow, tips the tracer pinned by itself cyan
            if (this._CanEditCurve)
            {
                Pen anchorPen = this._ScreenPen(Brushes.Yellow, 1.5);
                this._DrawRings(dc, anchorPen, this.Anchors);
                this._DrawRings(dc, this._ScreenPen(Brushes.Cyan, 1.5), this.AutoTips);
                if (this._isDragging)
                {
                    dc.DrawEllipse(null, anchorPen, this._mousePoint, RingRadius / this._zoomFactor, RingRadius / this._zoomFactor);
                }
            }

            // remove all transforms
            dc.Pop();
            dc.Pop();
        }
        #endregion

        #region Helper Function (dB From Distance)
        public double DbFromDistance(double normalizedDistance)
        {
            normalizedDistance = Math.Clamp(normalizedDistance, 0.0, 1.0);
            if (!Setting.IsLogScale)
            {
                //: for eqo distance mode: lower bound at edge of the diagram, upper bound at center. scale linear
                if (Setting.upperBound <= Setting.lowerBound) return Setting.lowerBound;
                double db = RadialScale.FromSetting(Setting, 1.0).DbFromRadius(normalizedDistance);
                return Math.Clamp(db, Setting.lowerBound, Setting.upperBound);
            }
            // for log: 0 dB at edge, upperbound at center. scale logarithmic
            double logDb = RadialScale.FromSetting(Setting, 1.0).DbFromRadius(Math.Max(normalizedDistance, 1e-6));
            return Math.Clamp(logDb, 0.0, Setting.upperBound);
        }
        #endregion

        #region Helper Function (Distance From dB)
        private double DistanceFromDb(double db)
        {
            // for eqo dist mode: convert db to normalized distance linearly
            if (!Setting.IsLogScale)
            {
                if (Setting.upperBound <= Setting.lowerBound) return 1.0;
                db = Math.Clamp(db, Setting.lowerBound, Setting.upperBound);
                return Math.Clamp(RadialScale.FromSetting(Setting, 1.0).RadiusFromDb(db), 0.0, 1.0);
            }
            // for log: convert db to normalized distance logarithmically
            db = Math.Clamp(db, 0.0, Setting.upperBound);
            return RadialScale.FromSetting(Setting, 1.0).RadiusFromDb(db);
        }
        #endregion

        #region Helper Function (Apply Setting)
        /// <summary>
        /// applies new diagram settings and refreshes the canvas
        /// </summary>
        public void ApplySetting(DrawingCanvasSetting setting)
        {
            this.Setting = setting;
            this._detectedRingsDb.Clear(); // a new scale -> the old ring labels no longer apply
            this._UpdateMeasurements();
            this.InvalidateVisual();
        }
        #endregion

        #region Helper Function (Enable Equal-Distance Mode)
        /// <summary>
        /// switches to equal-distance (linear) mode with a given upper dB bound
        /// </summary>
        public void EnableEqualDistanceMode(int db)
        {
            Setting.IsLogScale = false;
            Setting.upperBound = Math.Max(1, db);
            // pick a contour step that gives a reasonable number of rings
            var validSteps = Setting.GetValidContourSteps();
            if (validSteps.Count > 0 && !validSteps.Contains(Setting.ContourStep))
            {
                Setting.ContourStep = validSteps[validSteps.Count / 2];
            }
            _UpdateMeasurements();
            InvalidateVisual();
        }
        #endregion

        #region Helper Function (Enable Log Mode)
        public void EnableLogMode()
        {
            Setting.IsLogScale = true;
            if (Setting.upperBound <= 0)
            {
                Setting.upperBound = 30.0;
            }
            Setting.ContourStep = 5;
            _UpdateMeasurements();
            InvalidateVisual();
        }
        #endregion

        #region Helper Function (Trim State Stack)
        /// <summary>
        /// keeps the undo and redo stack withing a certain limit
        /// </summary>
        private void TrimStateStack(Stack<DiagramState> stateStack)
        {
            // check if stack exeeds maximum limit
            if (stateStack.Count <= maxUndoRedoSteps)
            {
                return;
            }

            DiagramState[] statesArray = stateStack.ToArray(); // convert stack to array -> so i can trim and reverse it ...
            stateStack.Clear(); // clear stack
            foreach (DiagramState state in statesArray.Take(maxUndoRedoSteps).Reverse())
            {
                stateStack.Push(state); // rebuild stack
            }
        }
        #endregion

        #region Helper Function (Save Diagram State)
        /// <summary>
        /// saves the current states of the diagram
        /// </summary>
        private void _SaveState()
        {
            // check if we are performing undo-redo -> do not save state
            if (this._isPerformingUndoRedo)
            {
                return;
            }
            this.UndoStack.Push(this._CurrentState()); // push current state to undo stack
            this.RedoStack.Clear(); // clear redo stack
            this.TrimStateStack(this.UndoStack); // trim undo stack just in case
        }
        #endregion

        #region Helper Function (Current State)
        /// <summary>
        /// a copy of everything undo and redo bring back
        /// </summary>
        private DiagramState _CurrentState()
        {
            return new DiagramState(
                this._startPoint,
                this._endPoint,
                this.measurements,
                this.Anchors,
                this.AutoTips,
                this.RejectedTipsDeg,
                this.DrawnRadii,
                this.Check,
                this._isLocked,
                this.Setting
            );
        }
        #endregion

        #region Helper Function (Restore State)
        /// <summary>
        /// sets the diagram back to a saved state
        /// </summary>
        private void _RestoreState(DiagramState state)
        {
            this._startPoint = state.StartPoint;
            this._endPoint = state.EndPoint;
            this.measurements = new Dictionary<int, (double, Point)>(state.Measurements);
            this.Anchors = new List<(double AzimuthDeg, double RadiusPx)>(state.Anchors);
            this.AutoTips = new List<(double AzimuthDeg, double RadiusPx)>(state.AutoTips);
            this.RejectedTipsDeg = new List<double>(state.RejectedTipsDeg);
            this.DrawnRadii = new Dictionary<int, double>(state.DrawnRadii);
            this.Check = state.Check;
            this._isLocked = state.IsLocked;
            this.Setting = state.Setting.Clone();
            this._UpdateMeasurements();
            this.MeasurementsChanged?.Invoke();
        }
        #endregion

        #region Helper function (Undo)
        /// <summary>
        /// Undo the last action
        /// </summary>
        public void Undo()
        {
            // check if undo stack is empty
            if (this.UndoStack.Count == 0)
            {
                return;
            }
            // set flag -> performing undo-redo
            this._isPerformingUndoRedo = true;
            // save current state to redo stack
            this.RedoStack.Push(this._CurrentState());
            this.TrimStateStack(this.RedoStack);
            // pop undo stack -> previous state
            DiagramState prevState = this.UndoStack.Pop();
            // reset attributes to previous state
            this._RestoreState(prevState);

            this._isPerformingUndoRedo = false; // reset flag -> not performing undo-redo
            this.InvalidateVisual(); // update visuals
        }
        #endregion

        #region Helper function (Redo)
        /// <summary>
        /// Redo the last action
        /// </summary>
        public void Redo()
        {
            // check if redo stack is empty
            if (this.RedoStack.Count == 0)
            {
                return;
            }
            // set flag -> performing undo-redo
            this._isPerformingUndoRedo = true;
            // save current state to undo stack
            this.UndoStack.Push(this._CurrentState());
            this.TrimStateStack(this.UndoStack);
            DiagramState nextState = this.RedoStack.Pop();
            // reset attributes to previous state
            this._RestoreState(nextState);

            this._isPerformingUndoRedo = false; // reset flag -> not performing undo-redo
            this.InvalidateVisual(); // update visuals
        }
        #endregion

        #region Helper Function (Get Positions)
        /// <summary>
        /// converts absolute position of the mouse to a position on the diagram based on origin and zoom factor
        /// </summary>
        /// <param name="pos"></param>
        /// <returns></returns>
        private Point _GetPositions(Point pos)
        {
            double x = (pos.X - this._origin.X) / this._zoomFactor;
            double y = (pos.Y - this._origin.Y) / this._zoomFactor;
            return new Point(x, y);
        }
        #endregion

        #region Helper Function (is Mouse Inside Ellipse)
        private bool _IsInsideEllipse(Point pos)
        {
            // check if start and end points are defined
            if (this._startPoint == null || this._endPoint == null)
            {
                return false; // if diagram is not defined -> return false
            }
            // define a rectangle using start and end points
            Rect rect = new Rect(this._startPoint.Value, this._endPoint.Value);
            // calculate center 
            Point center = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
            // define ellipse
            EllipseGeometry ellipse = new EllipseGeometry(center, rect.Width / 2, rect.Height / 2);
            // does ellipse contain the position?
            return ellipse.FillContains(pos);
        }
        #endregion

        #region Helper Function (Get Resize Direction)
        /// <summary>
        /// determines the correct resize edge based on the position 
        /// </summary>
        /// <param name="pos"></param>
        /// <returns></returns>
        private string _GetResizeDirection(Point pos)
        {
            // check if start and end points are defined
            if (this._startPoint == null || this._endPoint == null)
            {
                return ""; // if diagram is not defined -> return empty string
            }
            // define a rectangle using start and end points
            Rect rect = new Rect(this._startPoint.Value, this._endPoint.Value);
            // define threshold for edge detection (10 pixels)
            const double threshold = 10.0;

            // Note : coordinate system is : top-left (0,0), bottom-right (width, height)
            // pos between top and bottom edge
            if (pos.Y >= rect.Top && pos.Y <= rect.Bottom)
            {
                // and near left edge?
                if (Math.Abs(pos.X - rect.Left) <= threshold)
                {
                    return "Left";
                }
                // and near right edge?
                if (Math.Abs(pos.X - rect.Right) <= threshold)
                {
                    return "Right";
                }
            }
            // pos between left and right edge
            if (pos.X >= rect.Left && pos.X <= rect.Right)
            {
                // and near bottom edge?
                if (Math.Abs(pos.Y - rect.Bottom) <= threshold)
                {
                    return "Bottom";
                }
                // and near top edge?
                if (Math.Abs(pos.Y - rect.Top) <= threshold)
                {
                    return "Top";
                }
            }
            return "";
        }
        #endregion

        #region Helper Function (Set Cursor Icon)
        /// <summary>
        /// determines the correct cursor icon based on the position
        /// </summary>
        /// <param name="pos"></param>
        private void _SetCursorIcon(Point pos)
        {
            // if diagram is locked -> set hand cursor where the traced curve can be grabbed, else arrow cursor, and return
            if (this._isLocked)
            {
                bool canGrab = this._CanEditCurve && (this._RingAt(pos) != null || this._IsOnCurve(pos));
                this.Cursor = (this._CanEditCurve && this._isPenMode) ? Cursors.Pen : canGrab ? Cursors.Hand : Cursors.Arrow;
                return;
            }
            // if mouse if near an edge -> set resize cursor
            string edge = this._GetResizeDirection(pos);
            if (edge == "Left" || edge == "Right")
            {
                this.Cursor = Cursors.SizeWE;
            }
            else if (edge == "Bottom" || edge == "Top")
            {
                this.Cursor = Cursors.SizeNS;
            }
            // if mouse is inside ellipse -> set move cursor
            else if (this._IsInsideEllipse(pos))
            {
                this.Cursor = Cursors.SizeAll;
            }
            // default -> set arrow cursor
            else
            {
                this.Cursor = Cursors.Arrow;
            }
        }
        #endregion

        #region Helper Function (Set Background Image)
        /// <summary>
        /// sets the background image
        /// </summary>
        /// <param name="filePath"></param>
        public void SetBackgroundImage(string filePath)
        {
            BitmapImage raw = new BitmapImage(new Uri(filePath, UriKind.Absolute));
            FormatConvertedBitmap converted = new FormatConvertedBitmap();
            converted.BeginInit();
            converted.Source = raw;
            converted.DestinationFormat = System.Windows.Media.PixelFormats.Bgr24;
            converted.EndInit();
            
            using MemoryStream ms = new MemoryStream();
            PngBitmapEncoder encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(converted));
            encoder.Save(ms);
            ms.Position = 0;

            BitmapImage normalized = new BitmapImage();
            normalized.BeginInit();
            normalized.CacheOption = BitmapCacheOption.OnLoad;
            normalized.StreamSource = ms;
            normalized.EndInit();
            normalized.Freeze();

            this._backgroundImage = normalized;
            this._detectedRingsDb.Clear();
            this.SetDetectedCurve(null);
        }
        #endregion

        #region Helper Function (Set Detected Rings)
        /// <summary>
        /// dB values of the detected grid rings: drawn and labelled instead of the setting's contours until the next setting or image
        /// </summary>
        public void SetDetectedRings(List<double> ringsDb)
        {
            this._detectedRingsDb = ringsDb;
            InvalidateVisual();
        }
        #endregion

        #region Helper Function (Set Detected Curve)
        /// <summary>
        /// detected grid and the curve of it that Ctrl+H traces (null -> no grid, the old extraction); the cost map and the anchors of the old
        /// curve are dropped
        /// </summary>
        public void SetDetectedCurve(GridCalibration? grid, int curveStrokeIndex = GridCalibration.DarkCurve)
        {
            this.DetectedGrid = grid;
            this.CurveStrokeIndex = curveStrokeIndex;
            this.CurvePreparation = null;
            this.Anchors = new List<(double AzimuthDeg, double RadiusPx)>();
            this.AutoTips = new List<(double AzimuthDeg, double RadiusPx)>();
            this.RejectedTipsDeg = new List<double>();
            this.DrawnRadii = new Dictionary<int, double>();
            this.Check = null;
            InvalidateVisual();
        }
        #endregion

        #region Helper Function (Curve Calibration)
        /// <summary>
        /// the detected grid about the ellipse's current centre in image pixels (a nudge by the user counts); null -> no grid or no ellipse
        /// </summary>
        public GridCalibration? CurveCalibration()
        {
            if (this.DetectedGrid == null || this.DiagramCenter == null)
            {
                return null;
            }
            Point centre = this.DiagramCenter.Value;
            return this.DetectedGrid.WithCentre(centre.X - this._bgDrawX, centre.Y - this._bgDrawY);
        }
        #endregion

        #region Helper Function (Set Traced Curve)
        /// <summary>
        /// the 360 traced dB values, the anchors the tracer enforced, the tips it pinned by itself, the tips it was told to leave out, the
        /// doubtful places, its cost map for the next anchor and what the user drew with the pen, as one undo state
        /// </summary>
        public void SetTracedCurve(Dictionary<int, double> angleDb, IReadOnlyList<(double AzimuthDeg, double RadiusPx)> anchors,
                                   IReadOnlyList<(double AzimuthDeg, double RadiusPx)> autoTips, IReadOnlyList<double> rejectedTipsDeg, TraceCheck check, TracePreparation preparation,
                                   IReadOnlyDictionary<int, double>? drawnRadii = null)
        {
            // 1. values first: SetMeasurements saves the undo state with the previous anchors and tips
            this.SetMeasurements(angleDb);
            // 2. anchors, tips and cost map
            this.Anchors = new List<(double AzimuthDeg, double RadiusPx)>(anchors);
            this.AutoTips = new List<(double AzimuthDeg, double RadiusPx)>(autoTips);
            this.RejectedTipsDeg = new List<double>(rejectedTipsDeg);
            this.DrawnRadii = (drawnRadii != null) ? new Dictionary<int, double>(drawnRadii) : new Dictionary<int, double>();
            this.Check = check;
            this.CurvePreparation = preparation;
        }
        #endregion

        #region Helper Function (Start Drag)
        /// <summary>
        /// left click on a traced curve: ctrl + click sets an anchor there, a click on a ring or on the curve starts a drag
        /// </summary>
        private void _StartDrag(Point pos)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                this._EditCurve(null, pos);
                return;
            }
            (double AzimuthDeg, double RadiusPx)? ring = this._RingAt(pos);
            if (ring == null && !this._IsOnCurve(pos))
            {
                return;
            }
            this._draggedRing = ring;
            this._dragStartPoint = pos;
            this._isDragging = true;
            this.CaptureMouse(); // the release counts outside the canvas too
        }
        #endregion

        #region Helper Function (End Drag)
        /// <summary>
        /// the dragged ring becomes an anchor where it was dropped, unless the mouse hardly moved
        /// </summary>
        private void _EndDrag(Point pos)
        {
            this._isDragging = false;
            this.ReleaseMouseCapture();
            this.InvalidateVisual();
            if (this._CanEditCurve && (pos - this._dragStartPoint).Length * this._zoomFactor >= DragDistance)
            {
                this._EditCurve(this._draggedRing, pos);
            }
        }
        #endregion

        #region Helper Function (Edit Curve)
        /// <summary>
        /// the anchors and rejected tips without the removed ring and with an anchor at the added point; MainWindow traces again with them.
        /// a removed tip is rejected, else the tracer would pin it again. the newest edit wins: a stretch drawn with the pen gives way
        /// round a new anchor, else the anchor would move only its own degree
        /// </summary>
        private void _EditCurve((double AzimuthDeg, double RadiusPx)? removed, Point? added)
        {
            List<(double AzimuthDeg, double RadiusPx)> anchors = this.Anchors.ToList();
            List<double> rejectedTipsDeg = this.RejectedTipsDeg.ToList();
            IReadOnlyDictionary<int, double> drawnRadii = this.DrawnRadii;
            if (removed != null && !anchors.Remove(removed.Value) && this.AutoTips.Contains(removed.Value))
            {
                rejectedTipsDeg.Add(removed.Value.AzimuthDeg);
            }
            if (added != null)
            {
                // on the nearest whole degree: the values are kept per degree, an anchor between two would not show in them
                (double azimuthDeg, double radiusPx) = this.CurveCalibration()!.ToPlotPolar(added.Value.X - this._bgDrawX, added.Value.Y - this._bgDrawY);
                anchors.Add((Math.Round(azimuthDeg) % 360.0, radiusPx));
                int anchorColumn = CurveTracerService.Column(azimuthDeg);
                int freeColumns = (int)(AnchorFreeDeg * CurveTracerService.ColumnCount / 360.0);
                drawnRadii = this.DrawnRadii
                    .Where(drawn => Math.Abs(((drawn.Key - anchorColumn) % CurveTracerService.ColumnCount + 3 * CurveTracerService.ColumnCount / 2) % CurveTracerService.ColumnCount - CurveTracerService.ColumnCount / 2) > freeColumns)
                    .ToDictionary(drawn => drawn.Key, drawn => drawn.Value);
            }
            this.CurveEdited?.Invoke(anchors, rejectedTipsDeg, drawnRadii, null);
        }
        #endregion

        #region Helper Function (End Pen)
        /// <summary>
        /// the line just drawn, without the hand's wobble and in the plot's frame, goes to MainWindow, which traces along it. what is
        /// traced under it is then kept (DrawnRadii) and the line itself forgotten. the newest edit wins: an anchor the line passes
        /// would pin the curve to where it was, so it goes
        /// </summary>
        private void _EndPen()
        {
            GridCalibration calibration = this.CurveCalibration()!;
            List<(double AzimuthDeg, double RadiusPx)> line = _WithoutWobble(this._penPoints!)
                .Select(point => calibration.ToPlotPolar(point.X - this._bgDrawX, point.Y - this._bgDrawY))
                .ToList();
            this._penPoints = null;
            this.ReleaseMouseCapture();
            this.InvalidateVisual();
            Dictionary<int, double> lineColumns = CurveTracerService.LineColumns(line);
            List<(double AzimuthDeg, double RadiusPx)> anchors = this.Anchors.Where(anchor => !lineColumns.ContainsKey(CurveTracerService.Column(anchor.AzimuthDeg))).ToList();
            this.CurveEdited?.Invoke(anchors, this.RejectedTipsDeg, this.DrawnRadii, line);
        }
        #endregion

        #region Helper Function (Without Wobble)
        /// <summary>
        /// the drawn points without the hand's wobble: every point becomes the mean of itself and up to two neighbours on each side,
        /// fewer near the ends, so the ends stay where they are
        /// </summary>
        private static List<Point> _WithoutWobble(List<Point> points)
        {
            const int Reach = 2;

            List<Point> smooth = new List<Point>();
            for (int i = 0; i < points.Count; i++)
            {
                int reach = Math.Min(Reach, Math.Min(i, points.Count - 1 - i));
                double x = 0.0;
                double y = 0.0;
                for (int j = i - reach; j <= i + reach; j++)
                {
                    x += points[j].X;
                    y += points[j].Y;
                }
                smooth.Add(new Point(x / (2 * reach + 1), y / (2 * reach + 1)));
            }
            return smooth;
        }
        #endregion

        #region Helper Function (Draw Pen Line)
        /// <summary>
        /// the line being drawn with the pen, as a see-through highlighter; once it is traced it is gone and the curve is what stays
        /// </summary>
        private void _DrawPenLine(DrawingContext dc)
        {
            if (this._penPoints == null)
            {
                return;
            }
            Pen pen = new Pen(new SolidColorBrush(Color.FromArgb(90, 255, 214, 0)), PenWidth / this._zoomFactor)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round,
            };
            StreamGeometry line = new StreamGeometry();
            using (StreamGeometryContext context = line.Open())
            {
                context.BeginFigure(this._penPoints[0], false, false);
                // a click without a move is a dot: a line of almost no length, drawn with round caps
                List<Point> rest = (this._penPoints.Count > 1) ? this._penPoints.Skip(1).ToList() : new List<Point> { this._penPoints[0] + new Vector(0.01, 0) };
                context.PolyLineTo(rest, true, true);
            }
            dc.DrawGeometry(null, pen, line);
        }
        #endregion

        #region Helper Function (Ring Point)
        /// <summary>
        /// position of an anchor or tip on the canvas
        /// </summary>
        private Point _RingPoint((double AzimuthDeg, double RadiusPx) ring)
        {
            (double x, double y) = this.CurveCalibration()!.ToImagePoint(ring.AzimuthDeg, ring.RadiusPx);
            return new Point(x + this._bgDrawX, y + this._bgDrawY);
        }
        #endregion

        #region Helper Function (Ring At)
        /// <summary>
        /// the anchor or tip closest to the position, if it is close enough to be grabbed
        /// </summary>
        private (double AzimuthDeg, double RadiusPx)? _RingAt(Point pos)
        {
            (double AzimuthDeg, double RadiusPx)? closest = null;
            double closestDistance = GrabDistance / this._zoomFactor;
            foreach ((double AzimuthDeg, double RadiusPx) ring in this.Anchors.Concat(this.AutoTips))
            {
                double distance = (this._RingPoint(ring) - pos).Length;
                if (distance <= closestDistance)
                {
                    closestDistance = distance;
                    closest = ring;
                }
            }
            return closest;
        }
        #endregion

        #region Helper Function (Draw Rings)
        /// <summary>
        /// small thin rings at the anchors or tips near the mouse; the dragged one is drawn at the mouse instead
        /// </summary>
        private void _DrawRings(DrawingContext dc, Pen pen, IReadOnlyList<(double AzimuthDeg, double RadiusPx)> rings)
        {
            foreach ((double AzimuthDeg, double RadiusPx) ring in rings)
            {
                Point point = this._RingPoint(ring);
                bool isDragged = this._isDragging && this._draggedRing == ring;
                if (!isDragged && (point - this._mousePoint).Length * this._zoomFactor <= ShowDistance)
                {
                    dc.DrawEllipse(null, pen, point, RingRadius / this._zoomFactor, RingRadius / this._zoomFactor);
                }
            }
        }
        #endregion

        #region Helper Function (Draw Sectors)
        /// <summary>
        /// thick orange arcs outside the diagram where the traced curve is doubtful, and the reason of the arc near the mouse
        /// </summary>
        private void _DrawSectors(DrawingContext dc, TraceCheck check)
        {
            const double ArcFraction = 1.04; // of the diagram radius

            Pen arcPen = this._ScreenPen(Brushes.OrangeRed, 4.0);
            string? message = null;
            foreach ((int fromDeg, int toDeg, string sectorMessage) in check.Sectors)
            {
                int length = (toDeg - fromDeg + 360) % 360;
                // half a degree more at both ends, so that a single degree is visible too
                Point previous = this._DiagramPoint(fromDeg - 0.5, ArcFraction);
                for (int i = 0; i <= length; i++)
                {
                    Point next = this._DiagramPoint(fromDeg + i + 0.5, ArcFraction);
                    dc.DrawLine(arcPen, previous, next);
                    if ((next - this._mousePoint).Length * this._zoomFactor <= 2 * GrabDistance)
                    {
                        message = sectorMessage;
                    }
                    previous = next;
                }
            }
            if (message == null)
            {
                return;
            }
            FormattedText text = this._ScreenText(message, 13, Brushes.Black);
            text.MaxTextWidth = 320 / this._zoomFactor;
            double margin = 4 / this._zoomFactor;
            // on the side of the mouse towards the diagram's center, so that it stays in the window
            Point center = this.DiagramCenter!.Value;
            double x = (this._mousePoint.X < center.X) ? 4 * margin : -4 * margin - text.Width;
            double y = (this._mousePoint.Y < center.Y) ? 4 * margin : -4 * margin - text.Height;
            Point corner = this._mousePoint + new Vector(x, y);
            dc.DrawRectangle(Brushes.White, null, new Rect(corner.X - margin, corner.Y - margin, text.Width + 2 * margin, text.Height + 2 * margin));
            dc.DrawText(text, corner);
        }
        #endregion

        #region Helper Function (Diagram Point)
        /// <summary>
        /// canvas position at an azimuth and a fraction of the diagram radius, turned with the detected grid, so it lies on the scan's spokes
        /// </summary>
        private Point _DiagramPoint(double azimuthDeg, double fraction)
        {
            Point center = this.DiagramCenter!.Value;
            double rotationDeg = this.DetectedGrid?.RotationDeg ?? 0.0;
            double rad = (azimuthDeg + rotationDeg - 90) * Math.PI / 180.0;
            double px = center.X + this.DiagramRadiusX * fraction * Math.Cos(rad);
            double py = center.Y + this.DiagramRadiusY * fraction * Math.Sin(rad);
            return new Point(px, py);
        }
        #endregion

        #region Helper Function (Screen Pen)
        /// <summary>
        /// a pen whose width is in screen pixels: the drawing is scaled by the zoom, the pen by its inverse
        /// </summary>
        private Pen _ScreenPen(Brush brush, double screenWidth)
        {
            return new Pen(brush, screenWidth / this._zoomFactor);
        }
        #endregion

        #region Helper Function (Draw Label)
        /// <summary>
        /// draws text centred on a point, on a light see-through pill, so it reads on white paper and on dark grid lines alike.
        /// returns the pill's bounds
        /// </summary>
        private Rect _DrawLabel(DrawingContext dc, FormattedText text, Point center)
        {
            double padding = 2 / this._zoomFactor;
            Rect pill = new Rect(center.X - text.Width / 2 - padding, center.Y - text.Height / 2, text.Width + 2 * padding, text.Height);
            dc.DrawRoundedRectangle(LabelBackground, null, pill, padding * 2, padding * 2);
            dc.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
            return pill;
        }
        #endregion

        #region Helper Function (Screen Text)
        /// <summary>
        /// text whose size is in screen pixels, like _ScreenPen
        /// </summary>
        private FormattedText _ScreenText(string text, double screenSize, Brush brush)
        {
            return new FormattedText(
                text,
                CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                new Typeface("Arial"),
                screenSize / this._zoomFactor,
                brush,
                VisualTreeHelper.GetDpi(this).PixelsPerDip
            );
        }
        #endregion

        #region Helper Function (Curve Points)
        /// <summary>
        /// the curve on the canvas, one point per degree; empty -> no curve
        /// </summary>
        private List<Point> _CurvePoints()
        {
            List<Point> points = new List<Point>();
            if (this._interpolatedMeasurements.Count < 2 || this.DiagramCenter == null)
            {
                return points;
            }
            foreach (int degree in this._interpolatedMeasurements.Keys.OrderBy(a => a))
            {
                points.Add(this._DiagramPoint(degree, this.DistanceFromDb(this._interpolatedMeasurements[degree])));
            }
            return points;
        }
        #endregion

        #region Helper Function (Is On Curve)
        /// <summary>
        /// is the drawn curve close enough to the position to be grabbed?
        /// </summary>
        private bool _IsOnCurve(Point pos)
        {
            List<Point> points = this._CurvePoints();
            for (int i = 0; i < points.Count; i++)
            {
                Point start = points[i];
                Vector line = points[(i + 1) % points.Count] - start;
                // closest point of the line piece
                double t = (line.LengthSquared > 0) ? Math.Clamp((pos - start) * line / line.LengthSquared, 0.0, 1.0) : 0.0;
                if ((start + t * line - pos).Length * this._zoomFactor <= GrabDistance)
                {
                    return true;
                }
            }
            return false;
        }
        #endregion

        #region Helper Function (Set Diagram Bounds)
        /// <summery>
        /// sets the diagram bounds with given start and end points
        /// </summery>
        public void SetDiagramBounds(Point start, Point end)
        {
            this._SaveState(); // save state
            this._startPoint = start;
            this._endPoint = end;
            this._UpdateMeasurements();
            InvalidateVisual();
        }
        #endregion

        #region Helper Function (Draw)
        /// <summary>
        /// draws the diagram 
        /// </summary>
        /// <param name="pos"></param>
        private void Draw(Point pos)
        {
            // check if start point is defined
            if (this._startPoint == null)
            {
                return;
            }
            // update the endpoint to the current position
            this._endPoint = pos;
            // update visuals
            this.InvalidateVisual();
        }
        #endregion

        #region Helper Function (Move)
        /// <summary>
        /// Moves the diagram
        /// </summary>
        /// <param name="pos"></param>
        private void Move(Point pos)
        {
            // check if diagram is defined or move start point exists
            if (this._moveStartPoint == null || this._startPoint == null || this._endPoint == null)
            {
                return;
            }
            // calculate distance in x and y
            double dx = pos.X - this._moveStartPoint.Value.X;
            double dy = pos.Y - this._moveStartPoint.Value.Y;

            // update start and end point of diagram
            this._startPoint = new Point(this._startPoint.Value.X + dx, this._startPoint.Value.Y + dy);
            this._endPoint = new Point(this._endPoint.Value.X + dx, this._endPoint.Value.Y + dy);
            // update the move start point
            this._moveStartPoint = pos;
            // update point measurements
            this._UpdateMeasurements();
            // update visuals
            this.InvalidateVisual();
        }
        #endregion

        #region Helper Function (Resize)
        /// <summary>
        /// handles resize
        /// </summary>
        /// <param name="pos"></param>
        private void Resize(Point pos)
        {
            // check if diagram is defined and resize direction exists
            if (this._startPoint == null || this._endPoint == null || string.IsNullOrEmpty(this._resizeDirection))
            {
                return;
            }
            // store current start and end points
            Point start = this._startPoint.Value;
            Point end = this._endPoint.Value;

            // update start or end point based on resize direction
            if (this._resizeDirection == "Left")
            {
                start = new Point(pos.X, start.Y); // left -> change x component of start point
            }
            else if (this._resizeDirection == "Right")
            {
                end = new Point(pos.X, end.Y); // right -> change x component of end point
            }
            else if (this._resizeDirection == "Top")
            {
                start = new Point(start.X, pos.Y); // top -> change y component of start point
            }
            else if (this._resizeDirection == "Bottom")
            {
                end = new Point(end.X, pos.Y); // bottom -> change y component of end point
            }
            //update start and end points
            this._startPoint = start;
            this._endPoint = end;
            // update point measurements
            this._UpdateMeasurements();
            // update visuals
            this.InvalidateVisual();
        }
        #endregion

        #region Helper Function (Delete Diagram)
        /// <summary>
        /// deletes the diagram
        /// </summary>
        public void DeleteDiagram()
        {
            this._SaveState(); // save state
            // reset all attributes of diagram
            this._isLocked = false;
            this._isDrawing = false;
            this._isMoving = false;
            this._isResizing = false;
            this._startPoint = null;
            this._endPoint = null;
            this._moveStartPoint = null;
            this._moveEndPoint = null;
            this.measurements.Clear();
            this._interpolatedMeasurements.Clear(); // else the old curve is drawn again on the next ellipse
            this.MeasurementsChanged?.Invoke();
            this._resizeDirection = "";
            // the detected grid belonged to the deleted ellipse -> a hand-drawn one uses the old extraction
            this._detectedRingsDb.Clear();
            this.SetDetectedCurve(null);
            // update visuals

            this.InvalidateVisual();
        }
        #endregion

        #region Helper Function (Delete Background Image)
        /// <summary>
        /// deletes the background image
        /// </summary>
        public void DeleteBackgroundImage()
        {
            // reset background image and rotation
            this._backgroundImage = null;
            this._backgroundRotation = 0.0;
            this._bgDrawX = 0.0;
            this._bgDrawY = 0.0;
            // the traced curve belonged to the image
            this.SetDetectedCurve(null);
            // update visuals
            InvalidateVisual();
        }
        #endregion

        #region Helper Function (Delete Measurments)
        /// <summary>
        /// deletes the measured points
        /// </summary>
        public void DeleteMeasurements()
        {
            this._SaveState(); // save state
            // reset measurements and anchors
            this.measurements.Clear();
            this._interpolatedMeasurements.Clear();
            this.MeasurementsChanged?.Invoke();
            this.Anchors = new List<(double AzimuthDeg, double RadiusPx)>();
            this.AutoTips = new List<(double AzimuthDeg, double RadiusPx)>();
            this.RejectedTipsDeg = new List<double>();
            this.DrawnRadii = new Dictionary<int, double>();
            this.Check = null;
            // update visuals
            InvalidateVisual();
        }
        #endregion

        #region Helper Function (Measure Point)
        /// <summary>
        /// measures the closest angle, db value and descrete position based on the given position
        /// </summary>
        /// <param name="pos"></param>
        /// <returns></returns>
        private (int closestAngle, double dbValue, Point point)? MeasurePoint(Point pos)
        {
            // check if diagram is defined
            if (this._startPoint == null || this._endPoint == null)
            {
                return null;
            }
            // define a rectangle using start and end points
            Rect rect = new Rect(this._startPoint.Value, this._endPoint.Value);
            // calculate center
            Point center = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);

            // normalized x and y components
            double x = (pos.X - center.X) / (rect.Width / 2);
            double y = (pos.Y - center.Y) / (rect.Height / 2);
            // normalized distance from center
            double distance = Math.Sqrt(x * x + y * y);

            // 1. calculate db value based on distance
            double dbValue = DbFromDistance(distance);

            // 2. compass angle of the position (0 = up, clockwise) about the detected grid, to the closest 5 degrees
            const int AngleStep = 5;
            double azimuthDeg = Math.Atan2(x, -y) * 180.0 / Math.PI - (this.DetectedGrid?.RotationDeg ?? 0.0);
            int closestAngle = NumericHelpers.Mod((int)Math.Round(azimuthDeg / AngleStep) * AngleStep, 360);

            // 3. calculate the descrete position based on closest angle and db value
            Point descPoint = this._DiagramPoint(closestAngle, DistanceFromDb(dbValue));

            return (closestAngle, dbValue, descPoint);
        }
        #endregion

        #region Helper Function (Update Measurments)
        private void _UpdateMeasurements()
        {
            // check if diagram is defined
            if (this._startPoint == null || this._endPoint == null)
            {
                return;
            }
            // define a new dictionary to store measurements
            Dictionary<int, (double, Point)> updatedMeasurements = new Dictionary<int, (double, Point)>();
            foreach (KeyValuePair<int, (double, Point)> entry in this.measurements)
            {
                // angle and db value stay the same
                int angle = entry.Key;
                double dbValue = entry.Value.Item1;
                // recalculate positions based on new diagram dimentions
                Point point = this._DiagramPoint(angle, DistanceFromDb(dbValue));

                updatedMeasurements[angle] = (dbValue, point);
            }
            // update measurements
            this.measurements = updatedMeasurements;
            // extract dB values from measurements and interpolate
            var rawDb = this.measurements.ToDictionary(kv => kv.Key, kv => kv.Value.Item1);
            this._interpolatedMeasurements = Interpolator.Interpolate(rawDb, this._interpolationMode, this.Setting);
        }
        #endregion

        #region Helper Function (Set Meaurments From Database)
        /// <summary>
        /// sets measurements based on a dictionary of angle and db values
        /// </summary>
        public bool SetMeasurements(Dictionary<int, double> angleDB)
        {
            if (this._startPoint == null || this._endPoint == null || angleDB == null)
            {
                return false;
            }
            this._SaveState();
            Dictionary<int, (double, Point)> newMeasurements = new Dictionary<int, (double, Point)>();
            foreach (KeyValuePair<int, double> kvp in angleDB)
            {
                double dbValue = kvp.Value;
                newMeasurements[kvp.Key] = (dbValue, new Point(0, 0));
            }
            this.measurements = newMeasurements;
            this.Check = null; // belonged to the old values
            this._UpdateMeasurements();
            this.MeasurementsChanged?.Invoke();
            this.InvalidateVisual();
            return true;
        }
        #endregion

        #region Helper Function (Show Whole Diagram)
        /// <summary>
        /// zooms out and centres the view when the ellipse does not fit in it (a scanned page, a page of a PDF), so that the whole
        /// diagram is seen with some room round it. a diagram that fits is left where it is
        /// </summary>
        public void ShowWholeDiagram()
        {
            const double ViewShare = 0.85; // of the view the diagram fills at most
            if (this.DiagramCenter is not Point centre || this.ActualWidth == 0 || this.ActualHeight == 0)
            {
                return;
            }

            // 1. the ellipse on the screen
            Rect onScreen = new Rect(
                (centre.X - this.DiagramRadiusX) * this._zoomFactor + this._origin.X,
                (centre.Y - this.DiagramRadiusY) * this._zoomFactor + this._origin.Y,
                2 * this.DiagramRadiusX * this._zoomFactor,
                2 * this.DiagramRadiusY * this._zoomFactor);
            if (new Rect(this.RenderSize).Contains(onScreen))
            {
                return;
            }

            // 2. smaller if it has to be, and in the middle
            double fitting = ViewShare * Math.Min(this.ActualWidth / (2 * this.DiagramRadiusX), this.ActualHeight / (2 * this.DiagramRadiusY));
            this._zoomFactor = Math.Clamp(Math.Min(this._zoomFactor, fitting), 0.1, 60.0);
            this._origin = new Point(this.ActualWidth / 2 - centre.X * this._zoomFactor, this.ActualHeight / 2 - centre.Y * this._zoomFactor);
            this.InvalidateVisual();
        }
        #endregion

        #region Helper Function (Show Saved Values)
        /// <summary>
        /// a saved antenna, which has no picture: a standard circle in the middle of the view, locked, with the saved values on it.
        /// for a new canvas: the values are what it starts with, so there is nothing to undo
        /// </summary>
        public void ShowSavedValues(Dictionary<int, double> angleDb, Size view)
        {
            const double CircleShare = 0.8; // diameter of the circle, of the smaller side of the view
            double radius = CircleShare * Math.Min(view.Width, view.Height) / 2;
            Point centre = new Point(view.Width / 2, view.Height / 2);
            this._startPoint = new Point(centre.X - radius, centre.Y - radius);
            this._endPoint = new Point(centre.X + radius, centre.Y + radius);
            this._isLocked = true;
            this.measurements = angleDb.ToDictionary(kv => kv.Key, kv => (kv.Value, new Point(0, 0)));
            this._UpdateMeasurements(); // puts the values on the circle
            this.MeasurementsChanged?.Invoke();
            this.InvalidateVisual();
        }
        #endregion
    }
}