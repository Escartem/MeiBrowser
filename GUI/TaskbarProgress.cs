using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Shell;

namespace GUI
{
    internal static class TaskbarProgress
    {
        private static TaskbarItemInfo? Info
        {
            get
            {
                var main = Application.Current?.MainWindow;
                if (main == null) return null;

                // A window built without one in XAML still needs somewhere to put the state
                return main.TaskbarItemInfo ??= new TaskbarItemInfo();
            }
        }

        /// Every download that currently owns a slice of the taskbar button, keyed by its view
        private static readonly Dictionary<object, (double Fraction, TaskbarItemProgressState State)> downloads = new();

        public static bool DownloadActive => downloads.Count > 0;

        #region downloads
        /// Adds or updates one download's contribution. All of them share the single taskbar
        /// button, so it shows their average, paused only when all of them are
        public static void ReportDownload(object key, double fraction,
            TaskbarItemProgressState state = TaskbarItemProgressState.Normal)
        {
            downloads[key] = (Math.Clamp(fraction, 0, 1), state);
            ApplyAggregate();
        }

        /// Ends one download. With failed set and nothing else running, the button is left red
        /// until something else takes it over
        public static void EndDownload(object key, bool failed = false)
        {
            if (!downloads.Remove(key)) return;

            if (downloads.Count > 0)
                ApplyAggregate();
            else if (failed)
                Apply(TaskbarItemProgressState.Error, 1);
            else
                Apply(TaskbarItemProgressState.None, 0);
        }

        private static void ApplyAggregate()
        {
            if (downloads.Count == 0) return;

            double fraction = downloads.Values.Average(d => d.Fraction);

            var state = downloads.Values.All(d => d.State == TaskbarItemProgressState.Paused)
                ? TaskbarItemProgressState.Paused
                : TaskbarItemProgressState.Normal;

            Apply(state, fraction);
        }
        #endregion

        #region non-download
        public static void Indeterminate()
        {
            if (DownloadActive) return;
            Apply(TaskbarItemProgressState.Indeterminate, 0);
        }

        public static void Set(double fraction)
        {
            if (DownloadActive) return;
            Apply(TaskbarItemProgressState.Normal, Math.Clamp(fraction, 0, 1));
        }

        public static void Clear()
        {
            if (DownloadActive) return;
            Apply(TaskbarItemProgressState.None, 0);
        }
        #endregion

        private static void Apply(TaskbarItemProgressState state, double value)
        {
            var info = Info;
            if (info == null) return;

            void Assign()
            {
                info.ProgressState = state;
                info.ProgressValue = value;
            }

            // Callers may be on a worker thread but the taskbar item lives on the UI thread
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
                Assign();
            else
                dispatcher.Invoke(Assign);
        }
    }
}
