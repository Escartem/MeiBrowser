using System;
using Avalonia;

namespace GUI
{
    internal static class Program
    {
        // STA keeps the Windows file pickers and the taskbar COM object happy
        [STAThread]
        public static void Main(string[] args)
        {
            ConsoleLog.Install();

            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }

        public static AppBuilder BuildAvaloniaApp() =>
            AppBuilder.Configure<App>()
                .UsePlatformDetect()
                .LogToTrace();
    }
}
