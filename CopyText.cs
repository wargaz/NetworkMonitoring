using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace NetworkMonitoring;

/// <summary>
/// Clicking any piece of text copies it and shows a short toast.
/// Text inside buttons, menus, input boxes and icons is left alone.
/// Set CopyText.IsEnabled="False" on an element to turn it off for everything inside it.
/// </summary>
public static class CopyText
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(CopyText),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetIsEnabled(DependencyObject o) => (bool)o.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject o, bool value) => o.SetValue(IsEnabledProperty, value);

    static TextBlock? pressed;
    static Point pressedAt;

    public static void Register()
    {
        EventManager.RegisterClassHandler(typeof(TextBlock), UIElement.MouseEnterEvent, new MouseEventHandler(OnEnter));
        EventManager.RegisterClassHandler(typeof(TextBlock), UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnDown), true);
        EventManager.RegisterClassHandler(typeof(TextBlock), UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnUp), true);
    }

    static void OnEnter(object sender, MouseEventArgs e)
    {
        var tb = (TextBlock)sender;
        if (tb.ReadLocalValue(FrameworkElement.CursorProperty) == DependencyProperty.UnsetValue && CanCopy(tb))
            tb.Cursor = Cursors.Hand;
    }

    static void OnDown(object sender, MouseButtonEventArgs e)
    {
        // A real click usually comes from the Run inside the TextBlock, so the source is not checked.
        // The event tunnels from the outside in, so the innermost TextBlock is the one that stays.
        pressed = (TextBlock)sender;
        pressedAt = e.GetPosition(pressed);
    }

    static void OnUp(object sender, MouseButtonEventArgs e)
    {
        var tb = (TextBlock)sender;
        if (tb != pressed) return;
        pressed = null;
        var moved = e.GetPosition(tb) - pressedAt;
        if (Math.Abs(moved.X) > 4 || Math.Abs(moved.Y) > 4) return;
        if (!CanCopy(tb)) return;
        Copy(TextOf(tb), tb);
    }

    static bool CanCopy(TextBlock tb)
    {
        if (!GetIsEnabled(tb) || string.IsNullOrWhiteSpace(TextOf(tb))) return false;
        if (tb.FontFamily.Source.Contains("Icons") || tb.FontFamily.Source.Contains("Symbol")) return false;

        // Text that is part of a control does what the control does.
        for (DependencyObject? o = tb; o != null; o = Parent(o))
        {
            if (o is ButtonBase or MenuItem or ComboBox or TextBoxBase or ScrollBar or ToolTip or TabItem)
            return false;
        }
        return true;
    }

    // Text set through <Run> pieces is not in TextBlock.Text, so read the content instead.
    static string TextOf(TextBlock tb) =>
        (tb.Inlines.Count > 0 ? new TextRange(tb.ContentStart, tb.ContentEnd).Text : tb.Text).Trim();

    static DependencyObject? Parent(DependencyObject o) =>
        o is Visual ? VisualTreeHelper.GetParent(o) ?? LogicalTreeHelper.GetParent(o) : LogicalTreeHelper.GetParent(o);

    /// <summary>Copies the text and shows a toast in the window that holds the element.</summary>
    public static void Copy(string text, DependencyObject? from = null)
    {
        if (string.IsNullOrEmpty(text)) return;
        var window = (from != null ? Window.GetWindow(from) : null) ?? Application.Current.MainWindow;
        try
        {
            Clipboard.SetText(text);
            Toast.Show(window, "Copied", Preview(text));
        }
        catch
        {
            Toast.Show(window, "Could not copy to the clipboard", null, isError: true);
        }
    }

    static string Preview(string text)
    {
        var line = text.ReplaceLineEndings(" ");
        return line.Length > 60 ? line[..57] + "…" : line;
    }
}

/// <summary>A small message near the bottom of a window that fades away by itself.</summary>
public static class Toast
{
    static Popup? current;
    static DispatcherTimer? timer;

    public static void Show(Window? window, string title, string? detail, bool isError = false)
    {
        if (window?.Content is not UIElement target) return;
        current?.SetCurrentValue(Popup.IsOpenProperty, false);
        timer?.Stop();

        var text = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 420 };
        text.Inlines.Add(new Run(title) { FontWeight = FontWeights.SemiBold });
        if (!string.IsNullOrEmpty(detail))
        {
            var run = new Run("   " + detail);
            run.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorSecondaryBrush");
            text.Inlines.Add(run);
        }
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");

        var icon = new TextBlock { Text = ((char)(isError ? 0xE783 : 0xE73E)).ToString(), FontSize = 14, Margin = new Thickness(0, 1, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        icon.SetResourceReference(TextBlock.ForegroundProperty, isError ? "SystemFillColorCriticalBrush" : "SystemFillColorSuccessBrush");

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(icon);
        row.Children.Add(text);

        var border = new Border
        {
            Child = row,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 9, 16, 9),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(12),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.25 },
        };
        border.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorTertiaryBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorFlyoutBrush");

        var popup = new Popup
        {
            Child = border,
            AllowsTransparency = true,
            PlacementTarget = target,
            Placement = PlacementMode.Custom,
            StaysOpen = true,
            IsHitTestVisible = false,
            PopupAnimation = PopupAnimation.Fade,
        };
        popup.CustomPopupPlacementCallback = (size, targetSize, _) =>
            [new CustomPopupPlacement(new Point((targetSize.Width - size.Width) / 2, targetSize.Height - size.Height - 16), PopupPrimaryAxis.None)];

        // Close it if the window moves away or hides.
        void Close(object? s, EventArgs e) => popup.IsOpen = false;
        window.LocationChanged += Close;
        window.Deactivated += Close;
        popup.Closed += (_, _) => { window.LocationChanged -= Close; window.Deactivated -= Close; };

        current = popup;
        popup.IsOpen = true;

        timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.8) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(250));
            fade.Completed += (_, _) => popup.IsOpen = false;
            border.BeginAnimation(UIElement.OpacityProperty, fade);
        };
        timer.Start();
    }
}
