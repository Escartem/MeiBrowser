using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;
using Core;

namespace GUI.Views
{
    public partial class DownloadView : UserControl
    {
        public event EventHandler<DownloadOutcome>? Finished;

        /// Raised when the run is paused or resumed, so the shell can persist the new state
        public event EventHandler? PauseToggled;

        public ObservableCollection<ActiveDownloadRow> ActiveDownloads { get; } = new();

        private readonly PauseGate pause = new();
        private CancellationTokenSource? cancellation;
        private bool isRunning;

        public DownloadView()
        {
            InitializeComponent();
            DataContext = this;
        }

        public bool IsRunning => isRunning;

        public bool IsPaused => pause.IsPaused;

        /// Where this run writes, kept so concurrent downloads can be checked for overlap
        public string SavePath { get; private set; } = "";

        /// What the tab is called while this run is alive
        public string Label { get; private set; } = "Download";

        #region pause
        private void PauseButton_Click(object sender, RoutedEventArgs e)
        {
            if (!isRunning) return;

            if (pause.IsPaused) pause.Resume();
            else pause.Pause();

            ApplyPauseState();
            PauseToggled?.Invoke(this, EventArgs.Empty);
        }

        private void ApplyPauseState()
        {
            bool paused = pause.IsPaused;

            PauseButton.Content = paused ? "Resume" : "Pause";
            HeadingText.Text = paused ? $"Paused - {Label}" : $"Downloading {Label}";
            TaskbarProgress.ReportDownload(this, DownloadBar.Value / 100, ProgressState());
        }

        private TaskbarItemProgressState ProgressState() =>
            pause.IsPaused ? TaskbarItemProgressState.Paused : TaskbarItemProgressState.Normal;
        #endregion

        public bool RequestCancel(bool confirm = true)
        {
            if (cancellation is not { IsCancellationRequested: false })
                return false;

            if (confirm)
            {
                var answer = ThemedDialog.Show(
                    "Stop the download?\n\nFiles that already finished are kept, so downloading to the same folder later picks up where this left off.",
                    "Cancel download", MessageBoxButton.YesNo, MessageBoxImage.Question, Window.GetWindow(this));

                if (answer != MessageBoxResult.Yes)
                    return false;
            }

            // The download may well have finished while the confirmation was sitting open
            if (cancellation is not { IsCancellationRequested: false })
                return false;


            CancelDownloadButton.IsEnabled = false;
            CancelDownloadButton.Content = "Cancelling...";
            PauseButton.IsEnabled = false;
            TaskbarProgress.ReportDownload(this, DownloadBar.Value / 100, TaskbarItemProgressState.Paused);

            // A paused worker would otherwise sit on the latch instead of noticing the cancel
            pause.Resume();
            cancellation.Cancel();
            return true;
        }

        /// Picks up a download that was still alive when the app last closed. The manifest is not
        /// stored, so the package is fetched again and narrowed back down to the saved files
        public async Task RestoreAsync(DownloadSession session)
        {
            isRunning = true;
            cancellation ??= new CancellationTokenSource();
            SavePath = session.SavePath;
            Label = session.SourceTitle;

            if (session.Paused)
                pause.Pause();

            HeadingText.Text = $"Restoring {session.SourceTitle}";
            DownloadText.Text = "Fetching the file list...";
            DownloadDetail.Text = "";
            ActiveFilesEmpty.Text = "This can take a moment.";
            ActiveFilesEmpty.Visibility = Visibility.Visible;
            PauseButton.IsEnabled = false;
            PauseButton.Content = session.Paused ? "Resume" : "Pause";

            DownloadRequest request;
            try
            {
                var (assets, url) = await PackageLoader.LoadAsync(session.Selection!);

                var wanted = new HashSet<string>(session.AssetNames, StringComparer.Ordinal);
                var picked = assets.Where(a => wanted.Contains(a.AssetName)).ToList();

                if (picked.Count == 0)
                    throw new InvalidOperationException("None of the saved files are in this package any more.");

                request = new DownloadRequest(picked, picked.Sum(a => Math.Max(0, a.AssetSize)),
                    url, session.SourceTitle, session.Selection!);
            }
            catch (Exception ex) when (cancellation is not { IsCancellationRequested: true })
            {
                isRunning = false;
                cancellation?.Dispose();
                cancellation = null;
                Console.WriteLine($"Could not restore '{session.SourceTitle}': {ex}");

                HeadingText.Text = "Could not be restored";
                ActiveFilesEmpty.Text = ex.Message;
                PauseButton.IsEnabled = false;
                CancelDownloadButton.Content = "Close";

                ThemedDialog.Show($"'{session.SourceTitle}' could not be picked up again.\n\n{ex.Message}\n\n" +
                                  "It will be tried again on next launch. Close its tab to forget it.",
                    "Restore failed", MessageBoxButton.OK, MessageBoxImage.Warning);

                // Kept on disk, so a passing network problem does not throw the download away
                Finished?.Invoke(this, DownloadOutcome.RestoreFailed);
                return;
            }
            catch (Exception ex)
            {
                // Cancelled while fetching, so the failure does not matter any more
                Console.WriteLine($"Restore of '{session.SourceTitle}' failed after cancel: {ex.Message}");
                request = null!;
            }

            if (cancellation is { IsCancellationRequested: true })
            {
                // RequestCancel already claimed a taskbar slot, and RunAsync is not there to free it
                cancellation.Dispose();
                cancellation = null;
                isRunning = false;
                TaskbarProgress.EndDownload(this);
                Finished?.Invoke(this, DownloadOutcome.Cancelled);
                return;
            }

            await RunAsync(request, session.SavePath);
        }

