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
        private TracingMethod _tracingMethod = TracingMethod.DetectedGrid;
        private TrayPicture _picture;                 // the picture on show: one of the tray, or a blank one before any image is opened
        internal DrawingCanvas drawingCanvas => this._picture.Canvas; // the canvas of the picture on show
        private Task _detectionQueue = Task.CompletedTask; // grid detections of opened pictures, one after the other
        private string _lastOwner = string.Empty;     // owner, state and city of the last save, offered again in the next
        private string _lastState = string.Empty;
        private string _lastCity = string.Empty;
        private bool _isOverlayHidden = false;        // the user hid the diagram lines with the eye button or the menu
        private bool _isSpaceHeld = false;            // the lines are hidden while Space is held
        private enum TracingMethod { DetectedGrid, ShortestPath, Fourier } // Ctrl+H: the curve tracer, or one of the old methods
        #endregion

        #region Command Bindings
        public static RoutedUICommand OpenImageCommand = new RoutedUICommand();
        public static RoutedUICommand RemovePictureCommand = new RoutedUICommand();

        public static RoutedUICommand SaveDBCommand = new RoutedUICommand();
        public static RoutedUICommand OpenDBCommand = new RoutedUICommand();

        public static RoutedUICommand ApplyOrEditCommand = new RoutedUICommand();

        public static RoutedUICommand TraceCurveCommand = new RoutedUICommand();
        public static RoutedUICommand TraceCurveDebugCommand = new RoutedUICommand();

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
            CommandBindings.Add(new CommandBinding(RemovePictureCommand, RemovePicture_Click));

            CommandBindings.Add(new CommandBinding(SaveDBCommand, SaveDB_Click));
            CommandBindings.Add(new CommandBinding(OpenDBCommand, OpenDB_Click));

            CommandBindings.Add(new CommandBinding(ApplyOrEditCommand, ApplyOrEdit_Click));

            CommandBindings.Add(new CommandBinding(TraceCurveCommand, TraceCurve_Click));
            CommandBindings.Add(new CommandBinding(TraceCurveDebugCommand, TraceCurveDebug_Click));

            CommandBindings.Add(new CommandBinding(ToggleScaleModeCommand, ToggleScaleMode_Click));
            CommandBindings.Add(new CommandBinding(DeleteDiagramCommand, DeleteDiagram_Click));
            CommandBindings.Add(new CommandBinding(DeletePointsCommand, DeletePoints_Click));

            CommandBindings.Add(new CommandBinding(UndoCommand, Undo_Click));
            CommandBindings.Add(new CommandBinding(RedoCommand, Redo_Click));

            CommandBindings.Add(new CommandBinding(OpenSettingsCommand, OpenSettings_Click));
            CommandBindings.Add(new CommandBinding(OpenPreferencesCommand, OpenPreferences_Click));

            scalePanel.ReadyChanged += ShowLockState;
            Tray.PictureChosen += ShowPicture;
            Tray.RemoveRequested += RemovePicture;
            Tray.AddRequested += () => OpenImage_Click(this, new RoutedEventArgs());
            Tray.SaveAllRequested += () => SavePictures(Tray.Pictures.ToList());
            this.PreviewKeyDown += MainWindow_PreviewKeyDown;
            this.PreviewKeyUp += MainWindow_PreviewKeyUp;
            this._picture = NewPicture(string.Empty, new DrawingCanvasSetting());
            ShowPicture(this._picture);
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
                Title = "Select pictures of antenna diagrams",
                Multiselect = true
            };
            if (openFileDialog.ShowDialog() == true)
            {
                OpenPictures(openFileDialog.FileNames);
            }
        }
        #endregion

        #region Drop -> Pictures
        /// <summary>
        /// images dropped on the window open like Open does
        /// </summary>
        private void MainWindow_Drop(object sender, DragEventArgs e)
        {
            string[] extensions = { ".png", ".jpg", ".jpeg" };
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                OpenPictures(files.Where(file => extensions.Contains(System.IO.Path.GetExtension(file).ToLowerInvariant())));
            }
        }
        #endregion

        #region Helper Function -> Open Pictures
        /// <summary>
        /// every image becomes a picture of the tray with its own canvas; the first one is shown, the grids are detected one after
        /// the other while the user works
        /// </summary>
        private void OpenPictures(IEnumerable<string> filePaths)
        {
            // 1. no more than the tray holds: each picture keeps its full image and, once traced, its cost map in memory
            const int MaxPictures = 20;
            List<string> notes = new List<string>();
            List<string> toOpen = filePaths.ToList();
            int room = MaxPictures - Tray.Pictures.Count;
            if (toOpen.Count > room)
            {
                notes.Add($"The tray holds {MaxPictures} pictures, {toOpen.Count - room} not opened. Save and remove some first.");
                toOpen = toOpen.Take(room).ToList();
            }

            // 2. the pictures; an image that cannot be read is named in the note
            List<TrayPicture> opened = new List<TrayPicture>();
            List<string> failed = new List<string>();
            foreach (string filePath in toOpen)
            {
                try
                {
                    TrayPicture picture = NewPicture(filePath, drawingCanvas.Setting.Clone());
                    Tray.Pictures.Add(picture);
                    opened.Add(picture);
                }
                catch (Exception)
                {
                    failed.Add(System.IO.Path.GetFileName(filePath));
                }
            }
            if (failed.Count > 0)
            {
                notes.Add($"Could not open: {string.Join(", ", failed)}");
            }
            if (notes.Count > 0)
            {
                Note.Show(string.Join("\n", notes), isWarning: true);
            }
            if (opened.Count == 0)
            {
                return;
            }

            // 3. all detected in turn, the first one on show
            foreach (TrayPicture picture in opened)
            {
                QueueDetection(picture);
            }
            Tray.Visibility = Visibility.Visible;
            ShowPicture(opened[0]);
        }
        #endregion

        #region Helper Function -> New Picture
        /// <summary>
        /// a picture with its own canvas, hidden until shown; an empty file path gives the blank picture
        /// </summary>
        private TrayPicture NewPicture(string filePath, DrawingCanvasSetting setting)
        {
            DrawingCanvas canvas = new DrawingCanvas { Background = Brushes.DimGray, ClipToBounds = true, Visibility = Visibility.Hidden };
            canvas.ApplySetting(setting);
            TrayPicture picture = new TrayPicture(canvas, filePath);
            if (filePath.Length > 0)
            {
                canvas.SetBackgroundImage(filePath);
            }
            canvas.CurveEdited += DrawingCanvas_CurveEdited;
            canvas.CheckChanged += () => PictureChanged(picture);
            CanvasHost.Children.Add(canvas);
            return picture;
        }
        #endregion

        #region Helper Function -> Show Picture
        /// <summary>
        /// puts a picture on show: its canvas visible, its ring numbers in the toolbar, its name in the name box. what was typed for
        /// the picture before stays with it; the blank picture is dropped once a picture of the tray is shown
        /// </summary>
        private void ShowPicture(TrayPicture picture)
        {
            if (picture == this._picture && picture.Canvas.Visibility == Visibility.Visible)
            {
                return;
            }
            // 1. the picture on show keeps what was typed for it
            TrayPicture previous = this._picture;
            if (scalePanel.IsOpen)
            {
                previous.OuterRing = scalePanel.OuterText;
                previous.NextRing = scalePanel.NextText;
                previous.CurveStrokeIndex = scalePanel.ChosenCurve;
            }
            previous.Canvas.Visibility = Visibility.Hidden;
            if (previous != picture && !Tray.Pictures.Contains(previous))
            {
                CanvasHost.Children.Remove(previous.Canvas);
            }

            // 2. the new one
            this._picture = picture;
            picture.Canvas.Visibility = Visibility.Visible;
            _lastUsedAlgorithm = null;
            NameBox.Text = picture.Name;
            if (picture.DetectedGrid != null)
            {
                OpenScalePanel(picture);
            }
            else
            {
                scalePanel.Close();
            }
            Tray.Select(Tray.Pictures.Contains(picture) ? picture : null);
            ShowLockState();
            ShowOverlay();
            ShowSaveWarning();
            picture.Canvas.Focus();
            if (picture.Canvas.HasBackgroundImage && !picture.IsDetecting && picture.DetectedGrid == null && !picture.Canvas.HasDiagram)
            {
                Note.Show("No polar grid found. Draw the ellipse round the diagram by hand.", isWarning: true);
            }
        }
        #endregion

        #region Helper Function -> Open Scale Panel
        /// <summary>
        /// the ring boxes for the picture's detected grid, with what was typed and picked for it
        /// </summary>
        private void OpenScalePanel(TrayPicture picture)
        {
            scalePanel.Open(picture.DetectedGrid!, () => GridWithUserEllipse(picture), picture.OuterRing, picture.NextRing, picture.CurveStrokeIndex);
        }
        #endregion

        #region Helper Function -> Close Scale Panel
        /// <summary>
        /// no detected grid for the picture on show any more: a hand-drawn diagram follows, or the grid is detected again
        /// </summary>
        private void CloseScalePanel()
        {
            this._picture.DetectedGrid = null;
            scalePanel.Close();
        }
        #endregion

        #region Helper Function -> Picture Changed
        /// <summary>
        /// a new trace, an undo or other values: the picture needs saving again, its sign and the save warning follow
        /// </summary>
        private void PictureChanged(TrayPicture picture)
        {
            picture.IsSaved = false;
            picture.RefreshStatus();
            if (picture == this._picture)
            {
                ShowSaveWarning();
            }
        }
        #endregion

        #region Text Changed -> Name Box
        /// <summary>
        /// the typed antenna name belongs to the picture on show; only characters safe in the database and in file names are kept
        /// </summary>
        private void NameBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (AntennaNameService.HasDropped(NameBox.Text))
            {
                Note.Show("Names keep only letters, digits, _ and -.", isWarning: true);
            }
            if (AntennaNameService.CleanBox(NameBox))
            {
                return; // the cleaned text comes back here
            }
            if (NameBox.Text != this._picture.Name)
            {
                this._picture.Name = NameBox.Text;
                this._picture.IsSaved = false; // saved under the old name
                this._picture.RefreshStatus();
            }
        }
        #endregion

        #region Click -> Remove Picture
        private void RemovePicture_Click(object sender, RoutedEventArgs e)
        {
            if (Tray.Pictures.Contains(this._picture))
            {
                RemovePicture(this._picture);
            }
        }
        #endregion

        #region Helper Function -> Remove Picture
        /// <summary>
        /// takes a picture out of the tray (a traced one that is not saved is asked about); the next one is shown, the blank
        /// picture after the last
        /// </summary>
        private void RemovePicture(TrayPicture picture)
        {
            if (picture.Status == PictureStatus.Traced || picture.Status == PictureStatus.Doubtful)
            {
                bool confirmed = AppDialog.Ask(
                    owner: this,
                    caption: "Remove Picture",
                    message: $"{picture.Label} has a traced curve that is not saved. Remove it from the tray anyway?",
                    confirmText: "Remove",
                    isDanger: true);
                if (!confirmed)
                {
                    return;
                }
            }
            int index = Tray.Pictures.IndexOf(picture);
            Tray.Pictures.Remove(picture);
            if (picture == this._picture)
            {
                TrayPicture next = (Tray.Pictures.Count > 0)
                    ? Tray.Pictures[Math.Min(index, Tray.Pictures.Count - 1)]
                    : NewPicture(string.Empty, drawingCanvas.Setting.Clone());
                ShowPicture(next);
            }
            CanvasHost.Children.Remove(picture.Canvas);
            Tray.Visibility = (Tray.Pictures.Count > 0) ? Visibility.Visible : Visibility.Collapsed;
        }
        #endregion

        #region Click -> Detect
        /// <summary>
        /// detects the grid of the background image again: the diagram starts anew
        /// </summary>
        private void Detect_Click(object sender, RoutedEventArgs e)
        {
            if (!drawingCanvas.HasBackgroundImage)
            {
                return;
            }
            drawingCanvas.DeleteDiagram();
            SetLocked(false);
            _lastUsedAlgorithm = null;
            CloseScalePanel();
            QueueDetection(this._picture);
        }
        #endregion

        #region Helper Function -> Queue Detection
        /// <summary>
        /// detects the picture's grid after the detections already waiting, so that several pictures do not share the processor
        /// </summary>
        private void QueueDetection(TrayPicture picture)
        {
            picture.IsDetecting = true;
            picture.RefreshStatus();
            this._detectionQueue = DetectAfter(this._detectionQueue, picture);
        }

        private async Task DetectAfter(Task before, TrayPicture picture)
        {
            await before;
            await RunGridDetection(picture);
        }
        #endregion

        #region Helper Function -> Run Grid Detection
        /// <summary>
        /// finds the polar grid of the picture's image and puts the ellipse on its outermost ring; on show, the ring boxes open in
        /// the toolbar. the user can still zoom, move or resize the ellipse while reading the ring numbers.
        /// </summary>
        private async Task RunGridDetection(TrayPicture picture)
        {
            DrawingCanvas canvas = picture.Canvas;
            BitmapImage? detectedImage = canvas.BackgroundImage;
            canvas.Cursor = Cursors.Wait;
            try
            {
                // 1. removed from the tray while it waited -> nothing to do
                if (detectedImage == null || !Tray.Pictures.Contains(picture))
                {
                    return;
                }

                // 2. a few seconds on a 300 DPI page -> off the UI thread
                GridCalibration calibration;
                using (OpenCvSharp.Mat image = ImageProcessingPipeline.ReadBackgroundImage(canvas))
                {
                    calibration = await Task.Run(() => GridDetectionService.DetectGrid(image));
                }
                if (!Tray.Pictures.Contains(picture) || !calibration.Found)
                {
                    return;
                }

                // 3. ellipse on the outer ring: image pixels + where the canvas draws the image (set by its first render)
                double centreX = calibration.CentreX + canvas.BackgroundDrawX;
                double centreY = calibration.CentreY + canvas.BackgroundDrawY;
                double radiusX = calibration.RingRadiiX[0];
                double radiusY = calibration.RingRadiiY[0];
                canvas.SetDiagramBounds(new Point(centreX - radiusX, centreY - radiusY), new Point(centreX + radiusX, centreY + radiusY));

                // 4. the user types the ring numbers (and picks the curve) in the toolbar, then Apply
                picture.DetectedGrid = calibration;
                picture.OuterRing = string.Empty;
                picture.NextRing = string.Empty;
                picture.CurveStrokeIndex = null;
            }
            catch (Exception ex)
            {
                AppDialog.Tell(this, AppDialog.Kind.Error, "Grid Detection Failed", $"Grid detection failed on {picture.Label}: {ex.Message}\nDraw the ellipse by hand as before.");
            }
            finally
            {
                canvas.Cursor = null;
                picture.IsDetecting = false;
                picture.RefreshStatus();
                if (picture == this._picture)
                {
                    ShowDetection(picture);
                }
            }
        }
        #endregion

        #region Helper Function -> Show Detection
        /// <summary>
        /// the result of the detection of the picture on show: the ring boxes, or a note that the ellipse is drawn by hand
        /// </summary>
        private void ShowDetection(TrayPicture picture)
        {
            if (picture.DetectedGrid != null)
            {
                OpenScalePanel(picture);
                ShowLockState();
            }
            else if (picture.Canvas.HasBackgroundImage && !picture.Canvas.HasDiagram)
            {
                Note.Show("No polar grid found. Draw the ellipse round the diagram by hand.", isWarning: true);
            }
        }
        #endregion

        #region Helper Function -> Grid With User Ellipse
        /// <summary>
        /// the detected grid with the ellipse as the user left it: moved or resized, it is the outermost ring (the user's correction wins)
        /// </summary>
        private GridCalibration GridWithUserEllipse(TrayPicture picture)
        {
            GridCalibration detected = picture.DetectedGrid!;
            DrawingCanvas canvas = picture.Canvas;
            if (canvas.DiagramCenter is not Point centre)
            {
                return detected;
            }
            return detected.WithOuterEllipse(centre.X - canvas.BackgroundDrawX, centre.Y - canvas.BackgroundDrawY,
                                             canvas.DiagramRadiusX, canvas.DiagramRadiusY);
        }
        #endregion

        #region Helper Function -> Apply Detected Scale
        /// <summary>
        /// confirmed scale -> ellipse on the 0 dB radius (outside the outermost ring when the 0 dB ring was cut off),
        /// canvas setting, detected rings labelled with their dB values, grid and curve kept for the tracer, diagram locked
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

            // 4. grid and chosen curve for the tracer
            drawingCanvas.SetDetectedCurve(calibration, curveStrokeIndex);
            _picture.AppliedGrid = calibration;
            SetLocked(true);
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
                AppDialog.Tell(this, AppDialog.Kind.Error, "Folder Not Opened", $"Could not open image folder: {ex.Message}");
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
                AppDialog.Tell(this, AppDialog.Kind.Error, "Folder Not Opened", $"Could not open debug folder: {ex.Message}");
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
                AppDialog.Tell(this, AppDialog.Kind.Error, "Folder Not Opened", $"Could not open export folder: {ex.Message}");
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
        /// saves the picture on show to the database
        /// </summary>
        private void SaveDB_Click(object sender, RoutedEventArgs e)
        {
            if (drawingCanvas.measurements.Count < 2)
            {
                Note.Show("Measure at least 2 points before saving.", isWarning: true);
                return;
            }
            if (this._picture.IsSaved)
            {
                Note.Show($"Antenna {this._picture.Name} is already saved.");
                return;
            }
            SavePictures(new List<TrayPicture> { this._picture });
        }
        #endregion

        #region Click -> Save All
        private void SaveAll_Click(object sender, RoutedEventArgs e)
        {
            SavePictures(Tray.Pictures.ToList());
        }
        #endregion

        #region Helper Function -> Save Pictures
        /// <summary>
        /// saves the traced pictures that are not saved yet. unnamed ones get one reminder and stay in the tray, doubtful curves are
        /// asked about, owner, state and city are asked once, and a taken name gets a free one offered (name-2) or replaces the saved antenna
        /// </summary>
        private void SavePictures(List<TrayPicture> pictures)
        {
            // 1. traced and not saved yet
            List<TrayPicture> toSave = pictures.Where(picture => picture.Canvas.measurements.Count >= 2 && !picture.IsSaved).ToList();
            if (toSave.Count == 0)
            {
                Note.Show("No traced picture waits to be saved.");
                return;
            }

            // 2. the unnamed ones: one reminder; they stay in the tray
            List<TrayPicture> unnamed = toSave.Where(picture => !picture.IsNamed).ToList();
            if (unnamed.Count > 0)
            {
                string labels = string.Join(", ", unnamed.Select(picture => picture.Label));
                bool saveOthers = unnamed.Count < toSave.Count && AppDialog.Ask(
                    owner: this,
                    caption: "Pictures Without Name",
                    message: $"You forgot to name {unnamed.Count} picture(s): {labels}.\n\nSave the other {toSave.Count - unnamed.Count} now? The unnamed ones stay in the tray.",
                    confirmText: "Save the Others");
                if (!saveOthers)
                {
                    ShowPicture(unnamed[0]);
                    Note.Show((unnamed.Count == 1) ? "Type the antenna name next to Save first." : $"You forgot to name {unnamed.Count} pictures: {labels}.", isWarning: true);
                    NameBox.Focus();
                    return;
                }
                toSave = toSave.Except(unnamed).ToList();
            }

            // 3. curves that may be wrong
            List<TrayPicture> doubtful = toSave.Where(picture => picture.Status == PictureStatus.Doubtful).ToList();
            if (doubtful.Count > 0)
            {
                string reasons = string.Join("\n\n", doubtful.Select(picture => $"{picture.Name}:\n" + string.Join("\n", picture.Canvas.Check!.Blockers)));
                bool saveAnyway = AppDialog.Ask(
                    owner: this,
                    caption: "Doubtful Curve",
                    message: "The curve may be wrong:\n\n" + reasons + "\n\nSave anyway?",
                    confirmText: "Save Anyway");
                if (!saveAnyway) return;
            }

            // 4. owner, state and city, once for all
            SaveDialog dialog = new SaveDialog(toSave.Count, _lastOwner, _lastState, _lastCity) { Owner = this };
            if (dialog.ShowDialog() != true) return;
            _lastOwner = dialog.owner;
            _lastState = dialog.state;
            _lastCity = dialog.city;

            // 5. each under its name, a free one, or in place of the saved antenna
            try
            {
                List<string> taken = AntennaNameService.NamesInDatabase();
                List<string> saved = new List<string>();
                bool isReplaced = false;
                foreach (TrayPicture picture in toSave)
                {
                    string? name = ChooseName(picture, taken);
                    if (name == null)
                    {
                        continue;
                    }
                    Dictionary<int, double> measured = picture.Canvas.measurements.ToDictionary(kv => kv.Key, kv => kv.Value.Item1);
                    Dictionary<int, double> interpolated = Interpolator.Interpolate(measured, picture.Canvas.InterpolationMode, picture.Canvas.Setting);
                    isReplaced = DiagramStoreService.Save(name, dialog.owner, dialog.state, dialog.city, measured, interpolated);
                    picture.IsSaved = true;
                    picture.RefreshStatus();
                    taken.Add(name);
                    saved.Add(name);
                }
                if (saved.Count == 1)
                {
                    Note.Show(isReplaced ? $"Antenna {saved[0]} was replaced in the database." : $"Antenna {saved[0]} has been saved to the database.");
                }
                else if (saved.Count > 1)
                {
                    Note.Show($"{saved.Count} antennas saved: {string.Join(", ", saved)}.");
                }
            }
            catch (Exception ex)
            {
                AppDialog.Tell(this, AppDialog.Kind.Error, "Saving Failed", $"Error saving to database: {ex.Message}");
            }
        }
        #endregion

        #region Helper Function -> Choose Name
        /// <summary>
        /// the picture's name; when it is taken, a free one (name-2, name-3, ...) is offered as Windows does, or the saved antenna is
        /// replaced. null -> the user skipped this picture
        /// </summary>
        private string? ChooseName(TrayPicture picture, List<string> taken)
        {
            if (!taken.Contains(picture.Name, StringComparer.OrdinalIgnoreCase))
            {
                return picture.Name;
            }
            string free = AntennaNameService.FreeName(picture.Name, taken);
            int answer = AppDialog.Choose(
                owner: this,
                caption: "Name Taken",
                message: $"An antenna named {picture.Name} is already in the database.",
                firstText: $"Save as {free}",
                secondText: "Replace It");
            if (answer == 0)
            {
                picture.Name = free;
                if (picture == this._picture)
                {
                    NameBox.Text = free;
                }
            }
            return (answer == -1) ? null : picture.Name;
        }
        #endregion

        #region Closing -> Unsaved Pictures
        /// <summary>
        /// the last reminder: traced pictures that are not saved (and how many of them have no name)
        /// </summary>
        private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            List<TrayPicture> unsaved = Tray.Pictures.Where(p => p.Status == PictureStatus.Traced || p.Status == PictureStatus.Doubtful).ToList();
            if (unsaved.Count == 0)
            {
                return;
            }
            int unnamed = unsaved.Count(p => !p.IsNamed);
            string withoutName = (unnamed > 0) ? $", {unnamed} of them without a name" : string.Empty;
            e.Cancel = !AppDialog.Ask(
                owner: this,
                caption: "Unsaved Pictures",
                message: $"{unsaved.Count} traced picture(s) are not saved yet{withoutName}. Close anyway?",
                confirmText: "Close",
                isDanger: true);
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
                    AppDialog.Tell(this, AppDialog.Kind.Error, "Import Failed", "Something went wrong. the chosen diagram is not found in database!");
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
                    AppDialog.Tell(this, AppDialog.Kind.Error, "Import Failed", "Error importing measurements from database.");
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
            CloseScalePanel(); // a hand-drawn diagram follows
            SetLocked(false);

            // Clear algorithm memory if diagram is wiped
            _lastUsedAlgorithm = null;
        }
        #endregion

        #region Click -> Apply Or Edit
        /// <summary>
        /// unlocked: locks the diagram, with the typed scale and the chosen curve when a grid was detected, and traces the curve.
        /// locked: unlocks it, so that the ellipse can be moved again
        /// </summary>
        private void ApplyOrEdit_Click(object sender, RoutedEventArgs e)
        {
            // 1. nothing to apply; locked -> unlock
            if (!drawingCanvas.HasDiagram)
            {
                return;
            }
            if (drawingCanvas.IsLocked)
            {
                Unlock();
                return;
            }

            // 2. lock, with the detected scale if there is one, and trace
            if (scalePanel.IsOpen)
            {
                scalePanel.CheckRingLabels(); // the user may have moved the ellipse after typing
                if (!scalePanel.IsReady)
                {
                    return;
                }
                ApplyDetectedScale(scalePanel.Calibration!, scalePanel.Scale!, scalePanel.CurveStrokeIndex);
            }
            else
            {
                SetLocked(true);
            }
            TraceCurve(false);
        }
        #endregion

        #region Helper Function -> Unlock
        /// <summary>
        /// unlocks the diagram; after a detected scale the ellipse goes back onto the outermost detected ring (Apply may have moved
        /// it out to the 0 dB radius), so that the next Apply reads the same rings
        /// </summary>
        private void Unlock()
        {
            if (_picture.AppliedGrid != null && drawingCanvas.DiagramCenter is Point centre)
            {
                double radiusX = _picture.AppliedGrid.RingRadiiX[0];
                double radiusY = _picture.AppliedGrid.RingRadiiY[0];
                drawingCanvas.SetDiagramBounds(new Point(centre.X - radiusX, centre.Y - radiusY), new Point(centre.X + radiusX, centre.Y + radiusY));
            }
            SetLocked(false);
        }
        #endregion

        #region Helper Function -> Set Locked
        /// <summary>
        /// locks or unlocks the diagram and shows it in the toolbar
        /// </summary>
        private void SetLocked(bool locked)
        {
            drawingCanvas.IsLocked = locked;
            if (!locked)
            {
                _picture.AppliedGrid = null;
            }
            drawingCanvas.Focus();
            ShowLockState();
        }
        #endregion

        #region Helper Function -> Show Lock State
        /// <summary>
        /// the Apply button and menu item as Apply (unlocked) or Edit (locked); Apply needs the ring numbers and the curve when a grid
        /// was detected. while unlocked the canvas marks the two rings whose numbers are asked
        /// </summary>
        private void ShowLockState()
        {
            bool locked = drawingCanvas.IsLocked;
            ApplyIcon.Data = (Geometry)FindResource(locked ? "IconEdit" : "IconApply");
            ApplyButton.ToolTip = locked
                ? "Edit (Ctrl + L): unlock the diagram to move or resize it"
                : "Apply (Ctrl + L): lock the diagram and trace the curve";
            ApplyMenuItem.Header = locked ? "Edit Diagram (Ctrl + L)" : "Apply (Ctrl + L)";
            ApplyButton.IsEnabled = locked || !scalePanel.IsOpen || scalePanel.IsReady;
            drawingCanvas.ScaleGrid = (scalePanel.IsOpen && !locked) ? scalePanel.CurrentGrid : null;
            drawingCanvas.InvalidateVisual();
        }
        #endregion

        #region Click -> Trace Curve
        private void TraceCurve_Click(object sender, RoutedEventArgs e)
        {
            TraceCurve(false);
        }

        private void TraceCurveDebug_Click(object sender, RoutedEventArgs e)
        {
            TraceCurve(true);
        }
        #endregion

        #region Click -> Tracing Method
        /// <summary>
        /// the method Apply and Ctrl+H use: the curve tracer or one of the old methods
        /// </summary>
        private void TracingMethod_Click(object sender, RoutedEventArgs e)
        {
            MenuItem chosen = (MenuItem)sender;
            _tracingMethod = Enum.Parse<TracingMethod>((string)chosen.Tag);
            foreach (MenuItem item in TracingMethodMenu.Items.OfType<MenuItem>())
            {
                item.IsChecked = item == chosen;
            }
        }
        #endregion

        #region Helper Function -> Trace Curve
        /// <summary>
        /// traces the curve with the chosen method; the curve tracer needs a locked detected grid, without one the shortest path runs
        /// </summary>
        private void TraceCurve(bool isDebug)
        {
            if (_tracingMethod == TracingMethod.Fourier)
            {
                PerformCurveExtraction(DiagramDetectionServiceFA.ExtractCurve, isDebug);
                return;
            }
            if (_tracingMethod == TracingMethod.DetectedGrid && drawingCanvas.CurveCalibration() != null && drawingCanvas.IsLocked)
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
            // 1. inputs: the grid about the ellipse's current centre, and the kept cost map unless it was made about another centre;
            //    the canvas of the picture on show now, so the result lands there even if another picture is shown meanwhile
            DrawingCanvas canvas = drawingCanvas;
            IReadOnlyList<(double AzimuthDeg, double RadiusPx)> anchorsBefore = canvas.Anchors;
            GridCalibration calibration = canvas.CurveCalibration()!;
            int curveStrokeIndex = canvas.CurveStrokeIndex;
            TracePreparation? kept = canvas.CurvePreparation;
            if (kept != null && (kept.Calibration.CentreX != calibration.CentreX || kept.Calibration.CentreY != calibration.CentreY))
            {
                kept = null;
            }

            Mouse.OverrideCursor = Cursors.Wait;
            canvas.IsHitTestVisible = false; // no further anchor until this one is traced
            try
            {
                // 2. off the UI thread: the cost map if none is kept (up to a few seconds), then the path; the image only when needed
                using OpenCvSharp.Mat? image = (kept == null || isDebug) ? ImageProcessingPipeline.ReadBackgroundImage(canvas) : null;
                TracePreparation preparation = kept ?? await Task.Run(() => CurveTracerService.PrepareTrace(image!, calibration, curveStrokeIndex));
                TraceResult trace = await Task.Run(() => CurveTracerService.TraceCurve(preparation, anchors, rejectedTipsDeg));
                TraceCheck check = await Task.Run(() => TraceCheckService.CheckTrace(preparation, trace));
                if (isDebug)
                {
                    DiagramDetectionServiceDP.WriteTracedCurve(image!, calibration, trace);
                }

                // 3. an undo, a deletion, another image or another curve meanwhile replaced the canvas's anchors -> the result is stale
                if (!ReferenceEquals(canvas.Anchors, anchorsBefore))
                {
                    return;
                }

                // 4. radius -> dB through the canvas scale, radius 1.0 = the ellipse's vertical radius (ApplyDetectedScale put it on 0 dB)
                Dictionary<int, double> measurements = new Dictionary<int, double>();
                for (int degree = 0; degree < 360; degree++)
                {
                    measurements[degree] = canvas.DbFromDistance(trace.RadiiPerDegree[degree] / canvas.DiagramRadiusY);
                }
                List<(double AzimuthDeg, double RadiusPx)> autoTips = trace.Tips.Where(tip => tip.Source == TipSource.Auto).Select(tip => (tip.AzimuthDeg, tip.RadiusPx)).ToList();
                canvas.SetTracedCurve(measurements, trace.Anchors, autoTips, rejectedTipsDeg, check, preparation);
                _lastUsedAlgorithm = null; // live tuning would replace the traced curve with the old algorithm's
                if (isDebug)
                {
                    Note.Show("Debug pictures saved to the debug folder.");
                }
            }
            catch (Exception ex)
            {
                AppDialog.Tell(this, AppDialog.Kind.Error, "Trace Failed", $"Error tracing curve: {ex.Message}");
            }
            finally
            {
                canvas.IsHitTestVisible = true;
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
                Note.Show("Open an image first.", isWarning: true);
                return;
            }

            // check if diagram is drawn and is locked
            if (!drawingCanvas.HasDiagram || !drawingCanvas.IsLocked)
            {
                Note.Show("Draw the ellipse round the diagram and Apply it (Ctrl + L) first.", isWarning: true);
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
                        Note.Show("Debug pictures saved to the debug folder.");
                    }
                }
                else
                {
                    Note.Show("Could not extract a valid curve. Try adjusting the ellipse.", isWarning: true);
                }
            }
            catch (Exception ex)
            {
                AppDialog.Tell(this, AppDialog.Kind.Error, "Extraction Failed", $"Error extracting curve: {ex.Message}");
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
                    AppDialog.Tell(this, AppDialog.Kind.Error, "Preference Not Found", "Something went wrong. The chosen preference was not found in the database!");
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
                ShowLockState();
            }
        }
        #endregion

        #region Click -> Redo
        private void Redo_Click(object sender, RoutedEventArgs e)
        {
            if (drawingCanvas.RedoStack.Count > 0)
            {
                drawingCanvas.Redo();
                ShowLockState();
            }
        }
        #endregion

        #region Click -> Overlay
        /// <summary>
        /// hides or shows the diagram lines, so that the plot underneath can be seen
        /// </summary>
        private void Overlay_Click(object sender, RoutedEventArgs e)
        {
            _isOverlayHidden = !_isOverlayHidden;
            ShowOverlay();
        }
        #endregion

        #region Key Down/Up -> Space
        /// <summary>
        /// the diagram lines are hidden while Space is held, except while typing
        /// </summary>
        private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Space && !(Keyboard.FocusedElement is TextBox))
            {
                _isSpaceHeld = true;
                ShowOverlay();
                e.Handled = true;
            }
        }

        private void MainWindow_PreviewKeyUp(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Space && _isSpaceHeld)
            {
                _isSpaceHeld = false;
                ShowOverlay();
                e.Handled = true;
            }
        }
        #endregion

        #region Helper Function -> Show Overlay
        /// <summary>
        /// the canvas, the eye button and the menu item after the overlay was hidden or shown
        /// </summary>
        private void ShowOverlay()
        {
            drawingCanvas.IsOverlayHidden = _isOverlayHidden || _isSpaceHeld;
            OverlayIcon.Data = (Geometry)FindResource(_isOverlayHidden ? "IconHide" : "IconShow");
            ((Button)OverlayIcon.Parent).ToolTip = _isOverlayHidden ? "Show the diagram lines" : "Hide the diagram lines (or hold Space)";
            OverlayMenuItem.IsChecked = _isOverlayHidden;
        }
        #endregion

        #region Helper Function -> Show Save Warning
        /// <summary>
        /// a warning sign next to Save while the check of the traced curve has blockers; hovering it tells them
        /// </summary>
        private void ShowSaveWarning()
        {
            TraceCheck? check = drawingCanvas.Check;
            bool isDoubtful = check != null && check.Blockers.Count > 0;
            SaveWarning.Visibility = isDoubtful ? Visibility.Visible : Visibility.Collapsed;
            SaveWarning.ToolTip = isDoubtful ? "The curve may be wrong:\n\n" + string.Join("\n\n", check!.Blockers) : null;
        }
        #endregion
    }
}