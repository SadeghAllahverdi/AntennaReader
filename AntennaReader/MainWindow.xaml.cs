using AntennaReader;
using AntennaReader.Infrastructure;
using AntennaReader.Models;
using AntennaReader.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;


namespace AntennaReader
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        #region Attributes
        // NEW: Memory to track which algorithm the user ran last so the live-tuning knows what to recalculate
        private Func<DrawingCanvas, bool, Dictionary<int, double>>? _lastUsedAlgorithm = null;
        private string? _currentImagePath = null;
        #endregion

        #region Command Bindings
        public static RoutedUICommand OpenImageCommand = new RoutedUICommand();
        public static RoutedUICommand DeleteBackgroundImageFromCanvasCommand = new RoutedUICommand();

        public static RoutedUICommand SaveDBCommand = new RoutedUICommand();
        public static RoutedUICommand OpenDBCommand = new RoutedUICommand();

        public static RoutedUICommand LockDiagramCommand = new RoutedUICommand();

        public static RoutedUICommand AutoExtractCurveSPCommand = new RoutedUICommand();
        public static RoutedUICommand AutoExtractCurveSPDebugCommand = new RoutedUICommand();
        public static RoutedUICommand AutoExtractCurveFourierCommand = new RoutedUICommand();
        public static RoutedUICommand AutoExtractCurveFourierDebugCommand = new RoutedUICommand();

        public static RoutedUICommand LabelForMLCommand = new RoutedUICommand();

        public static RoutedUICommand ToggleScaleModeCommand = new RoutedUICommand();
        public static RoutedUICommand DeleteDiagramCommand = new RoutedUICommand();
        public static RoutedUICommand DeletePointsCommand = new RoutedUICommand();

        public static RoutedUICommand UndoCommand = new RoutedUICommand();
        public static RoutedUICommand RedoCommand = new RoutedUICommand();

        public static RoutedUICommand OpenSettingsCommand = new RoutedUICommand();
        public static RoutedUICommand OpenPreferencesCommand = new RoutedUICommand();
        #endregion

        #region Constructor
        public MainWindow()
        {
            InitializeComponent();

            CommandBindings.Add(new CommandBinding(OpenImageCommand, OpenImage_Click));
            CommandBindings.Add(new CommandBinding(DeleteBackgroundImageFromCanvasCommand, DeleteBackgroundImageFromCanvas_Click));

            CommandBindings.Add(new CommandBinding(SaveDBCommand, SaveDB_Click));
            CommandBindings.Add(new CommandBinding(OpenDBCommand, OpenDB_Click));

            CommandBindings.Add(new CommandBinding(LockDiagramCommand, LockDiagram_Click));

            CommandBindings.Add(new CommandBinding(AutoExtractCurveSPCommand, AutoExtractCurveSP_Click));
            CommandBindings.Add(new CommandBinding(AutoExtractCurveSPDebugCommand, AutoExtractCurveSPDebug_Click));
            CommandBindings.Add(new CommandBinding(AutoExtractCurveFourierCommand, AutoExtractCurveFourier_Click));
            CommandBindings.Add(new CommandBinding(AutoExtractCurveFourierDebugCommand, AutoExtractCurveFourierDebug_Click));

            CommandBindings.Add(new CommandBinding(LabelForMLCommand, LabelForML_Click));

            CommandBindings.Add(new CommandBinding(ToggleScaleModeCommand, ToggleScaleMode_Click));
            CommandBindings.Add(new CommandBinding(DeleteDiagramCommand, DeleteDiagram_Click));
            CommandBindings.Add(new CommandBinding(DeletePointsCommand, DeletePoints_Click));

            CommandBindings.Add(new CommandBinding(UndoCommand, Undo_Click));
            CommandBindings.Add(new CommandBinding(RedoCommand, Redo_Click));

            CommandBindings.Add(new CommandBinding(OpenSettingsCommand, OpenSettings_Click));
            CommandBindings.Add(new CommandBinding(OpenPreferencesCommand, OpenPreferences_Click));

            scalePanel.Applied += ScalePanel_Applied;
            scalePanel.IsVisibleChanged += ScalePanel_IsVisibleChanged;
            drawingCanvas.CurveEdited += DrawingCanvas_CurveEdited;
        }
        #endregion

        #region Click -> Open Image
        /// <summary>
        /// opens the image folder
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void OpenImage_Click(object sender, RoutedEventArgs e)
        {
            Directory.CreateDirectory(AppPaths.ImageFolder);
            OpenFileDialog openFileDialog = new OpenFileDialog
            {
                Filter = "Image Files (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg",
                InitialDirectory = AppPaths.ImageFolder,
                Title = "Select an Image to Load as Background of the canvas"
            };

            if (openFileDialog.ShowDialog() == true)
            {
                string filePath = openFileDialog.FileName;
                try
                {
                    // a new image starts a new diagram: nothing of the previous image (ellipse, points, rotation, position, lock) carries over
                    drawingCanvas.DeleteBackgroundImage();
                    drawingCanvas.DeleteDiagram();
                    SetLocked(false);
                    _lastUsedAlgorithm = null;
                    drawingCanvas.SetBackgroundImage(filePath);
                    _currentImagePath = filePath;
                    RunGridDetection();
                }
                catch (Exception ex)
                {
                    _currentImagePath = null;
                    MessageBox.Show(
                        messageBoxText: $"Failed to load image: {ex.Message}",
                        caption: "Error",
                        button: MessageBoxButton.OK,
                        icon: MessageBoxImage.Error
                        );
                }
            }
        }
        #endregion

        #region Helper Function -> Run Grid Detection
        /// <summary>
        /// finds the polar grid of the new background image, puts the ellipse on its outermost ring and opens the scale panel.
        /// the user can still zoom, move or resize the ellipse while reading the ring numbers.
        /// </summary>
        private async void RunGridDetection()
        {
            BitmapImage detectedImage = drawingCanvas.BackgroundImage!;
            scalePanel.Visibility = Visibility.Collapsed;
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                // a few seconds on a 300 DPI page -> off the UI thread
                GridCalibration calibration;
                using (OpenCvSharp.Mat image = ImageProcessingPipeline.ReadBackgroundImage(drawingCanvas))
                {
                    calibration = await Task.Run(() => GridDetectionService.DetectGrid(image));
                }
                // another image was opened meanwhile -> its own detection places the ellipse
                if (drawingCanvas.BackgroundImage != detectedImage)
                {
                    return;
                }
                if (!calibration.Found)
                {
                    MessageBox.Show(
                        messageBoxText: "No polar grid found. Draw the ellipse by hand as before.",
                        caption: "Grid Detection",
                        button: MessageBoxButton.OK,
                        icon: MessageBoxImage.Information);
                    return;
                }
                // ellipse on the outer ring: image pixels + where the canvas draws the image (set by its render during the detection)
                double centreX = calibration.CentreX + drawingCanvas.BackgroundDrawX;
                double centreY = calibration.CentreY + drawingCanvas.BackgroundDrawY;
                double radiusX = calibration.RingRadiiX[0];
                double radiusY = calibration.RingRadiiY[0];
                drawingCanvas.SetDiagramBounds(new Point(centreX - radiusX, centreY - radiusY), new Point(centreX + radiusX, centreY + radiusY));

                // the user reads the ring numbers (and picks the curve) in the panel; Apply -> ScalePanel_Applied, Close -> the manual workflow
                scalePanel.Open(calibration, () => GridWithUserEllipse(calibration));
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    messageBoxText: $"Grid detection failed: {ex.Message}\nDraw the ellipse by hand as before.",
                    caption: "Grid Detection Error",
                    button: MessageBoxButton.OK,
                    icon: MessageBoxImage.Error);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }
        #endregion

        #region Helper Function -> Scale Panel Applied
        /// <summary>
        /// the user accepted the scale (and the curve) in the scale panel
        /// </summary>
        private void ScalePanel_Applied()
        {
            GridCalibration? calibration = scalePanel.Calibration;
            if (calibration != null && scalePanel.Scale != null)
            {
                ApplyDetectedScale(calibration, scalePanel.Scale, scalePanel.CurveStrokeIndex);
            }
        }
        #endregion

        #region Helper Function -> Scale Panel Is Visible Changed
        /// <summary>
        /// while the scale panel is open the canvas marks the two rings it asks about
        /// </summary>
        private void ScalePanel_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            drawingCanvas.ScaleGrid = scalePanel.IsVisible ? scalePanel.CurrentGrid : null;
            drawingCanvas.InvalidateVisual();
        }
        #endregion

        #region Helper Function -> Grid With User Ellipse
        /// <summary>
        /// the detected grid with the ellipse as the user left it: moved or resized, it is the outermost ring (the user's correction wins)
        /// </summary>
        private GridCalibration GridWithUserEllipse(GridCalibration detected)
        {
            if (drawingCanvas.DiagramCenter is not Point centre)
            {
                return detected;
            }
            return detected.WithOuterEllipse(centre.X - drawingCanvas.BackgroundDrawX, centre.Y - drawingCanvas.BackgroundDrawY,
                                             drawingCanvas.DiagramRadiusX, drawingCanvas.DiagramRadiusY);
        }
        #endregion

        #region Helper Function -> Apply Detected Scale
        /// <summary>
        /// confirmed scale -> ellipse on the 0 dB radius (outside the outermost ring when the 0 dB ring was cut off),
        /// canvas setting, detected rings labelled with their dB values, grid and curve kept for the tracer (Ctrl+H), diagram locked
        /// </summary>
        private void ApplyDetectedScale(GridCalibration calibration, RadialScale scale, int curveStrokeIndex)
        {
            // 1. ellipse about its current centre (the user may have moved it while reading the numbers): vertical radius = the scale's
            //    outer radius, horizontal radius with the x/y aspect of the rings
            Point centre = drawingCanvas.DiagramCenter ?? new Point(calibration.CentreX + drawingCanvas.BackgroundDrawX, calibration.CentreY + drawingCanvas.BackgroundDrawY);
            double radiusY = scale.ROuter;
            double radiusX = radiusY * calibration.RingRadiiX[0] / calibration.RingRadiiY[0];
            drawingCanvas.SetDiagramBounds(new Point(centre.X - radiusX, centre.Y - radiusY), new Point(centre.X + radiusX, centre.Y + radiusY));

            // 2. setting: log -> 0 dB at the ellipse, down to MaxDb so that deep traced values are not clipped;
            //    equal-distance -> OuterDb at the ellipse, linear to the dB value at the centre
            DrawingCanvasSetting setting = drawingCanvas.Setting.Clone();
            setting.IsLogScale = scale.Law == ScaleLaw.Field;
            if (setting.IsLogScale)
            {
                setting.lowerBound = 0.0;
                setting.upperBound = RadialScale.MaxDb;
            }
            else
            {
                setting.lowerBound = scale.OuterDb;
                setting.upperBound = scale.DbFromRadius(0.0);
            }
            drawingCanvas.ApplySetting(setting);

            // 3. detected rings labelled in dB -> the user sees at once whether they sit on the printed rings
            drawingCanvas.SetDetectedRings(calibration.RingRadiiY.Select(r => scale.DbFromRadius(r)).ToList());

            // 4. grid and chosen curve for the tracer (Ctrl+H)
            drawingCanvas.SetDetectedCurve(calibration, curveStrokeIndex);
            SetLocked(true);
        }
        #endregion

        #region Click -> Delete Image From Canvas
        /// <summary>
        /// if there is a background image, it deletes it from the canvas.
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void DeleteBackgroundImageFromCanvas_Click(object sender, RoutedEventArgs e)
        {
            // if no BG image, return
            if (!drawingCanvas.HasBackgroundImage)
            {
                return;
            }
            // otherwise
            MessageBoxResult result = MessageBox.Show(
                messageBoxText: "Are you sure you want to remove the background image from the canvas? This action cannot be undone.",
                caption: "Confirm Deletion",
                button: MessageBoxButton.YesNo,
                icon: MessageBoxImage.Question,
                defaultResult: MessageBoxResult.No);
            if (result == MessageBoxResult.Yes)
            {
                scalePanel.Visibility = Visibility.Collapsed;
                drawingCanvas.DeleteBackgroundImage();
            }
        }
        #endregion

        #region Click -> Open Image Folders
        /// <summary>
        /// Opens the application's Image folder in Windows Explorer.
        /// </summary>
        private void OpenImageFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.ImageFolder);
                System.Diagnostics.Process.Start("explorer.exe", AppPaths.ImageFolder);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not open image folder: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        #endregion

        #region Click -> Open Debug Folder
        /// <summary>
        /// Opens the application's OpenCV Debug folder in Windows Explorer.
        /// </summary>
        private void OpenDebugFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.DebugFolder);
                System.Diagnostics.Process.Start("explorer.exe", AppPaths.DebugFolder);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not open debug folder: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        #endregion

        #region Click -> Open Export Folder
        /// <summary>
        /// Opens the application's Extract/Export data folder in Windows Explorer.
        /// </summary>
        private void OpenExportFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.ExportFolder);
                System.Diagnostics.Process.Start("explorer.exe", AppPaths.ExportFolder);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not open export folder: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        #endregion

        #region Click -> Open Database
        /// <summary>
        /// opens the database browser window.
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void OpenDB_Click(object sender, RoutedEventArgs e)
        {
            DatabaseBrowser dbBrowser = new DatabaseBrowser();
            dbBrowser.Owner = this;
            dbBrowser.Show();
        }
        #endregion

        #region Click -> Save to Database
        /// <summary>
        /// opens dialog window to save the current diagram to the database.
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void SaveDB_Click(object sender, RoutedEventArgs e)
        {
            // check if user has meaured at least 2 points
            if (drawingCanvas.measurements.Count < 2)
            {
                MessageBox.Show(
                    messageBoxText: "Please measure at least 2 points before saving.",
                    caption: "Incomplete Measurement",
                    button: MessageBoxButton.OK,
                    icon: MessageBoxImage.Exclamation);
                return;
            }

            // ask if the traced curve is probably wrong
            if (drawingCanvas.Check != null && drawingCanvas.Check.Blockers.Count > 0)
            {
                MessageBoxResult answer = MessageBox.Show(
                    messageBoxText: "The curve may be wrong:\n\n" + string.Join("\n\n", drawingCanvas.Check.Blockers) + "\n\nSave it anyway?",
                    caption: "Doubtful Curve",
                    button: MessageBoxButton.YesNo,
                    icon: MessageBoxImage.Warning,
                    defaultResult: MessageBoxResult.No);
                if (answer != MessageBoxResult.Yes) return;
            }

            SaveDialog dlg = new SaveDialog();
            bool? result = dlg.ShowDialog();
            if (result != true) return;

            string antennaName = dlg.antennaName;
            string owner = dlg.owner;
            string state = dlg.state;
            string city = dlg.city;

            try
            {
                // raw db values that user has measured (angle, db)
                Dictionary<int, double> rawDb = drawingCanvas.measurements
                    .ToDictionary(kv => kv.Key, kv => kv.Value.Item1);

                // interpolated values based on raw db and current interpolation mode
                Dictionary<int, double> interpolatedValues =
                    Interpolator.Interpolate(rawDb, drawingCanvas.InterpolationMode, drawingCanvas.Setting);

                using (AppDbContext db = new AppDbContext())
                {
                    // check if diagram already exists
                    AntennaDiagram? oldDiagram = db.AntennaDiagrams
                        .Include(d => d.Measurements)
                        .Include(d => d.InterpolatedMeasurements)
                        .FirstOrDefault(d => d.AntennaName.ToLower() == antennaName.ToLower());
                    // overwite if it exists
                    if (oldDiagram != null)
                    {
                        oldDiagram.AntennaOwner = owner ?? string.Empty;
                        oldDiagram.State = state ?? string.Empty;
                        oldDiagram.City = city ?? string.Empty;
                        oldDiagram.CreateDate = DateTime.Now;

                        db.AntennaMeasurements.RemoveRange(oldDiagram.Measurements);
                        db.AntennaInterpolatedMeasurements.RemoveRange(oldDiagram.InterpolatedMeasurements);
                        oldDiagram.Measurements.Clear();
                        oldDiagram.InterpolatedMeasurements.Clear();

                        foreach (KeyValuePair<int, (double, Point)> kvp in drawingCanvas.measurements)
                        {
                            oldDiagram.Measurements.Add(new AntennaMeasurement
                            {
                                Angle = kvp.Key,
                                DbValue = kvp.Value.Item1
                            });
                        }

                        foreach (KeyValuePair<int, double> kvp in interpolatedValues)
                        {
                            oldDiagram.InterpolatedMeasurements.Add(new AntennaInterpolatedMeasurement
                            {
                                Angle = kvp.Key,
                                DbValue = kvp.Value
                            });
                        }

                        db.SaveChanges();

                        MessageBox.Show($"Antenna {antennaName} was overwritten in the database.",
                            "Success", MessageBoxButton.OK, MessageBoxImage.Information);
                        return;
                    }
                    // create new diagram if it doesn't exist
                    AntennaDiagram newDiagram = new AntennaDiagram
                    {
                        AntennaName = antennaName,
                        AntennaOwner = owner ?? string.Empty,
                        State = state ?? string.Empty,
                        City = city ?? string.Empty,
                        CreateDate = DateTime.Now
                    };

                    foreach (KeyValuePair<int, (double, Point)> kvp in drawingCanvas.measurements)
                    {
                        newDiagram.Measurements.Add(new AntennaMeasurement
                        {
                            Angle = kvp.Key,
                            DbValue = kvp.Value.Item1
                        });
                    }

                    foreach (KeyValuePair<int, double> kvp in interpolatedValues)
                    {
                        newDiagram.InterpolatedMeasurements.Add(new AntennaInterpolatedMeasurement
                        {
                            Angle = kvp.Key,
                            DbValue = kvp.Value
                        });
                    }

                    db.AntennaDiagrams.Add(newDiagram);
                    db.SaveChanges();
                }

                MessageBox.Show($"Antenna {antennaName} has been saved to the database.",
                    "Success", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error saving to database: {ex.Message}",
                    "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        #endregion

        #region Helper Function -> Import From Database
        /// <summary>
        /// imports measurements from a given diagram into the drawing canvas
        /// </summary>
        public void ImportDiagramById(int id)
        {
            using (AppDbContext db = new AppDbContext())
            {   // check if diagram exists
                AntennaDiagram? diagram = db.AntennaDiagrams
                    .Include(d => d.Measurements)
                    .Include(d => d.InterpolatedMeasurements)
                    .FirstOrDefault(d => d.Id == id);
                // something has gon terribly wrong if this shows up :(
                if (diagram == null)
                {
                    MessageBox.Show(
                        messageBoxText: "Something went wrong. the chosen diagram is not found in database!",
                        caption: "Error",
                        button: MessageBoxButton.OK,
                        icon: MessageBoxImage.Error);
                    return;
                }

                Dictionary<int, double> measurements = new();
                foreach (AntennaMeasurement m in diagram.Measurements)
                {
                    measurements[m.Angle] = m.DbValue;
                }
                // and its even worse with this one!
                if (!drawingCanvas.SetMeasurements(measurements))
                {
                    MessageBox.Show(
                        messageBoxText: "Error importing measurements from database.",
                        caption: "Error",
                        button: MessageBoxButton.OK,
                        icon: MessageBoxImage.Error);
                    return;
                }

                AntennaNameText.Text = $"loaded: {diagram.AntennaName}";
            }
        }
        #endregion

        #region Click -> Delete Diagram
        /// <summary>
        /// calls DeleteDiagram()
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void DeleteDiagram_Click(object sender, RoutedEventArgs e)
        {
            if (!drawingCanvas.HasDiagram)
            {
                return;
            }
            drawingCanvas.DeleteDiagram();
            LockStatusText.Foreground = Brushes.Green;
            LockStatusText.Text = "Unlocked";

            // Clear algorithm memory if diagram is wiped
            _lastUsedAlgorithm = null;
        }
        #endregion

        #region Click -> Lock Diagram
        private void LockDiagram_Click(object sender, RoutedEventArgs e)
        {
            if (!drawingCanvas.HasDiagram)
            {
                return;
            }
            SetLocked(!drawingCanvas.IsLocked);
        }
        #endregion

        #region Helper Function -> Set Locked
        /// <summary>
        /// locks or unlocks the diagram and updates the lock button and the status text
        /// </summary>
        private void SetLocked(bool locked)
        {
            drawingCanvas.IsLocked = locked;
            drawingCanvas.Focus();
            LockButton.Header = locked ? "Unlock (Ctrl + L)" : "Lock (Ctrl + L)";
            LockStatusText.Foreground = locked ? Brushes.DarkRed : Brushes.Green;
            LockStatusText.Text = locked ? "Locked" : "Unlocked";
        }
        #endregion

        #region Click -> Auto Extract Curves (SP & Fourier)
        private void AutoExtractCurveSP_Click(object sender, RoutedEventArgs e)
        {
            ExtractCurveSP(false);
        }

        private void AutoExtractCurveSPDebug_Click(object sender, RoutedEventArgs e)
        {
            ExtractCurveSP(true);
        }
        private void AutoExtractCurveFourier_Click(object sender, RoutedEventArgs e)
        {
            PerformCurveExtraction(DiagramDetectionServiceFA.ExtractCurve, false);
        }

        private void AutoExtractCurveFourierDebug_Click(object sender, RoutedEventArgs e)
        {
            PerformCurveExtraction(DiagramDetectionServiceFA.ExtractCurve, true);
        }
        #endregion

        #region Helper Function -> Extract Curve SP
        /// <summary>
        /// Ctrl+H: on a locked detected grid the curve tracer through the anchors, else the shortest path
        /// </summary>
        private void ExtractCurveSP(bool isDebug)
        {
            if (drawingCanvas.CurveCalibration() != null && drawingCanvas.IsLocked)
            {
                TraceDetectedCurve(drawingCanvas.Anchors, drawingCanvas.RejectedTipsDeg, isDebug);
                return;
            }
            PerformCurveExtraction(DiagramDetectionServiceDP.ExtractCurve, isDebug);
        }
        #endregion

        #region Helper Function -> Drawing Canvas Curve Edited
        /// <summary>
        /// the user dragged, added or removed a ring of the traced curve: traced again with the new anchors and rejected tips
        /// </summary>
        private void DrawingCanvas_CurveEdited(IReadOnlyList<(double AzimuthDeg, double RadiusPx)> anchors, IReadOnlyList<double> rejectedTipsDeg)
        {
            TraceDetectedCurve(anchors, rejectedTipsDeg, false);
        }
        #endregion

        #region Helper Function -> Trace Detected Curve
        /// <summary>
        /// traces the chosen curve of the detected grid through the anchors, not through the rejected tips. the canvas is read here on the UI thread; the cost
        /// map (made once per image, curve and ellipse centre, then kept on the canvas) and the path are computed off it; the 360 values
        /// and the enforced anchors are set here again, as one undo state
        /// </summary>
        private async void TraceDetectedCurve(IReadOnlyList<(double AzimuthDeg, double RadiusPx)> anchors, IReadOnlyList<double> rejectedTipsDeg, bool isDebug)
        {
            // 1. inputs: the grid about the ellipse's current centre, and the kept cost map unless it was made about another centre
            IReadOnlyList<(double AzimuthDeg, double RadiusPx)> anchorsBefore = drawingCanvas.Anchors;
            GridCalibration calibration = drawingCanvas.CurveCalibration()!;
            int curveStrokeIndex = drawingCanvas.CurveStrokeIndex;
            TracePreparation? kept = drawingCanvas.CurvePreparation;
            if (kept != null && (kept.Calibration.CentreX != calibration.CentreX || kept.Calibration.CentreY != calibration.CentreY))
            {
                kept = null;
            }

            Mouse.OverrideCursor = Cursors.Wait;
            drawingCanvas.IsHitTestVisible = false; // no further anchor until this one is traced
            try
            {
                // 2. off the UI thread: the cost map if none is kept (up to a few seconds), then the path; the image only when needed
                using OpenCvSharp.Mat? image = (kept == null || isDebug) ? ImageProcessingPipeline.ReadBackgroundImage(drawingCanvas) : null;
                TracePreparation preparation = kept ?? await Task.Run(() => CurveTracerService.PrepareTrace(image!, calibration, curveStrokeIndex));
                TraceResult trace = await Task.Run(() => CurveTracerService.TraceCurve(preparation, anchors, rejectedTipsDeg));
                TraceCheck check = await Task.Run(() => TraceCheckService.CheckTrace(preparation, trace));
                if (isDebug)
                {
                    DiagramDetectionServiceDP.WriteTracedCurve(image!, calibration, trace);
                }

                // 3. an undo, a deletion, another image or another curve meanwhile replaced the canvas's anchors -> the result is stale
                if (!ReferenceEquals(drawingCanvas.Anchors, anchorsBefore))
                {
                    return;
                }

                // 4. radius -> dB through the canvas scale, radius 1.0 = the ellipse's vertical radius (ApplyDetectedScale put it on 0 dB)
                Dictionary<int, double> measurements = new Dictionary<int, double>();
                for (int degree = 0; degree < 360; degree++)
                {
                    measurements[degree] = drawingCanvas.DbFromDistance(trace.RadiiPerDegree[degree] / drawingCanvas.DiagramRadiusY);
                }
                List<(double AzimuthDeg, double RadiusPx)> autoTips = trace.Tips.Where(tip => tip.Source == TipSource.Auto).Select(tip => (tip.AzimuthDeg, tip.RadiusPx)).ToList();
                drawingCanvas.SetTracedCurve(measurements, trace.Anchors, autoTips, rejectedTipsDeg, check, preparation);
                _lastUsedAlgorithm = null; // live tuning would replace the traced curve with the old algorithm's
                if (isDebug)
                {
                    MessageBox.Show(
                        messageBoxText: "Debug images successfully dumped to your debug folder!",
                        caption: "Debug Mode",
                        button: MessageBoxButton.OK,
                        icon: MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    messageBoxText: $"Error tracing curve: {ex.Message}",
                    caption: "Trace Error",
                    button: MessageBoxButton.OK,
                    icon: MessageBoxImage.Error);
            }
            finally
            {
                drawingCanvas.IsHitTestVisible = true;
                Mouse.OverrideCursor = null;
            }
        }
        #endregion

        #region Helper Function -> Perform Curve Extraction (SP or Fourier)
        /// <summary>
        /// Calls the Service to automatically extract the antenna curve
        /// from the locked bounding box using the IP+MBTA algorithm.
        /// </summary>
        private void PerformCurveExtraction(Func<DrawingCanvas, bool, Dictionary<int, double>> extractionAlgorithm, bool isDebug)
        {
            // check if diagram has bg image
            if (!drawingCanvas.HasBackgroundImage)
            {
                MessageBox.Show(
                    messageBoxText: "Please load a background image first.",
                    caption: "Missing Image",
                    button: MessageBoxButton.OK,
                    icon: MessageBoxImage.Warning);
                return;
            }

            // check if diagram is drawn and is locked
            if (!drawingCanvas.HasDiagram || !drawingCanvas.IsLocked)
            {
                MessageBox.Show(
                    messageBoxText: "Please draw a bounding rectangle around the diagram and Lock it (Ctrl+L) before extracting.",
                    caption: "Diagram Not Locked",
                    button: MessageBoxButton.OK,
                    icon: MessageBoxImage.Information);
                return;
            }

            // call service to extract 
            try
            {
                Dictionary<int, double> extractedData = extractionAlgorithm(drawingCanvas, isDebug);

                if (extractedData != null && extractedData.Count > 0)
                {
                    drawingCanvas.SetMeasurements(extractedData);

                    // NEW: Remember this algorithm so the Settings live-tuning knows what to run!
                    _lastUsedAlgorithm = extractionAlgorithm;

                    if (isDebug)
                    {
                        MessageBox.Show("Debug images successfully dumped to your debug folder!",
                                        "Debug Mode", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                }
                else
                {
                    MessageBox.Show(
                        messageBoxText: "Could not extract a valid curve. Try adjusting the bounding box.",
                        caption: "Extraction Failed",
                        button: MessageBoxButton.OK,
                        icon: MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    messageBoxText: $"Error extracting curve: {ex.Message}",
                    caption: "Extraction Error",
                    button: MessageBoxButton.OK,
                    icon: MessageBoxImage.Error);
            }
        }
        #endregion

        #region Click -> Delete Points
        private void DeletePoints_Click(object sender, RoutedEventArgs e)
        {
            if (!drawingCanvas.HasDiagram)
            {
                return;
            }
            drawingCanvas.DeleteMeasurements();
            _lastUsedAlgorithm = null; // Clear memory if user trashes the points
        }
        #endregion

        #region Click -> Interpolation Mode
        /// <summary>
        /// sets the interpolation mode that drawing canvas applies to the measured points
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void InterpMode_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem item &&
                Enum.TryParse<InterpolationMode>(item.Tag?.ToString(), out var mode))
            {
                drawingCanvas.InterpolationMode = mode;
            }
        }
        #endregion

        #region Click -> Toggle Scale Mode (between log and equal-distance)
        /// <summary>
        /// quick shortcut to flip the canvas between log and equal-distance scale modes
        /// </summary>
        private void ToggleScaleMode_Click(object sender, RoutedEventArgs e)
        {
            // clone the current setting
            DrawingCanvasSetting newSetting = drawingCanvas.Setting.Clone();

            // apply new scale mode to it
            newSetting.IsLogScale = !newSetting.IsLogScale;
            // force lower bound of logarithmic scal to 0 db.
            if (newSetting.IsLogScale) newSetting.lowerBound = 0.0;
            drawingCanvas.ApplySetting(newSetting);
            drawingCanvas.Focus();
        }
        #endregion

        #region Click -> Open Settings
        /// <summary>
        /// opens drawing canvas setting window
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void OpenSettings_Click(object sender, RoutedEventArgs e)
        {
            // save the current setting so we can revert
            DrawingCanvasSetting settingBeforeOpen = drawingCanvas.Setting.Clone();
            // create settings window
            SettingsWindow settingsWindow = new SettingsWindow(drawingCanvas.Setting);
            settingsWindow.Owner = this;
            // set up listen to trigger and apply updates
            settingsWindow.SettingChanged += (setting) => SettingsWindow_LiveTuningUpdate(settingsWindow, setting);
            bool? result = settingsWindow.ShowDialog();

            // If user clicked cancel, revert everything
            if (result != true)
            {
                RevertCanvasSettings(settingBeforeOpen);
            }
            drawingCanvas.Focus();
        }
        #endregion

        #region Helper Function -> Live Tuning Update from Settings Window
        private void SettingsWindow_LiveTuningUpdate(SettingsWindow window, DrawingCanvasSetting newSetting)
        {
            // update drawing canvas visuals first
            drawingCanvas.ApplySetting(newSetting.Clone());

            // Only run the fourier and DP algorithms if it's completely safe
            bool isReadyForMath = drawingCanvas.HasBackgroundImage && drawingCanvas.HasDiagram && drawingCanvas.IsLocked;

            if (isReadyForMath && _lastUsedAlgorithm != null)
            {
                try
                {
                    Dictionary<int, double> extractedData = _lastUsedAlgorithm(drawingCanvas, false);
                    if (extractedData != null && extractedData.Count > 0)
                    {
                        drawingCanvas.SetMeasurements(extractedData);
                        window.HideInlineError(); // Math worked, hide the warning!
                    }
                }
                catch
                {
                    window.ShowInlineError(); // Math failed, turn on the orange warning!
                }
            }
        }
        #endregion

        #region Helper Function -> Revert Canvas Settings
        private void RevertCanvasSettings(DrawingCanvasSetting originalSetting)
        {
            // Put the old rings back
            drawingCanvas.ApplySetting(originalSetting);

            // Put the old curve back if we can
            bool isReadyForMath = drawingCanvas.HasBackgroundImage && drawingCanvas.HasDiagram && drawingCanvas.IsLocked;
            if (isReadyForMath && _lastUsedAlgorithm != null)
            {
                try
                {
                    drawingCanvas.SetMeasurements(_lastUsedAlgorithm(drawingCanvas, false));
                }
                catch { }
            }
        }
        #endregion

        #region Click -> Open Preferences
        /// <summary>
        /// opens prefrences window
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void OpenPreferences_Click(object sender, RoutedEventArgs e)
        {
            Prefrences preferencesWindow = new Prefrences();
            preferencesWindow.Owner = this;
            preferencesWindow.ShowDialog();
        }
        #endregion

        #region Helper Function -> Load Preference
        /// <summary>
        /// loads a preference from the database by id and applies it to the canvas
        /// </summary>
        public void LoadPreference(int id)
        {
            using (AppDbContext db = new AppDbContext())
            {
                DrawingCanvasSetting? preference = db.DrawingCanvasSettings.FirstOrDefault(p => p.Id == id);

                if (preference == null)
                {
                    MessageBox.Show(
                        messageBoxText: "Something went wrong. The chosen preference was not found in the database!",
                        caption: "Error",
                        button: MessageBoxButton.OK,
                        icon: MessageBoxImage.Error);
                    return;
                }

                drawingCanvas.ApplySetting(preference);
                drawingCanvas.Focus();
            }
        }
        #endregion

        #region Click -> Undo
        private void Undo_Click(object sender, RoutedEventArgs e)
        {
            if (drawingCanvas.UndoStack.Count > 0)
            {
                drawingCanvas.Undo();
            }
            else
            {
                MessageBox.Show("Nothing to undo!", "Empty Undo Stack", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        #endregion

        #region Click -> Redo
        private void Redo_Click(object sender, RoutedEventArgs e)
        {
            if (drawingCanvas.RedoStack.Count > 0)
            {
                drawingCanvas.Redo();
            }
            else
            {
                MessageBox.Show("Nothing to Redo!", "Empty Redo Stack", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        #endregion

        #region Click Label for ML
        private void LabelForML_Click(object sender, RoutedEventArgs e)
        {
            // check if bg image has been loaded or if the path to the current image still exists.
            if (string.IsNullOrEmpty(_currentImagePath) || !System.IO.File.Exists(_currentImagePath))
            {
                MessageBox.Show(
                    messageBoxText: "No image Loaded",
                    caption: "Label Failure",
                    button: MessageBoxButton.OK,
                    icon: MessageBoxImage.Warning);
                return;
            }
            if (!drawingCanvas.HasBackgroundImage || !drawingCanvas.HasDiagram)
            {
                MessageBox.Show(
                    messageBoxText: "Need a loaded image and a drawn rectangle.",
                    caption: "Label Failure",
                    button: MessageBoxButton.OK,
                    icon: MessageBoxImage.Warning);
                return;
            }

            if (Math.Abs(drawingCanvas.BackgroundRotation) > 0.1)
            {
                MessageBox.Show(
                    messageBoxText: "Reset background rotation to 0° before labeling.",
                    caption: "Label Failure",
                    button: MessageBoxButton.OK,
                    icon: MessageBoxImage.Warning);
                return;
            }
            // ask user to type a name
            string defaultName = System.IO.Path.GetFileNameWithoutExtension(_currentImagePath);
            try
            {
                // image pixel coords
                double imgCenterX = drawingCanvas.DiagramCenter!.Value.X - drawingCanvas.BackgroundDrawX;
                double imgCenterY = drawingCanvas.DiagramCenter!.Value.Y - drawingCanvas.BackgroundDrawY;
                int imgWidth = drawingCanvas.BackgroundImage!.PixelWidth;
                int imgHeight = drawingCanvas.BackgroundImage.PixelHeight;
                // paths
                string extension = System.IO.Path.GetExtension(_currentImagePath);
                string targetLabelPath = System.IO.Path.Combine(AppPaths.MLFolder, defaultName + ".json");
                // build label
                var label = new
                {
                    image_file = defaultName + extension,
                    image_width = imgWidth,
                    image_height = imgHeight,
                    center_x_rel = imgCenterX / imgWidth,
                    center_y_rel = imgCenterY / imgHeight,
                    radius_x_rel = drawingCanvas.DiagramRadiusX / imgWidth,
                    radius_y_rel = drawingCanvas.DiagramRadiusY / imgHeight
                };
                // copy image
                // write json
                string json = System.Text.Json.JsonSerializer.Serialize(label,
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                System.IO.File.WriteAllText(targetLabelPath, json);

                MessageBox.Show(
                    messageBoxText:$"Dimentions of '{defaultName}' have been saved to ML folder.", 
                    caption: "Labeled",
                    button: MessageBoxButton.OK, 
                    icon: MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    messageBoxText:$"Label export failed: {ex.Message}", 
                    caption: "Error",
                    button: MessageBoxButton.OK, 
                    icon: MessageBoxImage.Error);
            }
        }
        #endregion

    }
}