        public async Task RunAsync(DownloadRequest request, string savePath)
        {
            isRunning = true;
            cancellation ??= new CancellationTokenSource();
            SavePath = savePath;
            Label = request.SourceTitle;

            HeadingText.Text = pause.IsPaused ? $"Paused - {Label}" : $"Downloading {Label}";
            PauseButton.IsEnabled = true;
            PauseButton.Content = pause.IsPaused ? "Resume" : "Pause";
            CancelDownloadButton.IsEnabled = true;
            CancelDownloadButton.Content = "Cancel";
            DownloadBar.Value = 0;
            DownloadText.Text = "Starting...";
            DownloadDetail.Text = "";
            ActiveDownloads.Clear();
            ActiveFilesEmpty.Text = "Preparing...";
            ActiveFilesEmpty.Visibility = Visibility.Visible;
            ResetMeters();
            TaskbarProgress.ReportDownload(this, 0, ProgressState());

            var progress = new Progress<DownloadProgress>(p =>
            {
                DownloadBar.Value = p.Fraction * 100;
                TaskbarProgress.ReportDownload(this, p.Fraction, ProgressState());

                string speed = p.BytesPerSecond > 0 ? $"{Utils.FormatSize((long)p.BytesPerSecond)}/s" : "--";
                string eta = p.Eta is { } left && left > TimeSpan.Zero ? FormatEta(left) : "--";

                DownloadText.Text =
                    $"{p.Fraction * 100:F1}%  ({Utils.FormatSize(p.BytesCompleted)} / {Utils.FormatSize(p.TotalBytes)})  {speed}  ETA {eta}";
                DownloadDetail.Text =
                    $"{p.FilesCompleted}/{p.TotalFiles} files" +
                    (p.FilesFailed > 0 ? $"  -  {p.FilesFailed} failed" : "");

                UpdateMeters(p);
                SyncActiveRows(p.ActiveFiles);
            });

            DownloadResult? result = null;
            Exception? fatal = null;
            try
            {
                var downloader = new Download();
                result = await downloader.DownloadFilesAsync(
                    request.Assets, request.DownloadUrl, progress, savePath, cancellation.Token,
                    new DownloadOptions { Pause = pause });
            }
            catch (Exception ex)
            {
                fatal = ex;
                Console.WriteLine($"Download aborted: {ex}");
            }
            finally
            {
                cancellation.Dispose();
                cancellation = null;
                isRunning = false;
                pause.Resume();
                TaskbarProgress.EndDownload(this,
                    failed: result == null || (!result.Cancelled && !result.AllSucceeded));

                ActiveDownloads.Clear();
                PauseButton.IsEnabled = false;
                CancelDownloadButton.IsEnabled = true;
                CancelDownloadButton.Content = "Close";
            }

            if (fatal != null)
            {
                HeadingText.Text = "Download failed";
                ActiveFilesEmpty.Text = fatal.Message;
                ActiveFilesEmpty.Visibility = Visibility.Visible;
                ThemedDialog.Show($"The download could not be started.\n\n{fatal.Message}",
                    "Download failed", MessageBoxButton.OK, MessageBoxImage.Error);
                Finished?.Invoke(this, DownloadOutcome.Failed);
                return;
            }

            if (result == null)
            {
                Finished?.Invoke(this, DownloadOutcome.Failed);
                return;
            }

            if (result.Cancelled)
            {
                ThemedDialog.Show("Download cancelled. Finished files were kept, so restarting will resume where it stopped.",
                    "Cancelled", MessageBoxButton.OK, MessageBoxImage.Information);
                Finished?.Invoke(this, DownloadOutcome.Cancelled);
                return;
            }

            if (result.AllSucceeded)
            {
                HeadingText.Text = "Download complete";
                ActiveFilesEmpty.Text = $"All {result.Succeeded} file(s) downloaded and verified.";
                ActiveFilesEmpty.Visibility = Visibility.Visible;
                DownloadBar.Value = 100;

                ThemedDialog.Show($"All {result.Succeeded} file(s) downloaded and verified." +
                                  (result.Skipped > 0 ? $"\n{result.Skipped} were already present." : ""),
                    "Done", MessageBoxButton.OK, MessageBoxImage.Information);
                Finished?.Invoke(this, DownloadOutcome.Completed);
                return;
            }

            HeadingText.Text = "Finished with errors";
            ActiveFilesEmpty.Text = $"{result.Succeeded} completed, {result.Failures.Count} failed. See the console tab.";
            ActiveFilesEmpty.Visibility = Visibility.Visible;

            var sample = string.Join("\n", result.Failures.Take(10).Select(f => $"- {Shorten(f.AssetName)}: {f.Reason}"));
            if (result.Failures.Count > 10)
                sample += $"\n...and {result.Failures.Count - 10} more (see the console tab).";

            ThemedDialog.Show(
                $"{result.Succeeded} file(s) completed, {result.Failures.Count} failed:\n\n{sample}\n\n" +
                "Run the download again with the same folder to retry only what is missing.",
                "Finished with errors", MessageBoxButton.OK, MessageBoxImage.Warning);
            Finished?.Invoke(this, DownloadOutcome.CompletedWithErrors);
        }

