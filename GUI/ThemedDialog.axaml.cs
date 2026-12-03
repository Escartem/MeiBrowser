using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace GUI
{
    public enum DialogButtons { OK, OKCancel, YesNo, YesNoCancel }

    public enum DialogIcon { None, Information, Question, Warning, Error }

    public enum DialogResult { None, OK, Cancel, Yes, No }

    public partial class ThemedDialog : Window
    {
        private DialogResult result = DialogResult.None;

        /// What closing the window without a button counts as
        private DialogResult cancelResult = DialogResult.None;

        public ThemedDialog()
        {
            InitializeComponent();
        }

        public static async Task<DialogResult> Show(
            string message,
            string title = "",
            DialogButtons buttons = DialogButtons.OK,
            DialogIcon icon = DialogIcon.None,
            Window? owner = null)
        {
            var dialog = new ThemedDialog
            {
                Title = string.IsNullOrEmpty(title) ? " " : title
            };
            dialog.MessageText.Text = message;
            dialog.ApplyIcon(icon);
            dialog.BuildButtons(buttons);

            owner ??= App.ActiveWindow;
            if (owner != null && !ReferenceEquals(owner, dialog))
            {
                await dialog.ShowDialog(owner);
            }
            else
            {
                // Nothing to be modal to yet (startup), so just wait for it to close
                var closed = new TaskCompletionSource();
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                dialog.Closed += (_, _) => closed.TrySetResult();
                dialog.Show();
                await closed.Task;
            }

            return dialog.result == DialogResult.None ? dialog.cancelResult : dialog.result;
        }

        private void ApplyIcon(DialogIcon icon)
        {
            (string glyph, Color colour) = icon switch
            {
                DialogIcon.Error => ("!", Color.FromRgb(0xE0, 0x52, 0x52)),
                DialogIcon.Warning => ("!", Color.FromRgb(0xE0, 0xA0, 0x50)),
                DialogIcon.Question => ("?", Color.FromRgb(0x4C, 0x9A, 0xFF)),
                DialogIcon.Information => ("i", Color.FromRgb(0x4C, 0x9A, 0xFF)),
                _ => ("", Colors.Transparent)
            };

            if (glyph.Length == 0)
            {
                IconBadge.IsVisible = false;
                return;
            }

            IconBadge.IsVisible = true;
            IconBadge.Background = new SolidColorBrush(colour);
            IconGlyph.Text = glyph;
        }

        private void BuildButtons(DialogButtons buttons)
        {
            switch (buttons)
            {
                case DialogButtons.OKCancel:
                    AddButton("OK", DialogResult.OK, isDefault: true);
                    AddButton("Cancel", DialogResult.Cancel, isCancel: true);
                    break;

                case DialogButtons.YesNo:
                    AddButton("Yes", DialogResult.Yes, isDefault: true);
                    AddButton("No", DialogResult.No, isCancel: true);
                    break;

                case DialogButtons.YesNoCancel:
                    AddButton("Yes", DialogResult.Yes, isDefault: true);
                    AddButton("No", DialogResult.No);
                    AddButton("Cancel", DialogResult.Cancel, isCancel: true);
                    break;

                default:
                    AddButton("OK", DialogResult.OK, isDefault: true, isCancel: true);
                    break;
            }
        }

        private void AddButton(string caption, DialogResult value, bool isDefault = false, bool isCancel = false)
        {
            var button = new Button
            {
                Content = caption,
                MinWidth = 88,
                Height = 28,
                Margin = new Thickness(8, 0, 0, 0),
                IsDefault = isDefault,
                IsCancel = isCancel
            };

            button.Click += (_, _) =>
            {
                result = value;
                Close();
            };

            ButtonPanel.Children.Add(button);

            if (isCancel)
                cancelResult = value;
        }
    }
}
