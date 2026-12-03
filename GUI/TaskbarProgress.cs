using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia.Threading;

namespace GUI
{
    public enum TaskbarState
    {
        None = 0,
        Indeterminate = 0x1,
        Normal = 0x2,
        Error = 0x4,
        Paused = 0x8
    }

    /// Progress on the taskbar button. Only Windows has one, everywhere else this does nothing
    internal static class TaskbarProgress
    {
        /// Every download that currently owns a slice of the taskbar button, keyed by its view
        private static readonly Dictionary<object, (double Fraction, TaskbarState State)> downloads = new();

        public static bool DownloadActive => downloads.Count > 0;

        #region downloads
        /// Adds or updates one download's contribution. All of them share the single taskbar
        /// button, so it shows their average, paused only when all of them are
        public static void ReportDownload(object key, double fraction, TaskbarState state = TaskbarState.Normal)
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
                Apply(TaskbarState.Error, 1);
            else
                Apply(TaskbarState.None, 0);
        }

        private static void ApplyAggregate()
        {
            if (downloads.Count == 0) return;

            double fraction = downloads.Values.Average(d => d.Fraction);

            var state = downloads.Values.All(d => d.State == TaskbarState.Paused)
                ? TaskbarState.Paused
                : TaskbarState.Normal;

            Apply(state, fraction);
        }
        #endregion

        #region non-download
        public static void Indeterminate()
        {
            if (DownloadActive) return;
            Apply(TaskbarState.Indeterminate, 0);
        }

        public static void Set(double fraction)
        {
            if (DownloadActive) return;
            Apply(TaskbarState.Normal, Math.Clamp(fraction, 0, 1));
        }

        public static void Clear()
        {
            if (DownloadActive) return;
            Apply(TaskbarState.None, 0);
        }
        #endregion

        private static void Apply(TaskbarState state, double value)
        {
            if (!OperatingSystem.IsWindows()) return;

            // Callers may be on a worker thread but the window lives on the UI thread
            if (Dispatcher.UIThread.CheckAccess())
                Native.Apply(state, value);
            else
                Dispatcher.UIThread.Post(() => Native.Apply(state, value));
        }

        private static class Native
        {
            private static ITaskbarList3? taskbar;
            private static bool unavailable;

            public static void Apply(TaskbarState state, double value)
            {
                if (unavailable) return;

                var handle = App.MainWindow?.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
                if (handle == IntPtr.Zero) return;

                try
                {
                    if (taskbar == null)
                    {
                        taskbar = (ITaskbarList3)new TaskbarInstance();
                        taskbar.HrInit();
                    }

                    taskbar.SetProgressState(handle, state);
                    if (state is TaskbarState.Normal or TaskbarState.Paused or TaskbarState.Error)
                        taskbar.SetProgressValue(handle, (ulong)(value * 1000), 1000);
                }
                catch (Exception ex)
                {
                    // Explorer replacements and stripped down systems may not have it
                    unavailable = true;
                    Console.WriteLine($"Taskbar progress is not available: {ex.Message}");
                }
            }

            [ComImport]
            [Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
            [ClassInterface(ClassInterfaceType.None)]
            private class TaskbarInstance { }

            [ComImport]
            [Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf")]
            [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface ITaskbarList3
            {
                // ITaskbarList
                void HrInit();
                void AddTab(IntPtr hwnd);
                void DeleteTab(IntPtr hwnd);
                void ActivateTab(IntPtr hwnd);
                void SetActiveAlt(IntPtr hwnd);

                // ITaskbarList2
                void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);

                // ITaskbarList3, only the progress part is used
                void SetProgressValue(IntPtr hwnd, ulong completed, ulong total);
                void SetProgressState(IntPtr hwnd, TaskbarState state);
            }
        }
    }
}
