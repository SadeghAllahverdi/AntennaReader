# AntennaReader

AntennaReader is a Windows WPF application for digitizing antenna diagram images. It lets you load a diagram image, align a measurement ellipse over it, manually or automatically extract dB values by angle, save diagrams to a local SQLite database, and export the results for downstream tools.

<p align="center">
  <img src="./docs/demo-picture.gif" alt="A picture becomes values" width="85%">
</p>
<p align="center">
  <em>A picture becomes values: the grid is found, the curve is traced, and the pen repairs a worn spot.</em>
</p>
<p align="center">
  <img src="./docs/demo-pdf.gif" alt="Two curves from one PDF page" width="85%">
</p>
<p align="center">
  <em>A PDF page with two curves: trace one, duplicate the card, trace the other.</em>
</p>

## Features

- Load antenna diagram images in PNG, JPG, or JPEG format, and pages of PDF files.
- Draw, move, resize, lock, rotate, and zoom a diagram overlay.
- Manually measure antenna values by clicking points on the locked diagram.
- Detect the polar grid automatically (centre, rings, spokes) and trace the curve along the cheapest path on a cost map.
- Correct the trace by dragging points or by drawing with the pen.
- Mark doubtful stretches of a trace before it is saved.
- Interpolate measured points across the full 360 degrees.
- Choose interpolation mode: Monotone, Linear, Catmull-Rom, or Lagrange.
- Save antenna diagrams, metadata, raw measurements, and interpolated measurements to SQLite.
- Browse, search, edit, delete, and import saved diagrams.
- Export selected diagrams to CSV or PAT files.
- Set diagram scale, dB range, and export precision.
- Save and manage named diagram preferences.
- Export ML label JSON files for diagram center/radius training data.

## Tech Stack

- .NET 8
- WPF
- Entity Framework Core 8
- SQLite
- OpenCvSharp

## Requirements

- Windows
- .NET 8 SDK
- Visual Studio 2022 or another editor that supports .NET desktop projects

## Getting Started

Clone the repository and restore dependencies:

```powershell
dotnet restore AntennaReader.sln
```

Build the solution:

```powershell
dotnet build AntennaReader.sln
```

Run the application:

```powershell
dotnet run --project AntennaReader/AntennaReader.csproj
```

You can also open `AntennaReader.sln` in Visual Studio and run the `AntennaReader` project.

## Basic Workflow

1. Open one or more pictures with `Ctrl+O` or by dropping them on the window. Each one gets a card in the tray. The Open dialog starts in the folder you opened pictures from last.
   A PDF file opens the same way: it gets a slim tab in the tray, followed by its pages as faint cards. Click a page to open it as a picture; the minus on the tab folds the pages you did not open away, the plus brings them back, and a right-click on the tab removes the file from the tray. A page with two plots is detected as one plot only.
2. The grid is detected and the ellipse is put on the outermost ring. Move or resize the ellipse if it is off.
3. Type the dB values of the two marked rings and pick the curve.
   For a diagram with several curves (one red, one blue): trace the first, then press the duplicate button on its card. A second card of the same picture appears next to it with the ring numbers already filled in; pick the other curve there and apply. A bright and a dark line of the same colour (a red curve and a dark red limit line) are offered as two curves.
4. Apply with `Ctrl+L`: the diagram is locked and the curve is traced.
5. Correct the trace where needed: drag a point, or switch on the pen and draw where the curve goes. The curve follows the drawn line and stays that way; draw again to change it.
6. If no grid is found, draw the ellipse by hand, lock it, and click the points on the curve.
7. Save the diagram to the database with `Ctrl+Shift+S`.
8. Open the database browser with `Ctrl+Shift+O` to search, import, edit, delete, or export diagrams. An imported antenna opens as its own card in the tray, on a standard circle without a picture; the picture you are working on stays as it is.

