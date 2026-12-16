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
        private TrayPicture _picture;                 // the picture on show: one of the tray, or a blank one before any image is opened
        internal DrawingCanvas drawingCanvas => this._picture.Canvas; // the canvas of the picture on show
        private Task _detectionQueue = Task.CompletedTask; // grid detections of opened pictures, one after the other
        private string _lastOwner = string.Empty;     // owner, state and city of the last save, offered again in the next
        private string _lastState = string.Empty;
        private string _lastCity = string.Empty;
        private bool _isOverlayHidden = false;        // the user hid the diagram lines with the eye button or the menu
        private bool _isSpaceHeld = false;            // the lines are hidden while Space is held
        private bool _isPenMode = false;              // a press on the plot draws a pen stroke instead of dragging
        private const int MaxPictures = 20;           // the tray holds no more: each picture keeps its full image and, once traced, its cost map in memory
        #endregion

        #region Command Bindings
        public static RoutedUICommand OpenImageCommand = new RoutedUICommand();
        public static RoutedUICommand RemovePictureCommand = new RoutedUICommand();

        public static RoutedUICommand SaveDBCommand = new RoutedUICommand();
        public static RoutedUICommand OpenDBCommand = new RoutedUICommand();

        public static RoutedUICommand ApplyOrEditCommand = new RoutedUICommand();

        public static RoutedUICommand TraceCurveDebugCommand = new RoutedUICommand();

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

            CommandBindings.Add(new CommandBinding(TraceCurveDebugCommand, TraceCurveDebug_Click));

            CommandBindings.Add(new CommandBinding(DeleteDiagramCommand, DeleteDiagram_Click));
            CommandBindings.Add(new CommandBinding(DeletePointsCommand, DeletePoints_Click));

            CommandBindings.Add(new CommandBinding(UndoCommand, Undo_Click));
            CommandBindings.Add(new CommandBinding(RedoCommand, Redo_Click));

            CommandBindings.Add(new CommandBinding(OpenSettingsCommand, OpenSettings_Click));
            CommandBindings.Add(new CommandBinding(OpenPreferencesCommand, OpenPreferences_Click));

            scalePanel.ReadyChanged += ShowLockState;
            Tray.PictureChosen += ShowPicture;
            Tray.RemoveRequested += RemovePicture;
            Tray.DuplicateRequested += DuplicatePicture;
            Tray.PageChosen += OpenPage;
            Tray.AddRequested += () => OpenImage_Click(this, new RoutedEventArgs());
            Tray.SaveAllRequested += () => SavePictures(Tray.Pictures.ToList());
            this.PreviewKeyDown += MainWindow_PreviewKeyDown;
            this.PreviewKeyUp += MainWindow_PreviewKeyUp;
            PdfPageService.ClearPagePictures();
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
            // the dialog starts where pictures were opened from last; the app's image folder the first time or when that folder is gone
            Directory.CreateDirectory(AppPaths.ImageFolder);
            AppSettings appSettings = AppSettingsService.Load();
            OpenFileDialog openFileDialog = new OpenFileDialog
            {
                Filter = "Pictures and PDF files (*.png;*.jpg;*.jpeg;*.pdf)|*.png;*.jpg;*.jpeg;*.pdf",
                InitialDirectory = Directory.Exists(appSettings.PictureFolder) ? appSettings.PictureFolder : AppPaths.ImageFolder,
                Title = "Select pictures or PDF files of antenna diagrams",
                Multiselect = true
            };
            if (openFileDialog.ShowDialog() == true)
            {
                appSettings.PictureFolder = System.IO.Path.GetDirectoryName(openFileDialog.FileNames[0]) ?? "";
                AppSettingsService.Save(appSettings);
                OpenFiles(openFileDialog.FileNames);
            }
        }
        #endregion

        #region Drop -> Files
        /// <summary>
        /// files dropped on the window open like Open does
        /// </summary>
        private void MainWindow_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                OpenFiles(files);
            }
        }
        #endregion

        #region Helper Function -> Open Files
        /// <summary>
        /// pictures open as cards of the tray; a PDF file as a tab with its pages, which open when clicked. other files are left out
        /// </summary>
        private void OpenFiles(IEnumerable<string> filePaths)
        {
            string[] pictureTypes = { ".png", ".jpg", ".jpeg" };
            ILookup<string, string> byType = filePaths.ToLookup(filePath => System.IO.Path.GetExtension(filePath).ToLowerInvariant());
            OpenPictures(pictureTypes.SelectMany(type => byType[type]));
            foreach (string pdfPath in byType[".pdf"])
            {
                OpenPdf(pdfPath);
            }
        }
        #endregion

        #region Helper Function -> Open Pdf
        /// <summary>
        /// puts a PDF file into the tray: nothing is opened or detected until the user clicks a page
        /// </summary>
        private async void OpenPdf(string pdfPath)
        {
            string fileName = System.IO.Path.GetFileName(pdfPath);
            if (Tray.HasPdf(pdfPath))
            {
                Note.Show($"{fileName} is already in the tray.", isWarning: true);
                return;
            }
            try
            {
                List<BitmapSource> thumbnails = await Task.Run(() => PdfPageService.ReadThumbnails(pdfPath));
                Tray.AddPdf(new TrayPdf(pdfPath, thumbnails));
                Note.Show($"{fileName}: click a page in the tray to open it.");
            }
            catch (Exception)
            {
                Note.Show($"Could not open: {fileName}", isWarning: true);
            }
        }
        #endregion

        #region Helper Function -> Open Page
        /// <summary>
        /// a page of a PDF becomes a picture of the tray like an opened image: shown, and its grid detected
        /// </summary>
        private async void OpenPage(TrayPage page)
        {
            if (page.IsOpening || !HasRoomInTray())
            {
                return;
            }
            page.IsOpening = true;
            try
            {
                string picturePath = await Task.Run(() => PdfPageService.WritePagePicture(page.Pdf.FilePath, page.Number));
                TrayPicture opened = NewPicture(picturePath, drawingCanvas.Setting.Clone(), page);
                Tray.Pictures.Add(opened);
                QueueDetection(opened);
                ShowPicture(opened);
            }
            catch (Exception)
            {
                Note.Show($"Could not open page {page.Number} of {System.IO.Path.GetFileName(page.Pdf.FilePath)}.", isWarning: true);
            }
            finally
            {
                page.IsOpening = false;
            }
        }
        #endregion

        #region Helper Function -> Has Room In Tray
        /// <summary>
        /// false, with a note, when the tray holds as many pictures as it may
        /// </summary>
        private bool HasRoomInTray()
        {
            if (Tray.Pictures.Count < MaxPictures)
            {
                return true;
            }
            Note.Show($"The tray holds {MaxPictures} pictures. Save and remove some first.", isWarning: true);
            return false;
        }
        #endregion

        #region Helper Function -> Open Pictures
        /// <summary>
        /// every image becomes a picture of the tray with its own canvas; the first one is shown, the grids are detected one after
        /// the other while the user works
        /// </summary>
        private void OpenPictures(IEnumerable<string> filePaths)
        {
            // 1. no more than the tray holds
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
            ShowPicture(opened[0]);
        }
        #endregion

        #region Helper Function -> New Picture
        /// <summary>
        /// a picture with its own canvas, hidden until shown; an empty file path gives a picture without an image: the blank one, or
        /// a saved antenna. page -> the PDF page the image file was made from
        /// </summary>
        private TrayPicture NewPicture(string filePath, DrawingCanvasSetting setting, TrayPage? page = null)
        {
            DrawingCanvas canvas = new DrawingCanvas { Background = Brushes.DimGray, ClipToBounds = true, Visibility = Visibility.Hidden };
            canvas.ApplySetting(setting);
            TrayPicture picture = new TrayPicture(canvas, filePath, page);
            if (filePath.Length > 0)
            {
                canvas.SetBackgroundImage(filePath);
            }
            canvas.CurveEdited += DrawingCanvas_CurveEdited;
            canvas.CheckChanged += () => PictureChanged(picture);
            canvas.MeasurementsChanged += () => PictureChanged(picture);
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
            ShowPenMode();
            ShowSaveWarning();
            ShowValues();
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
        /// a new trace, an undo or other values: the picture needs saving again, its sign, the save warning and the value list follow
        /// </summary>
        private void PictureChanged(TrayPicture picture)
        {
            picture.IsSaved = false;
            picture.RefreshStatus();
            if (picture == this._picture)
            {
                ShowSaveWarning();
                ShowValues();
            }
        }
        #endregion

        #region Helper Function -> Show Values
        /// <summary>
        /// the dB value at every 10 degrees of the picture on show, in the list right of the canvas
        /// </summary>
        private void ShowValues()
        {
            Values.Show(drawingCanvas.measurements, drawingCanvas.Check);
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
        }
        #endregion

        #region Helper Function -> Duplicate Picture
        /// <summary>
        /// a second card of the same image next to the picture's, to trace another curve of it (another colour). its grid is
        /// detected again; the ring numbers typed for the picture are already in its boxes, the curve is left to pick
        /// </summary>
        private void DuplicatePicture(TrayPicture picture)
        {
            if (picture.FilePath.Length == 0 || !HasRoomInTray())
            {
                return;
            }
            try
            {
                TrayPicture copy = NewPicture(picture.FilePath, picture.Canvas.Setting.Clone(), picture.Page);
                bool isInBoxes = picture == this._picture && scalePanel.IsOpen; // what is typed for the picture on show is still in the boxes
                copy.OuterRing = isInBoxes ? scalePanel.OuterText : picture.OuterRing;
                copy.NextRing = isInBoxes ? scalePanel.NextText : picture.NextRing;
                Tray.Pictures.Insert(Tray.Pictures.IndexOf(picture) + 1, copy);
                QueueDetection(copy);
                ShowPicture(copy);
            }
            catch (Exception)
            {
                Note.Show($"Could not open: {System.IO.Path.GetFileName(picture.FilePath)}", isWarning: true);
            }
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
            CloseScalePanel();
            this._picture.OuterRing = string.Empty; // the ring numbers and the curve are asked again
            this._picture.NextRing = string.Empty;
            this._picture.CurveStrokeIndex = null;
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
                using (OpenCvSharp.Mat image = CanvasImageService.ReadBackgroundImage(canvas))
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
                canvas.ShowWholeDiagram(); // a whole page is larger than the view

                // 4. the user types the ring numbers (and picks the curve) in the toolbar, then Apply
                picture.DetectedGrid = calibration;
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

        #region Click -> Open Debug Folder
        /// <summary>
        /// opens the folder of the debug pictures in Windows Explorer
        /// </summary>
        private void OpenDebugFolder_Click(object sender, RoutedEventArgs e)
        {
            ShowFolder(AppPaths.DebugFolder);
        }
        #endregion

        #region Helper Function -> Show Folder
        /// <summary>
        /// opens a folder in Windows Explorer, made first when it is not there yet
        /// </summary>
        private void ShowFolder(string folder)
        {
            try
            {
                Directory.CreateDirectory(folder);
                System.Diagnostics.Process.Start("explorer.exe", folder);
            }
            catch (Exception ex)
            {
                AppDialog.Tell(this, AppDialog.Kind.Error, "Folder Not Opened", $"Could not open the folder {folder}: {ex.Message}");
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
        /// opens a saved antenna as its own picture of the tray: no image, a standard circle with the saved values, its name in the
        /// name box. the picture on show and its curve stay as they are
        /// </summary>
        public void ImportDiagramById(int id)
        {
            // 1. room in the tray
            if (!HasRoomInTray())
            {
                return;
            }

            // 2. the saved antenna
            AntennaDiagram? diagram;
            using (AppDbContext db = new AppDbContext())
            {
                diagram = db.AntennaDiagrams.Include(d => d.Measurements).FirstOrDefault(d => d.Id == id);
            }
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

            // 3. its picture in the tray first: when the tray appears, the view gets smaller
            TrayPicture picture = NewPicture(string.Empty, drawingCanvas.Setting.Clone());
            picture.Name = AntennaNameService.Clean(diagram.AntennaName); // names saved before the name rules fit the name box
            Tray.Pictures.Add(picture);
            UpdateLayout();

            // 4. drawn in the view and marked as saved: it is what the database holds
            picture.Canvas.ShowSavedValues(measurements, CanvasHost.RenderSize);
            picture.IsSaved = true;
            picture.RefreshStatus();
            ShowPicture(picture);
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
            if (drawingCanvas.HasBackgroundImage) // a saved antenna has no image to trace
            {
                TraceCurve(false);
            }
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
        /// the Apply button as Apply (unlocked: the tick, filled while a picture waits for it, as the step to take next) or Unlock
        /// (locked: a lock, so it does not look like the pen); Apply needs the ring numbers and the curve when a grid was detected.
        /// the curve tools wake when there is something to trace. while unlocked the canvas marks the two rings whose numbers are asked
        /// </summary>
        private void ShowLockState()
        {
            bool locked = drawingCanvas.IsLocked;
            bool isNextStep = !locked && drawingCanvas.HasBackgroundImage;
            ApplyButton.Style = (Style)FindResource(isNextStep ? "PrimaryIconButton" : "IconButton");
            ApplyIcon.Data = (Geometry)FindResource(locked ? "IconLock" : "IconApply");
            ApplyIcon.Fill = isNextStep ? Brushes.White : (Brush)FindResource("IconBrush");
            ApplyButton.ToolTip = locked
                ? "Locked (Ctrl + L): click to unlock the diagram and move or resize it"
                : "Apply (Ctrl + L): lock the diagram and trace the curve";
            ApplyButton.IsEnabled = locked || !scalePanel.IsOpen || scalePanel.IsReady;

            // the pen and the two trace buttons need what the tracer needs: a locked diagram on a detected grid
            bool canTrace = locked && drawingCanvas.HasDiagram && drawingCanvas.CurveCalibration() != null;
            PenButton.IsEnabled = canTrace;
            RetraceButton.IsEnabled = canTrace;
            DebugButton.IsEnabled = canTrace;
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

        #region Helper Function -> Trace Curve
        /// <summary>
        /// traces the curve of the detected grid; the tracer needs that grid and a locked diagram. without a detected grid the
        /// user clicks the points by hand
        /// </summary>
        private void TraceCurve(bool isDebug)
        {
            if (!drawingCanvas.HasBackgroundImage)
            {
                Note.Show("Open an image first.", isWarning: true);
            }
            else if (!drawingCanvas.HasDiagram || !drawingCanvas.IsLocked)
            {
                Note.Show("Apply the diagram (Ctrl + L) first.", isWarning: true);
            }
            else if (drawingCanvas.CurveCalibration() == null)
            {
                Note.Show("No grid was found on this picture, so the curve cannot be traced. Click the points by hand.", isWarning: true);
            }
            else
            {
                TraceDetectedCurve(drawingCanvas.Anchors, drawingCanvas.RejectedTipsDeg, drawingCanvas.DrawnRadii, null, isDebug);
            }
        }
        #endregion

        #region Helper Function -> Drawing Canvas Curve Edited
        /// <summary>
        /// the user dragged, added or removed a ring of the traced curve or drew a line with the pen: traced again with the new anchors
        /// and rejected tips, keeping what was drawn before and following the new line
        /// </summary>
        private void DrawingCanvas_CurveEdited(IReadOnlyList<(double AzimuthDeg, double RadiusPx)> anchors, IReadOnlyList<double> rejectedTipsDeg,
                                               IReadOnlyDictionary<int, double> drawnRadii, IReadOnlyList<(double AzimuthDeg, double RadiusPx)>? penLine)
        {
            TraceDetectedCurve(anchors, rejectedTipsDeg, drawnRadii, penLine, false);
        }
        #endregion

        #region Helper Function -> Trace Detected Curve
        /// <summary>
        /// traces the chosen curve of the detected grid through the anchors, not through the rejected tips. the canvas is read here on the UI thread; the cost
        /// map (made once per image, curve and ellipse centre, then kept on the canvas) and the path are computed off it; the 360 values
        /// and the enforced anchors are set here again, as one undo state
        /// </summary>
        private async void TraceDetectedCurve(IReadOnlyList<(double AzimuthDeg, double RadiusPx)> anchors, IReadOnlyList<double> rejectedTipsDeg,
                                              IReadOnlyDictionary<int, double> drawnRadii, IReadOnlyList<(double AzimuthDeg, double RadiusPx)>? penLine, bool isDebug)
        {
            // 1. inputs: the grid about the ellipse's current centre, and the kept cost map unless it was made about another centre;
            //    the canvas of the picture on show now, so the result lands there even if another picture is shown meanwhile
            DrawingCanvas canvas = drawingCanvas;
            string pictureName = System.IO.Path.GetFileNameWithoutExtension(this._picture.FilePath);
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
                using OpenCvSharp.Mat? image = (kept == null || isDebug) ? CanvasImageService.ReadBackgroundImage(canvas) : null;
                TracePreparation preparation = kept ?? await Task.Run(() => CurveTracerService.PrepareTrace(image!, calibration, curveStrokeIndex));
                TraceResult trace = await Task.Run(() => CurveTracerService.TraceCurve(preparation, anchors, rejectedTipsDeg, drawnRadii, penLine));
                TraceCheck check = await Task.Run(() => TraceCheckService.CheckTrace(preparation, trace));
                if (isDebug)
                {
                    string debugFolder = await Task.Run(() => TraceDebugService.WritePictures(image!, pictureName, preparation, trace, check));
                    Note.Show("Debug pictures saved.");
                    ShowFolder(debugFolder);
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
                canvas.SetTracedCurve(measurements, trace.Anchors, autoTips, rejectedTipsDeg, check, preparation, trace.DrawnRadii);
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

        #region Click -> Delete Points
        private void DeletePoints_Click(object sender, RoutedEventArgs e)
        {
            if (!drawingCanvas.HasDiagram)
            {
                return;
            }
            drawingCanvas.DeleteMeasurements();
        }
        #endregion

        #region Click -> Open Settings
        /// <summary>
        /// opens the diagram settings; the canvas follows every change at once, Cancel puts the setting back
        /// </summary>
        private void OpenSettings_Click(object sender, RoutedEventArgs e)
        {
            DrawingCanvasSetting settingBeforeOpen = drawingCanvas.Setting.Clone();
            SettingsWindow settingsWindow = new SettingsWindow(drawingCanvas.Setting);
            settingsWindow.Owner = this;
            settingsWindow.SettingChanged += (setting) => drawingCanvas.ApplySetting(setting.Clone());
            if (settingsWindow.ShowDialog() != true)
            {
                drawingCanvas.ApplySetting(settingBeforeOpen);
            }
            drawingCanvas.Focus();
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

        #region Click -> Pen
        /// <summary>
        /// switches the pen on or off: painting over the traced curve tells the tracer where the curve goes
        /// </summary>
        private void Pen_Click(object sender, RoutedEventArgs e)
        {
            _isPenMode = !_isPenMode;
            ShowPenMode();
        }
        #endregion

        #region Helper Function -> Show Pen Mode
        /// <summary>
        /// the canvas and the pen button (tinted while on) after the pen was switched or another picture shown
        /// </summary>
        private void ShowPenMode()
        {
            drawingCanvas.IsPenMode = _isPenMode;
            PenButton.Background = _isPenMode ? (Brush)FindResource("ToolOnBrush") : Brushes.Transparent;
        }
        #endregion

        #region Click -> Value List
        /// <summary>
        /// shows or hides the table of values right of the canvas; its button is tinted while the table is shown
        /// </summary>
        private void ValueList_Click(object sender, RoutedEventArgs e)
        {
            bool isShown = Values.Visibility != Visibility.Visible;
            Values.Visibility = isShown ? Visibility.Visible : Visibility.Collapsed;
            ValueListButton.Background = isShown ? (Brush)FindResource("ToolOnBrush") : Brushes.Transparent;
        }
        #endregion

        #region Click -> More
        /// <summary>
        /// opens the menu of the rare and the destructive commands under its button
        /// </summary>
        private void More_Click(object sender, RoutedEventArgs e)
        {
            MoreButton.ContextMenu.PlacementTarget = MoreButton;
            MoreButton.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            MoreButton.ContextMenu.IsOpen = true;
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
        /// the canvas and the eye button after the overlay was hidden or shown
        /// </summary>
        private void ShowOverlay()
        {
            drawingCanvas.IsOverlayHidden = _isOverlayHidden || _isSpaceHeld;
            OverlayIcon.Data = (Geometry)FindResource(_isOverlayHidden ? "IconHide" : "IconShow");
            ((Button)OverlayIcon.Parent).ToolTip = _isOverlayHidden ? "Show the diagram lines" : "Hide the diagram lines (or hold Space)";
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