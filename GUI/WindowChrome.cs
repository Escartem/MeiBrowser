using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Styling;

namespace GUI
{
    /// Matches the native title bar to the theme on Windows, which DarkNet used to do.
    /// Other platforms draw their own decorations, so this does nothing there
    internal static class WindowChrome
    {
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int WM_NCACTIVATE = 0x0086;

        /// Hooks every window the app opens, floating dock windows included
        public static void Install()
        {
            if (!OperatingSystem.IsWindows()) return;

            Control.LoadedEvent.AddClassHandler<Window>((window, _) => Apply(window));
        }

        /// Reapplies to every open window, after a theme change
        public static void ApplyAll()
        {
            if (!OperatingSystem.IsWindows()) return;

            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                foreach (var window in desktop.Windows)
                    Apply(window);
            }
        }

        private static void Apply(Window window)
        {
            var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle == IntPtr.Zero) return;

            int dark = Application.Current?.ActualThemeVariant == ThemeVariant.Light ? 0 : 1;
            try
            {
                if (DwmSetWindowAttribute(handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int)) != 0)
                    return;

                // Windows 10 only repaints the bar on the next activation change, so fake one
                SendMessage(handle, WM_NCACTIVATE, IntPtr.Zero, IntPtr.Zero);
                SendMessage(handle, WM_NCACTIVATE, window.IsActive ? 1 : 0, IntPtr.Zero);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                // Very old Windows, the bar just stays light
            }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
    }
}
