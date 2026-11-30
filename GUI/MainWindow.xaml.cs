using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Diagnostics;
using AvalonDock.Layout;
using Core;
using Dark.Net;
using GUI.Views;

namespace GUI
{
    public partial class MainWindow : Window
    {
        private readonly string appVersion = FileVersionInfo.GetVersionInfo(Environment.ProcessPath!).FileVersion;
        private bool isInitializing = true;

        private SetupView setupView = null!;

        /// Every download tab currently open, running or finished
        private readonly List<DownloadTab> downloads = new();

        /// Set when the user chose to quit while downloads were still unwinding
        private bool quitAfterDownload;

        private ResourceDictionary? currentThemeDictionary;

        public MainWindow()
        {
            InitializeComponent();
            DarkNet.Instance.SetWindowThemeWpf(this, Theme.Dark);

            Console.WriteLine($"MeiBrowser v{appVersion} starting, Hello World !");

            this.WindowState = WindowState.Maximized;
            this.Title = $"MeiBrowser v{appVersion} - @Escartem <3";
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            AppSettings.Load();

            var saved = AppThemes.Find(AppSettings.SelectedTheme);
            ApplyTheme(saved);

            ThemeSelector.ItemsSource = AppThemes.All;
            ThemeSelector.SelectedItem = saved;

            isInitializing = false;
            BuildFixedTabs();
            RestoreSessions();
        }

        #region tabs

        private void BuildFixedTabs()
        {
            setupView = new SetupView();
            setupView.Confirmed += Setup_Confirmed;

            DocumentPane.Children.Add(new LayoutDocument
            {
                Title = "Setup",
                Content = setupView,
                CanClose = false,
                CanFloat = true
            });

            BottomPane.Children.Add(new LayoutAnchorable
            {
                Title = "Console",
                Content = new ConsoleView(),
                CanClose = false,
                CanHide = false,
                CanAutoHide = true,
                CanFloat = true
            });
        }

        private async void Setup_Confirmed(object? sender, PackageSelection selection)
        {
            var view = new FileTreeView(selection);

            var document = new LayoutDocument
            {
                Title = selection.Title,
                ToolTip = $"{selection.Mode} - {selection.Region} - {selection.Version}",
                Content = view,
                CanClose = true
            };

            view.DownloadRequested += FileTree_DownloadRequested;
            view.LoadFailed += (_, _) => CloseDocument(document);

            DocumentPane.Children.Add(document);
            document.IsActive = true;

            await view.LoadAsync();
        }

        private static void CloseDocument(LayoutDocument document)
        {
            document.CanClose = true;
            document.Close();
        }
        #endregion

        #region downloads
        private sealed record DownloadTab(LayoutDocument Document, DownloadView View, DownloadSession Session);

        /// Builds the tab, wires it to the session store and shows it. The caller starts the run
        private DownloadTab OpenDownloadTab(DownloadSession session)
        {
            var view = new DownloadView();
            var document = new LayoutDocument
            {
                Title = $"Download - {session.SourceTitle}",
                ToolTip = session.SavePath,
                Content = view,
                CanClose = false
            };

            var tab = new DownloadTab(document, view, session);
            downloads.Add(tab);
            document.Closed += (_, _) =>
            {
                downloads.Remove(tab);
                // Closing a failed restore drops it. Quitting closes tabs too, those must survive
                if (!quitAfterDownload)
                    DownloadSessions.Remove(session.Id);
            };

            view.PauseToggled += (_, _) =>
            {
                session.Paused = view.IsPaused;
                DownloadSessions.Save(session);
            };

            view.Finished += (_, outcome) =>
            {
                // Kept on quit or failed restore so they resume next launch
                if (!quitAfterDownload && outcome != DownloadOutcome.RestoreFailed)
                    DownloadSessions.Remove(session.Id);

                if (outcome == DownloadOutcome.Cancelled || outcome == DownloadOutcome.Dismissed)
                {
                    downloads.Remove(tab);
                    CloseDocument(document);
                }
                else
                {
                    document.CanClose = true;
                    document.Title = outcome switch
                    {
                        DownloadOutcome.Completed => $"{session.SourceTitle} - done",
                        DownloadOutcome.Failed => $"{session.SourceTitle} - failed",
                        DownloadOutcome.RestoreFailed => $"{session.SourceTitle} - not restored",
                        _ => $"{session.SourceTitle} - errors"
                    };
                }

                if (quitAfterDownload && !downloads.Any(d => d.View.IsRunning))
                {
                    quitAfterDownload = false;
                    Close();
                }
            };

            DocumentPane.Children.Add(document);
            document.IsActive = true;
            return tab;
        }

