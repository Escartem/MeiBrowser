using System;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace GUI
{
    public partial class FilterDialog : Window
    {
        private static readonly long[] UnitMultipliers = { 1L << 10, 1L << 20, 1L << 30 };

        public SearchFilter Filter { get; private set; } = new();

        public FilterDialog() : this(new SearchFilter()) { }

        public FilterDialog(SearchFilter current)
        {
            InitializeComponent();
            Load(current);
        }

        private void Load(SearchFilter current)
        {
            TypeSelector.SelectedIndex = current.Type switch
            {
                SearchItemType.FilesOnly => 1,
                SearchItemType.FoldersOnly => 2,
                _ => 0
            };

            // Show each limit in the largest unit that keeps it a whole number
            Show(current.MinSize, MinSizeBox, MinSizeUnit);
            Show(current.MaxSize, MaxSizeBox, MaxSizeUnit);
        }

        private static void Show(long? bytes, TextBox box, ComboBox unit)
        {
            if (bytes is not { } value || value <= 0)
            {
                box.Text = "";
                unit.SelectedIndex = 1; // MB
                return;
            }

            int index = 0;
            for (int i = UnitMultipliers.Length - 1; i >= 0; i--)
            {
                if (value % UnitMultipliers[i] == 0)
                {
                    index = i;
                    break;
                }
            }

            unit.SelectedIndex = index;
            box.Text = (value / (double)UnitMultipliers[index]).ToString("0.##", CultureInfo.CurrentCulture);
        }

        private async void OkButton_Click(object? sender, RoutedEventArgs e)
        {
            var (minOk, min) = await TryRead(MinSizeBox, MinSizeUnit, "at least");
            if (!minOk) return;
            var (maxOk, max) = await TryRead(MaxSizeBox, MaxSizeUnit, "at most");
            if (!maxOk) return;

            if (min.HasValue && max.HasValue && min > max)
            {
                await ThemedDialog.Show("The 'at least' size is bigger than the 'at most' size, so nothing could match.",
                    "Check the sizes", DialogButtons.OK, DialogIcon.Warning, this);
                return;
            }

            Filter = new SearchFilter
            {
                Type = TypeSelector.SelectedIndex switch
                {
                    1 => SearchItemType.FilesOnly,
                    2 => SearchItemType.FoldersOnly,
                    _ => SearchItemType.All
                },
                MinSize = min,
                MaxSize = max
            };

            Close(true);
        }

        private void CancelButton_Click(object? sender, RoutedEventArgs e) => Close(false);

        private async Task<(bool Ok, long? Bytes)> TryRead(TextBox box, ComboBox unit, string label)
        {
            string text = (box.Text ?? "").Trim();
            if (text.Length == 0) return (true, null);

            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) &&
                !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                await ThemedDialog.Show($"'{text}' is not a number, so the '{label}' size cannot be used.",
                    "Check the sizes", DialogButtons.OK, DialogIcon.Warning, this);
                box.Focus();
                box.SelectAll();
                return (false, null);
            }

            if (value < 0)
            {
                await ThemedDialog.Show($"The '{label}' size cannot be negative.",
                    "Check the sizes", DialogButtons.OK, DialogIcon.Warning, this);
                box.Focus();
                box.SelectAll();
                return (false, null);
            }

            if (value == 0) return (true, null);

            int index = Math.Clamp(unit.SelectedIndex, 0, UnitMultipliers.Length - 1);
            return (true, (long)Math.Round(value * UnitMultipliers[index]));
        }

        private void ClearButton_Click(object? sender, RoutedEventArgs e)
        {
            TypeSelector.SelectedIndex = 0;
            MinSizeBox.Text = "";
            MaxSizeBox.Text = "";
            MinSizeUnit.SelectedIndex = 1;
            MaxSizeUnit.SelectedIndex = 1;
        }
    }
}
