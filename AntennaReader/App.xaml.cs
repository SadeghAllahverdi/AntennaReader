using AntennaReader.Infrastructure;
using System.Configuration;
using System.Data;
using System.Windows;
using Microsoft.EntityFrameworkCore;


namespace AntennaReader
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            try
            {
                AppPaths.EnsureFolderExists();
                using (AppDbContext db = new AppDbContext())
                {
                    db.Database.Migrate();
                }
            }
            catch (Exception ex)
            {
                // no window is open yet: closing the dialog would otherwise end the app before the main window opens
                ShutdownMode shutdownMode = this.ShutdownMode;
                this.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                AppDialog.Tell(null, AppDialog.Kind.Error, "Database Error", $"Failed to initialize database: {ex.Message}\n\nDatabase location: {AppPaths.DBPath}");
                this.ShutdownMode = shutdownMode;
            }
        }
    }
}