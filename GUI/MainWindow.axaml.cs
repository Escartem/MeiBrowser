using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Core;
using Dock.Model.Avalonia;
using Dock.Model.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using GUI.Views;

namespace GUI
{
    public partial class MainWindow : Window
    {
        private readonly string appVersion =
            typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version ?? "?";

        private bool isInitializing = true;

        private readonly DockFactory factory = new();
        private readonly DocumentDock documents;
        private readonly ToolDock bottom;

        private SetupView setupView = null!;

        /// What to run once a document is gone, however it was closed
        private readonly Dictionary<IDockable, Action> closeHandlers = new();

        /// Every download tab currently open, running or finished
        private readonly List<DownloadTab> downloads = new();

        /// Set when the user chose to quit while downloads were still unwinding
        private bool quitAfterDownload;

        /// Set while the "downloads are running" question is open, so a second close does not ask twice
        private bool closePromptOpen;

        public MainWindow()
        {
            InitializeComponent();

            Console.WriteLine($"MeiBrowser v{appVersion} starting, Hello World !");
            Title = $"MeiBrowser v{appVersion} - @Escartem <3";

            (documents, bottom) = BuildLayout();

            Loaded += Window_Loaded;
            Closing += Window_Closing;
        }

        private void Window_Loaded(object? sender, RoutedEventArgs e)
        {
            // Same cap WPF used for drop down lists: a third of the screen
            if ((Screens.ScreenFromWindow(this) ?? Screens.Primary) is { } screen)
                Avalonia.Application.Current!.Resources["DropDownMaxHeight"] = screen.Bounds.Height / screen.Scaling / 3;

            ThemeSelector.ItemsSource = AppThemes.All;
            ThemeSelector.SelectedItem = AppThemes.Find(AppSettings.SelectedTheme);

            isInitializing = false;
            BuildFixedTabs();
            RestoreSessions();

            _ = UpdateCheck.RunAsync(this);
        }

        #region dock
        /// Document well on top, console underneath, the same split the WPF version had
        private (DocumentDock Documents, ToolDock Bottom) BuildLayout()
        {
            var docs = new DocumentDock
            {
                Id = "Documents",
                Title = "Documents",
                Proportion = double.NaN,
                IsCollapsable = false,
                CanCreateDocument = false,
                VisibleDockables = factory.CreateList<IDockable>()
            };

            var tools = new ToolDock
            {
                Id = "Bottom",
                Title = "Console",
                Alignment = Alignment.Bottom,
                Proportion = 0.25,
                VisibleDockables = factory.CreateList<IDockable>()
            };

            var main = new ProportionalDock
            {
                Id = "Main",
                Orientation = Orientation.Vertical,
                VisibleDockables = factory.CreateList<IDockable>(docs, new ProportionalDockSplitter(), tools)
            };

            var root = factory.CreateRootDock();
            root.Id = "Root";
            root.IsCollapsable = false;
            root.VisibleDockables = factory.CreateList<IDockable>(main);
            root.ActiveDockable = main;
            root.DefaultDockable = main;

            factory.DockableClosed += (_, args) =>
            {
                if (args.Dockable != null && closeHandlers.Remove(args.Dockable, out var onClosed))
                    onClosed();
            };

            Dock.Factory = factory;
            Dock.Layout = root;
            return (docs, tools);
        }

        private Document AddDocument(string title, Control content, bool canClose, Action? onClosed = null)
        {
            var document = new Document
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = title,
                Content = content,
                CanClose = canClose,
                CanFloat = true
            };

            if (onClosed != null)
                closeHandlers[document] = onClosed;

            factory.AddDockable(documents, document);
            Activate(document);
            return document;
        }

        private void Activate(IDockable dockable)
        {
            factory.SetActiveDockable(dockable);
            if (dockable.Owner is IDock owner)
                factory.SetFocusedDockable(owner, dockable);
        }

        private void CloseDocument(Document document)
        {
            document.CanClose = true;
            factory.CloseDockable(document);
        }

        /// Fixed tabs refuse to close however the dock asks, e.g. "close all" in the tab menu
        private sealed class DockFactory : Factory
        {
            public override bool OnDockableClosing(IDockable? dockable)
            {
                if (dockable is { CanClose: false })
                    return false;

                return base.OnDockableClosing(dockable);
            }
        }
        #endregion

        #region tabs
        private void BuildFixedTabs()
        {
            setupView = new SetupView();
            setupView.Confirmed += Setup_Confirmed;

            AddDocument("Setup", setupView, canClose: false);

            var console = new Tool
            {
                Id = "Console",
                Title = "Console",
                Content = new ConsoleView(),
                CanClose = false,
                CanPin = true,
                CanFloat = true
            };
            factory.AddDockable(bottom, console);
            bottom.ActiveDockable = console;

            // The setup tab is the one to land on
            Activate(documents.VisibleDockables![0]);
        }