## Useful Shortcuts
+
| Shortcut | Action |
| --- | --- |
| `Ctrl+O` | Open image |
| `Ctrl+D` | Delete background image |
| `Ctrl+L` | Lock/unlock diagram |
| `Ctrl+H` | Trace again, write the debug pictures of every stage and open their folder |
| `Ctrl+M` | Open diagram settings |
| `Ctrl+Shift+M` | Manage saved preferences |
| `Ctrl+Shift+S` | Save current diagram to database |
| `Ctrl+Shift+O` | Open database browser |
| `Ctrl+Shift+D` | Delete current diagram |
| `Ctrl+Shift+P` | Delete all measurement points |
| `Ctrl+Z` | Undo |
| `Ctrl+Y` | Redo |
| `Q` / `E` | Rotate background image counter-clockwise / clockwise while locked |
| `A` / `D` | Rotate measurements counter-clockwise / clockwise while locked |
| Arrow keys / middle mouse drag | Move the view (locked or not) |

## Data Locations

On startup, the app creates its working folders under:

```text
%LOCALAPPDATA%\AntennaReader
```

Important paths:

| Path | Purpose |
| --- | --- |
| `%LOCALAPPDATA%\AntennaReader\antenna.db` | SQLite database |
| `%LOCALAPPDATA%\AntennaReader\Images` | Default image folder |
| `%LOCALAPPDATA%\AntennaReader\Images\ML` | ML label JSON output |
| `%LOCALAPPDATA%\AntennaReader\Exports` | CSV and PAT exports |
| `%LOCALAPPDATA%\AntennaReader\Debug\<picture name>` | Debug pictures of a trace: `1_grid`, `2_ink_classes`, `3_cost_map`, `4_traced_curve`, `5_check` (+ `5_check.txt`) |
| `%LOCALAPPDATA%\AntennaReader\settings.json` | App-wide settings: the folder pictures were opened from last |
| `%LOCALAPPDATA%\AntennaReader\Pages` | Pictures of opened PDF pages; cleared at every start |

Database migrations run automatically when the application starts.

## Automatic Extraction

The trace runs in four steps:

1. `GridDetectionService` finds the centre, the rings and the spokes of the plot.
2. `DarkCurveService` tells curve from grid when both are the same black.
3. `CurveTracerService` unrolls the plot into a rectangle, gives every spot a cost (curve ink cheap, paper expensive) and finds the cheapest closed path. Dragged points and lines drawn with the pen are fed into the same search; what was traced under a drawn line is kept from then on.
4. `TraceCheckService` compares the path with the ink and marks doubtful stretches.

## Database and Exports

Saved diagrams include:

- Antenna name
- Owner
- State
- City
- Creation date
- Raw measured angle/dB values
- Interpolated angle/dB values

The database browser supports multi-select exports:

- CSV export writes one combined `AntennaDiagrams.csv`. and other formats

Export precision is configurable in the diagram settings window.

## Project Layout

```text
AntennaReader/
  Infrastructure/
    AppDbContext.cs       # EF Core SQLite context
    AppPaths.cs           # Local app data paths
  Migrations/             # EF Core database migrations
  Models/                 # Diagram, measurement, and settings models
  Services/
    GridDetectionService.cs   # centre, rings, spokes
    DarkCurveService.cs       # curve or grid
    CurveTracerService.cs     # cost map and cheapest path
    TraceCheckService.cs      # doubtful stretches
    CanvasImageService.cs     # the canvas's picture for the services
    TraceDebugService.cs      # debug pictures of every stage of a trace
    AppSettingsService.cs     # app-wide settings file
    PdfPageService.cs         # pages of a PDF file as pictures (Docnet / PDFium)
  AppIcon.ico             # Icon of the exe, the taskbar and every window
  DrawingCanvas.cs        # Main interactive diagram canvas
  PictureTray.xaml(.cs)   # The strip of cards: pictures, PDF tabs and their pages
  TrayPicture.cs          # One picture of the tray
  TrayPdf.cs              # A PDF file of the tray and its pages
  Interpolator.cs         # 360-degree interpolation modes
  MainWindow.xaml(.cs)    # Main application window and commands
  DatabaseBrowser.xaml(.cs)
  SettingsWindow.xaml(.cs)
  Prefrences.xaml(.cs)
```

## Notes

- This is a Windows desktop application because it uses WPF and targets `net8.0-windows`.
- The local SQLite database is stored outside the repository, so user data is not committed with source code.
- Automatic extraction works best when the diagram boundary is accurately placed and locked before running an algorithm.
