using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace GUI
{
    public partial class App : Application
    {
        // in case of big oopsies
        private static readonly string CrashLog =
            Path.Combine(AppContext.BaseDirectory, "meibrowser-error.log");

        private static IClassicDesktopStyleApplicationLifetime? Desktop =>
            Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;

        /// The main window, once the app is up
        public static Window? MainWindow => Desktop?.MainWindow;

        /// The window the user is looking at, for parenting dialogs
        public static Window? ActiveWindow
        {
            get
            {
                var desktop = Desktop;
                if (desktop == null) return null;

                return desktop.Windows.FirstOrDefault(w => w.IsActive && w.IsVisible)
                    ?? (desktop.MainWindow is { IsVisible: true } main ? main : null);
            }
        }

        public override void Initialize()
        {
            AvaloniaXamlLoader.Load(this);
        }

        public override void OnFrameworkInitializationCompleted()
        {
            AppSettings.Load();
            WindowChrome.Install();
            AppThemes.Apply(AppThemes.Find(AppSettings.SelectedTheme));

            Dispatcher.UIThread.UnhandledException += (_, args) =>
            {
                Record("UI", args.Exception);
                args.Handled = true;
                _ = ThemedDialog.Show(
                    $"Something went wrong.\n\n{args.Exception.Message}\n\nDetails were written to:\n{CrashLog}",
                    "Unexpected error", DialogButtons.OK, DialogIcon.Error);
            };

            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
                Record("fatal", args.ExceptionObject as Exception);

            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                Record("background task", args.Exception);
                args.SetObserved();
            };

            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                desktop.MainWindow = new MainWindow();

            base.OnFrameworkInitializationCompleted();
        }

        private static void Record(string source, Exception? ex)
        {
            if (ex == null) return;

            Console.WriteLine($"Unhandled {source} exception: {ex}");
            try
            {
                File.AppendAllText(CrashLog, $"[{DateTime.Now:u}] {source}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
            }
            catch
            {
                // what do we do now
            }
        }
    }
}