        private async void Setup_Confirmed(object? sender, PackageSelection selection)
        {
            var view = new FileTreeView(selection);
            var document = AddDocument(selection.Title, view, canClose: true);

            view.DownloadRequested += FileTree_DownloadRequested;
            view.LoadFailed += (_, _) => CloseDocument(document);

            await view.LoadAsync();
        }
        #endregion

        #region downloads
        private sealed record DownloadTab(Document Document, DownloadView View, DownloadSession Session);

        /// Builds the tab, wires it to the session store and shows it. The caller starts the run
        private DownloadTab OpenDownloadTab(DownloadSession session)
        {
            var view = new DownloadView();
            DownloadTab? tab = null;

            var document = AddDocument($"Download - {session.SourceTitle}", view, canClose: false, onClosed: () =>
            {
                downloads.Remove(tab!);
                // Closing a failed restore drops it. Quitting closes tabs too, those must survive
                if (!quitAfterDownload)
                    DownloadSessions.Remove(session.Id);
            });

            tab = new DownloadTab(document, view, session);
            downloads.Add(tab);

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
            var confirm = await ThemedDialog.Show(
                $"You are about to download {request.Assets.Count} file(s), {Utils.FormatSize(request.TotalSize)}, continue ?",
                "Continue?", DialogButtons.YesNo, DialogIcon.Question, this);
            if (confirm != DialogResult.Yes)
                return;

            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Download to...",
                AllowMultiple = false
            });

            string? savePath = picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
            if (string.IsNullOrEmpty(savePath))
                return;

            // Overlapping folders would clobber each other
            var clash = FindConflict(savePath);
            if (clash != null)
            {
                await ThemedDialog.Show(
                    $"'{clash.View.Label}' is already downloading into:\n{clash.View.SavePath}\n\n" +
                    "Pick a folder that does not overlap with it, or wait for that download to finish.",
                    "Folder in use", DialogButtons.OK, DialogIcon.Warning, this);

                Activate(clash.Document);
                return;
            }

            var session = new DownloadSession
            {
                Selection = request.Selection,
                SavePath = savePath,
                DownloadUrl = request.DownloadUrl,
                SourceTitle = request.SourceTitle,
                TotalSize = request.TotalSize,
                AssetNames = request.Assets.Select(a => a.AssetName).ToList()
            };
            DownloadSessions.Save(session);

            var tab = OpenDownloadTab(session);
            await tab.View.RunAsync(request, savePath);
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

        /// Paths are case sensitive everywhere but Windows and macOS
        private static readonly StringComparison PathComparison =
            OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

        /// True when the folders are the same or one contains the other
        private static bool Overlaps(string a, string b)
        {
            if (a.Equals(b, PathComparison))
                return true;

            return Contains(a, b) || Contains(b, a);

            static bool Contains(string parent, string child) =>
                child.StartsWith(parent + Path.DirectorySeparatorChar, PathComparison);
        }

        private void Window_Closing(object? sender, WindowClosingEventArgs e)
        {
            var running = downloads.Where(d => d.View.IsRunning).ToList();
            if (running.Count == 0)
                return;

            // Dialogs are async here, so hold the close and decide once the user answered
            e.Cancel = true;
            if (closePromptOpen) return;

            closePromptOpen = true;
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    var answer = await ThemedDialog.Show(
                        running.Count == 1
                            ? "A download is still running. Stop it and quit?"
                            : $"{running.Count} downloads are still running. Stop them and quit?",
                        "Download in progress", DialogButtons.YesNo, DialogIcon.Warning, this);

                    if (answer != DialogResult.Yes)
                        return;

                    foreach (var tab in running)
                    {
                        if (tab.View.Cancel())
                            quitAfterDownload = true;
                    }

                    // Everything may have wound down while the question was open
                    if (!downloads.Any(d => d.View.IsRunning))
                    {
                        quitAfterDownload = false;
                        Close();
                    }
                }
                finally
                {
                    closePromptOpen = false;
                }
            });
        }
        #endregion

        #region theming
        private void Theme_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (isInitializing) return;
            if (ThemeSelector.SelectedItem is not ThemeOption option) return;

            try
            {
                AppThemes.Apply(option);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Could not apply theme '{option.Name}': {ex.Message}");
                return;
            }

            AppSettings.SelectedTheme = option.Name;
            AppSettings.Save();
        }
        #endregion
    }
}