        private void CancelDownloadButton_Click(object sender, RoutedEventArgs e)
        {
            if (isRunning)
            {
                RequestCancel();
                return;
            }

            // The run is over and the button now says Close
            Finished?.Invoke(this, DownloadOutcome.Dismissed);
        }

        #region meters
        private void UpdateMeters(DownloadProgress p)
        {
            NetworkRateText.Text = FormatRate(p.Network.BytesPerSecond);
            DiskRateText.Text = FormatRate(p.Disk.BytesPerSecond);

            DrawSparkline(NetworkLine, NetworkCanvas, p.Network);
            DrawSparkline(DiskLine, DiskCanvas, p.Disk);
        }

        private static string FormatRate(double bytesPerSecond) =>
            bytesPerSecond < 1024 ? "idle" : $"{Utils.FormatSize((long)bytesPerSecond)}/s";

        private static void DrawSparkline(Polyline line, Canvas canvas, RateMeter meter)
        {
            double width = canvas.ActualWidth;
            double height = canvas.ActualHeight;
            var history = meter.History;

            // Layout may not have run yet the first time the tab is shown
            if (width <= 1 || height <= 1 || history.Count < 2)
            {
                line.Points = new PointCollection();
                return;
            }

            double peak = meter.Peak * 1.15;
            if (peak <= 0)
            {
                line.Points = new PointCollection();
                return;
            }

            var points = new PointCollection(history.Count);
            double step = width / (history.Count - 1);
            for (int i = 0; i < history.Count; i++)
            {
                double scaled = Math.Clamp(history[i] / peak, 0, 1);
                points.Add(new Point(i * step, height - 1 - scaled * (height - 2)));
            }

            points.Freeze();
            line.Points = points;
        }

        private void ResetMeters()
        {
            NetworkRateText.Text = "idle";
            DiskRateText.Text = "idle";
            NetworkLine.Points = new PointCollection();
            DiskLine.Points = new PointCollection();
        }
        #endregion

        /// Reconciles the visible rows with the downloader's latest snapshot. Rows are matched by
        /// asset name and updated in place so the list does not flicker or lose scroll position
        private void SyncActiveRows(IReadOnlyList<FileProgressSnapshot> files)
        {
            for (int i = ActiveDownloads.Count - 1; i >= 0; i--)
            {
                if (!files.Any(f => f.AssetName == ActiveDownloads[i].Key))
                    ActiveDownloads.RemoveAt(i);
            }

            foreach (var file in files)
            {
                var row = ActiveDownloads.FirstOrDefault(r => r.Key == file.AssetName);
                if (row == null)
                {
                    row = new ActiveDownloadRow(file.AssetName);
                    ActiveDownloads.Add(row);
                }
                row.Update(file);
            }

            ActiveFilesEmpty.Visibility = ActiveDownloads.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private static string FormatEta(TimeSpan span) =>
            span.TotalHours >= 1 ? $"{(int)span.TotalHours}h {span.Minutes:D2}m" :
            span.TotalMinutes >= 1 ? $"{span.Minutes}m {span.Seconds:D2}s" :
            $"{span.Seconds}s";

        private static string Shorten(string path) =>
            path.Length <= 70 ? path : "..." + path[^67..];
    }

    public enum DownloadOutcome
    {
        Completed,
        CompletedWithErrors,
        Cancelled,
        Failed,
        Dismissed,

        /// Could not be picked up from a previous run; the saved session is kept
        RestoreFailed
    }
}