        /// Reopens whatever was still running or paused when the app last closed
        private void RestoreSessions()
        {
            var saved = DownloadSessions.Load();
            if (saved.Count == 0) return;

            Console.WriteLine($"Picking up {saved.Count} unfinished download(s) from the last session.");

            foreach (var session in saved)
            {
                var tab = OpenDownloadTab(session);
                // Fire and forget, each tab reports into itself
                _ = tab.View.RestoreAsync(session);
            }
        }

        private async void FileTree_DownloadRequested(object? sender, DownloadRequest request)
        {
            var confirm = ThemedDialog.Show(
                $"You are about to download {request.Assets.Count} file(s), {Utils.FormatSize(request.TotalSize)}, continue ?",
                "Continue?", MessageBoxButton.YesNo, MessageBoxImage.Question, this);
            if (confirm != MessageBoxResult.Yes)
                return;

            var folder = new System.Windows.Forms.FolderBrowserDialog();
            if (folder.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                return;

            // Overlapping folders would clobber each other
            var clash = FindConflict(folder.SelectedPath);
            if (clash != null)
            {
                ThemedDialog.Show(
                    $"'{clash.View.Label}' is already downloading into:\n{clash.View.SavePath}\n\n" +
                    "Pick a folder that does not overlap with it, or wait for that download to finish.",
                    "Folder in use", MessageBoxButton.OK, MessageBoxImage.Warning, this);

                clash.Document.IsActive = true;
                return;
            }

            var session = new DownloadSession
            {
                Selection = request.Selection,
                SavePath = folder.SelectedPath,
                DownloadUrl = request.DownloadUrl,
                SourceTitle = request.SourceTitle,
                TotalSize = request.TotalSize,
                AssetNames = request.Assets.Select(a => a.AssetName).ToList()
            };
            DownloadSessions.Save(session);

            var tab = OpenDownloadTab(session);
            await tab.View.RunAsync(request, folder.SelectedPath);
        }

        /// The running download whose folder overlaps <paramref name="savePath"/>, if any
        private DownloadTab? FindConflict(string savePath)
        {
            string target = NormalizeFolder(savePath);

            return downloads.FirstOrDefault(d =>
                d.View.IsRunning && Overlaps(target, NormalizeFolder(d.View.SavePath)));
        }

        private static string NormalizeFolder(string path)
        {
            try
            {
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            }
            catch
            {
                return path;
            }
        }

        /// True when the folders are the same or one contains the other
        private static bool Overlaps(string a, string b)
        {
            if (a.Equals(b, StringComparison.OrdinalIgnoreCase))
                return true;

            return Contains(a, b) || Contains(b, a);

            static bool Contains(string parent, string child) =>
                child.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            var running = downloads.Where(d => d.View.IsRunning).ToList();
            if (running.Count == 0)
                return;

            var answer = ThemedDialog.Show(
                running.Count == 1
                    ? "A download is still running. Stop it and quit?"
                    : $"{running.Count} downloads are still running. Stop them and quit?",
                "Download in progress", MessageBoxButton.YesNo, MessageBoxImage.Warning, this);

            e.Cancel = true;

            if (answer != MessageBoxResult.Yes)
                return;

            foreach (var tab in running)
            {
                if (tab.View.RequestCancel(confirm: false))
                    quitAfterDownload = true;
            }
        }
        #endregion

        #region theming
        private void Theme_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isInitializing) return;
            if (ThemeSelector.SelectedItem is not ThemeOption option) return;

            ApplyTheme(option);
            AppSettings.SelectedTheme = option.Name;
            AppSettings.Save();
        }

        private void ApplyTheme(ThemeOption option)
        {
            try
            {
                SwapThemeDictionary(option.Load());
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Could not apply theme '{option.Name}': {ex.Message}");
            }
        }

        private void SwapThemeDictionary(ResourceDictionary theme)
        {
            var merged = Application.Current.Resources.MergedDictionaries;

            if (currentThemeDictionary != null)
                merged.Remove(currentThemeDictionary);
            else if (merged.Count > 0)
                merged.RemoveAt(0); // the one App.xaml merged at startup

            merged.Add(theme);
            currentThemeDictionary = theme;

            var chrome = Theme.Dark;
            if (theme["WindowBackgroundColor"] is Color background)
            {
                double luminance = (0.299 * background.R + 0.587 * background.G + 0.114 * background.B) / 255;
                chrome = luminance > 0.5 ? Theme.Light : Theme.Dark;
            }

            DarkNet.Instance.SetWindowThemeWpf(this, chrome);
            DockTheme.Apply(Dock);
        }
        #endregion
    }
}
