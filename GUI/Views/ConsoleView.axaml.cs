using System;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace GUI.Views
{
    public partial class ConsoleView : UserControl
    {
        private const int MaxChars = 400_000;

        private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(200) };

        public ConsoleView()
        {
            InitializeComponent();
            refresh.Tick += Refresh_Tick;

            // The dock detaches and reattaches the view whenever its pane is moved or floated
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        private void OnLoaded(object? sender, RoutedEventArgs e)
        {
            Output.Text = ConsoleLog.Instance.TakeSnapshot();
            ScrollIfFollowing();

            ConsoleLog.Instance.Cleared += OnLogCleared;
            refresh.Start();
        }

        private void OnUnloaded(object? sender, RoutedEventArgs e)
        {
            refresh.Stop();
            ConsoleLog.Instance.Cleared -= OnLogCleared;
        }

        private void OnLogCleared() => Dispatcher.UIThread.Post(() => Output.Text = "");

        private void Refresh_Tick(object? sender, EventArgs e)
        {
            string text = ConsoleLog.Instance.DrainPending();
            if (text.Length == 0) return;

            string current = (Output.Text ?? "") + text;

            // Keep the box itself bounded
            if (current.Length > MaxChars)
                current = current[^(MaxChars / 2)..];

            Output.Text = current;
            ScrollIfFollowing();
        }

        private void ScrollIfFollowing()
        {
            if (AutoScroll.IsChecked == true)
                Output.CaretIndex = Output.Text?.Length ?? 0;
        }

        private void ClearButton_Click(object? sender, RoutedEventArgs e) => ConsoleLog.Instance.Clear();

        private async void CopyButton_Click(object? sender, RoutedEventArgs e)
        {
            try
            {
                var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
                if (clipboard != null)
                    await clipboard.SetTextAsync(Output.Text ?? "");
            }
            catch (Exception ex)
            {
                // The clipboard can be locked by another process
                Console.WriteLine($"Could not copy the log: {ex.Message}");
            }
        }
    }
}
