using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;

namespace GUI
{
    /// The seven colours a theme file defines. Everything else, Fluent controls and the dock
    /// included, is derived from these
    public sealed record Palette(
        Color Background,
        Color Foreground,
        Color Control,
        Color Border,
        Color Highlight,
        Color Disabled,
        Color DisabledForeground)
    {
        public bool IsLight => Luminance(Background) > 0.5;

        public static double Luminance(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255;
    }

    public sealed class ThemeOption
    {
        public ThemeOption(string name, Palette palette)
        {
            Name = name;
            Palette = palette;
            Swatch = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(palette.Background, 0),
                    new GradientStop(palette.Control, 0.55),
                    new GradientStop(palette.Highlight, 1)
                }
            };
        }

        public string Name { get; }

        public Palette Palette { get; }

        /// Miniature of the theme for the picker: background, control, accent
        public IBrush Swatch { get; }
    }

    public static class AppThemes
    {
        private static readonly string[] Names = { "Dark", "Light", "Brown", "Nord", "Ocean", "Forest", "Sakura" };

        private static readonly Palette Fallback = new(
            Color.Parse("#1E1E1E"), Color.Parse("#E0E0E0"), Color.Parse("#2A2A2A"), Color.Parse("#3A3A3A"),
            Color.Parse("#4A4A4A"), Color.Parse("#1A1A1A"), Color.Parse("#666666"));

        private static List<ThemeOption>? cache;

        public static IReadOnlyList<ThemeOption> All => cache ??= Build();

        public static ThemeOption Default => All[0];

        public static ThemeOption Find(string? name) =>
            All.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) ?? Default;

        private static List<ThemeOption> Build()
        {
            var options = new List<ThemeOption>();

            foreach (var name in Names)
            {
                try
                {
                    var dictionary = (ResourceDictionary)AvaloniaXamlLoader.Load(
                        new Uri($"avares://MeiBrowser/Themes/{name}.axaml"));
                    options.Add(new ThemeOption(name, Read(dictionary)));
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Could not load theme '{name}': {ex.Message}");
                }
            }

            if (options.Count == 0)
                options.Add(new ThemeOption("Dark", Fallback));

            return options;
        }

        private static Palette Read(ResourceDictionary d)
        {
            Color background = ColourOf(d, "WindowBackgroundBrush", "WindowBackgroundColor", Fallback.Background);
            Color foreground = ColourOf(d, "WindowForegroundBrush", "WindowForegroundColor", Fallback.Foreground);
            Color control = ColourOf(d, "ControlBackgroundBrush", null, background);
            Color border = ColourOf(d, "ControlBorderBrush", null, control);
            Color highlight = ColourOf(d, "ControlHighlightBrush", null, border);
            Color disabled = ColourOf(d, "ControlDisabledBrush", null, background);
            Color dim = ColourOf(d, "ControlDisabledForegroundBrush", null, Blend(foreground, background, 0.45));
            return new Palette(background, foreground, control, border, highlight, disabled, dim);
        }

        private static Color ColourOf(ResourceDictionary d, string brushKey, string? colourKey, Color fallback)
        {
            if (d.TryGetResource(brushKey, null, out var b) && b is ISolidColorBrush brush)
                return brush.Color;

            if (colourKey != null && d.TryGetResource(colourKey, null, out var c) && c is Color colour)
                return colour;

            return fallback;
        }

        /// Pushes a theme into the application resources. These sit above the Fluent and Dock
        /// themes in the lookup order, so overriding their keys here restyles every control
        public static void Apply(ThemeOption option)
        {
            var app = Application.Current;
            if (app == null) return;

            var p = option.Palette;
            var r = app.Resources;

            app.RequestedThemeVariant = p.IsLight ? ThemeVariant.Light : ThemeVariant.Dark;

            void Set(string key, Color colour) => r[key] = new ImmutableSolidColorBrush(colour);

            Color text = p.Foreground;
            Color dim = p.DisabledForeground;
            Color hover = p.Border;
            Color pressed = p.Highlight;

            // the app's own keys, used by every view
            r["WindowBackgroundColor"] = p.Background;
            r["WindowForegroundColor"] = p.Foreground;
            Set("WindowBackgroundBrush", p.Background);
            Set("WindowForegroundBrush", p.Foreground);
            Set("ControlBackgroundBrush", p.Control);
            Set("ControlBorderBrush", p.Border);
            Set("ControlHighlightBrush", p.Highlight);
            Set("ControlDisabledBrush", p.Disabled);
            Set("ControlDisabledForegroundBrush", p.DisabledForeground);

            // buttons
            Set("ButtonBackground", p.Control);
            Set("ButtonBackgroundPointerOver", hover);
            Set("ButtonBackgroundPressed", pressed);
            Set("ButtonBackgroundDisabled", p.Disabled);
            Set("ButtonForeground", text);
            Set("ButtonForegroundPointerOver", text);
            Set("ButtonForegroundPressed", text);
            Set("ButtonForegroundDisabled", dim);
            Set("ButtonBorderBrush", p.Border);
            Set("ButtonBorderBrushPointerOver", p.Border);
            Set("ButtonBorderBrushPressed", p.Highlight);
            Set("ButtonBorderBrushDisabled", p.Border);

            // text boxes
            Set("TextControlBackground", p.Control);
            Set("TextControlBackgroundPointerOver", p.Control);
            Set("TextControlBackgroundFocused", p.Control);
            Set("TextControlBackgroundDisabled", p.Disabled);
            Set("TextControlForeground", text);
            Set("TextControlForegroundPointerOver", text);
            Set("TextControlForegroundFocused", text);
            Set("TextControlForegroundDisabled", dim);
            Set("TextControlBorderBrush", p.Border);
            Set("TextControlBorderBrushPointerOver", p.Highlight);
            Set("TextControlBorderBrushFocused", p.Highlight);
            Set("TextControlBorderBrushDisabled", p.Border);
            Set("TextControlPlaceholderForeground", dim);
            Set("TextControlPlaceholderForegroundPointerOver", dim);
            Set("TextControlPlaceholderForegroundFocused", dim);
            Set("TextControlButtonForeground", text);
            Set("TextControlSelectionHighlightColor", p.Highlight);

            // combo boxes and their drop downs
            Set("ComboBoxBackground", p.Control);
            Set("ComboBoxBackgroundPointerOver", hover);
            Set("ComboBoxBackgroundPressed", hover);
            Set("ComboBoxBackgroundDisabled", p.Disabled);
            Set("ComboBoxBackgroundFocused", p.Control);
            Set("ComboBoxForeground", text);
            Set("ComboBoxForegroundDisabled", dim);
            Set("ComboBoxForegroundFocused", text);
            Set("ComboBoxBorderBrush", p.Border);
            Set("ComboBoxBorderBrushPointerOver", p.Highlight);
            Set("ComboBoxBorderBrushPressed", p.Highlight);
            Set("ComboBoxBorderBrushDisabled", p.Border);
            Set("ComboBoxDropDownBackground", p.Control);
            Set("ComboBoxDropDownBorderBrush", p.Border);
            Set("ComboBoxDropDownGlyphForeground", text);
            Set("ComboBoxDropDownGlyphForegroundDisabled", dim);
            Set("ComboBoxItemForeground", text);
            Set("ComboBoxItemForegroundPointerOver", text);
            Set("ComboBoxItemForegroundSelected", text);
            Set("ComboBoxItemForegroundSelectedPointerOver", text);
            Set("ComboBoxItemBackgroundPointerOver", hover);
            Set("ComboBoxItemBackgroundPressed", pressed);
            Set("ComboBoxItemBackgroundSelected", pressed);
            Set("ComboBoxItemBackgroundSelectedPointerOver", pressed);
            Set("ComboBoxItemBackgroundSelectedPressed", pressed);

            // check boxes follow the theme instead of the system accent colour
            Set("CheckBoxForegroundUnchecked", text);
            Set("CheckBoxForegroundChecked", text);
            Set("CheckBoxForegroundUncheckedPointerOver", text);
            Set("CheckBoxForegroundCheckedPointerOver", text);
            Set("CheckBoxCheckBackgroundFillUnchecked", p.Control);
            Set("CheckBoxCheckBackgroundFillUncheckedPointerOver", hover);
            Set("CheckBoxCheckBackgroundStrokeUnchecked", p.Highlight);
            Set("CheckBoxCheckBackgroundStrokeUncheckedPointerOver", p.Highlight);
            Set("CheckBoxCheckBackgroundFillChecked", p.Highlight);
            Set("CheckBoxCheckBackgroundFillCheckedPointerOver", p.Highlight);
            Set("CheckBoxCheckBackgroundFillCheckedPressed", p.Border);
            Set("CheckBoxCheckBackgroundStrokeChecked", p.Highlight);
            Set("CheckBoxCheckBackgroundStrokeCheckedPointerOver", p.Highlight);
            Set("CheckBoxCheckGlyphForegroundChecked", text);
            Set("CheckBoxCheckGlyphForegroundCheckedPointerOver", text);
            Set("CheckBoxForegroundUncheckedDisabled", dim);
            Set("CheckBoxForegroundCheckedDisabled", dim);

            // tree rows: hover only, selection is drawn by the file tree itself
            Set("TreeViewItemForeground", text);
            Set("TreeViewItemForegroundPointerOver", text);
            Set("TreeViewItemForegroundSelected", text);
            Set("TreeViewItemForegroundSelectedPointerOver", text);
            Set("TreeViewItemBackgroundPointerOver", p.Control);
            Set("TreeViewItemBackgroundSelected", p.Control);
            Set("TreeViewItemBackgroundSelectedPointerOver", p.Control);
            Set("TreeViewItemBackgroundPressed", p.Control);

            // context menus, the dock's tab menus included
            Set("MenuFlyoutPresenterBackground", p.Control);
            Set("MenuFlyoutPresenterBorderBrush", p.Border);
            Set("MenuFlyoutItemForeground", text);
            Set("MenuFlyoutItemForegroundPointerOver", text);
            Set("MenuFlyoutItemForegroundPressed", text);
            Set("MenuFlyoutItemForegroundDisabled", dim);
            Set("MenuFlyoutItemBackgroundPointerOver", p.Highlight);
            Set("MenuFlyoutItemBackgroundPressed", p.Highlight);

            Set("ToolTipBackground", p.Control);
            Set("ToolTipForeground", text);
            Set("ToolTipBorderBrush", p.Border);

            ApplyDock(p);
            WindowChrome.ApplyAll();
        }

        /// The dock reads its own set of keys, mapped the same way the WPF VS2013 theme was
        private static void ApplyDock(Palette p)
        {
            var r = Application.Current!.Resources;
            void Set(string key, Color colour) => r[key] = new ImmutableSolidColorBrush(colour);

            Color text = p.Foreground;
            Color dim = p.DisabledForeground;

            // the well behind everything
            Set("DockThemeBackgroundBrush", p.Background);
            Set("DockThemeForegroundBrush", text);
            Set("DockThemeControlBackgroundBrush", p.Control);
            Set("DockThemeBorderLowBrush", p.Border);
            Set("DockThemeAccentBrush", p.Highlight);
            Set("DockSurfaceWorkbenchBrush", p.Background);
            Set("DockSurfaceEditorBrush", p.Background);
            Set("DockSurfacePanelBrush", p.Background);
            Set("DockSurfaceSidebarBrush", p.Background);
            Set("DockSurfaceHeaderBrush", p.Control);
            Set("DockSurfaceHeaderActiveBrush", p.Control);
            Set("DockBorderSubtleBrush", p.Border);
            Set("DockBorderStrongBrush", p.Border);
            Set("DockSeparatorBrush", p.Border);
            Set("DockDocumentContentBorderBrush", p.Border);

            // tabs
            Set("DockDocumentTabStripBackgroundBrush", p.Background);
            Set("DockTabBackgroundBrush", p.Control);
            Set("DockTabForegroundBrush", dim);
            Set("DockTabHoverBackgroundBrush", p.Border);
            Set("DockTabActiveBackgroundBrush", p.Highlight);
            Set("DockTabActiveForegroundBrush", text);
            Set("DockTabSelectedForegroundBrush", text);
            Set("DockTabActiveIndicatorBrush", p.Highlight);
            Set("DockTabCloseHoverBackgroundBrush", p.Border);
            Set("DockDocumentTabSelectedForegroundBrush", text);
            Set("DockDocumentTabPointerOverForegroundBrush", text);
            Set("DockDocumentTabCloseSelectedForegroundBrush", text);
            Set("DockDocumentTabClosePointerOverForegroundBrush", text);

            // tool (console) chrome
            Set("DockChromeButtonForegroundBrush", text);
            Set("DockChromeButtonHoverBackgroundBrush", p.Border);
            Set("DockChromeButtonPressedBackgroundBrush", p.Highlight);
            Set("DockChromeGripBrush", p.Border);
            Set("DockToolChromeIconBrush", text);

            // panes torn off into their own windows
            Set("DockWindowChromeBackgroundBrush", p.Background);
            Set("DockWindowChromeBorderBrush", p.Border);
            Set("DockWindowChromeForegroundBrush", text);
            Set("DockWindowChromeTitleBarBackgroundBrush", p.Control);

            // splitters and the docking hints shown while dragging a pane
            Set("DockSplitterIdleBrush", p.Border);
            Set("DockSplitterHoverBrush", p.Highlight);
            Set("DockSplitterDragBrush", p.Highlight);
            Set("DockTargetIndicatorBrush", WithAlpha(p.Highlight, 0.35));
            Set("DockSelectorOverlayBackdropBrush", WithAlpha(p.Background, 0.6));
        }

        private static Color Blend(Color a, Color b, double weightOfB)
        {
            byte Channel(byte x, byte y) => (byte)Math.Clamp(x * (1 - weightOfB) + y * weightOfB, 0, 255);
            return Color.FromRgb(Channel(a.R, b.R), Channel(a.G, b.G), Channel(a.B, b.B));
        }

        private static Color WithAlpha(Color c, double alpha) =>
            Color.FromArgb((byte)Math.Clamp(alpha * 255, 0, 255), c.R, c.G, c.B);
    }
}
