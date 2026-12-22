using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ScreenTranslate.Core;
using ScreenTranslate.Core.Imaging;
using ScreenTranslate.Core.Layout;
using TextBlock = System.Windows.Controls.TextBlock;

namespace ScreenTranslate.App;

/// <summary>
/// Transparent, click-through window covering one monitor. Everything on it is positioned in physical pixels
/// relative to that monitor, which is also the coordinate system of the captured image.
/// </summary>
internal sealed class OverlayWindow : Window
{
    private static readonly FontFamily Korean = new("Malgun Gothic, Segoe UI");

    // The middle of Korean letters below the middle of their line, as a share of the font size. Depends on the font.
    private static readonly double LetterDrop = MeasureLetterDrop();

    private readonly PixelRect _monitor;
    private readonly Canvas _canvas = new();
    private readonly List<(TranslatedBlock Block, Rect Area, UIElement Label)> _blocks = [];
    private readonly Border _original;
    private readonly TextBlock _originalText;
    private readonly Border _status;
    private readonly TextBlock _statusText;
    private readonly DispatcherTimer _hover;

    public OverlayWindow(PixelRect monitor)
    {
        _monitor = monitor;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Title = "화면 번역";
        Content = _canvas;

        (_original, _originalText) = Bubble(Color.FromRgb(32, 32, 32), 15);
        (_status, _statusText) = Bubble(Color.FromRgb(0, 90, 158), 15);
        Panel.SetZIndex(_original, 2);
        Panel.SetZIndex(_status, 1);

        _hover = new DispatcherTimer(TimeSpan.FromMilliseconds(80), DispatcherPriority.Background, (_, _) => UpdateHover(), Dispatcher);
        Closed += (_, _) => _hover.Stop();
    }

    public TranslatedBlock? Hovered { get; private set; }

    public IReadOnlyList<TranslatedBlock> Shown => _blocks.ConvertAll(b => b.Block);

    /// <summary>Whether screen captures, our own included, see what is behind this window instead of the window.</summary>
    public bool IsHiddenFromCapture { get; private set; }

    public void SetHiddenFromCapture(bool hidden)
    {
        bool done = Native.SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, hidden ? Native.WdaExcludeFromCapture : Native.WdaNone);
        IsHiddenFromCapture = hidden && done;
        if (!done) Log.Write($"SetWindowDisplayAffinity failed: {System.Runtime.InteropServices.Marshal.GetLastPInvokeError()}");
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        nint handle = new WindowInteropHelper(this).Handle;
        Native.SetWindowLongPtr(handle, Native.GwlExStyle, Native.GetWindowLongPtr(handle, Native.GwlExStyle)
            | Native.WsExTransparent | Native.WsExLayered | Native.WsExToolWindow | Native.WsExNoActivate);
        SetHiddenFromCapture(true);
    }

    /// <summary>Shows the window exactly over its monitor, whatever scaling that monitor uses.</summary>
    public void ShowOnMonitor()
    {
        Show();
        // The first call may move the window to a monitor with another DPI, which makes WPF resize it; the second settles it.
        for (int i = 0; i < 2; i++)
            Native.SetWindowPos(new WindowInteropHelper(this).Handle, Native.HwndTopmost,
                _monitor.X, _monitor.Y, _monitor.Width, _monitor.Height, Native.SwpNoActivate | Native.SwpShowWindow);
        ApplyScale(VisualTreeHelper.GetDpi(this));
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        ApplyScale(newDpi);
    }

    private void ApplyScale(DpiScale dpi) => _canvas.LayoutTransform = new ScaleTransform(1 / dpi.DpiScaleX, 1 / dpi.DpiScaleY);

    public void Replace(TranslatedBlock? old, TranslatedBlock? now)
    {
        if (old is not null) Remove(old);
        if (now is not null) Add(now);
    }

    private void Add(TranslatedBlock block)
    {
        var (background, foreground, _) = block.Appearance;
        var (x, y, textY, fit) = block.Fit(Measure, LetterDrop);

        var text = Label(block.Korean, fit.FontSize);
        text.Foreground = Brush(foreground);
        text.Width = fit.Width;
        Canvas.SetTop(text, textY - y);
        text.TextAlignment = block.Centred ? TextAlignment.Center : TextAlignment.Left;
        var label = new Canvas { Background = Brush(background), Width = fit.Width, Height = fit.Height };
        label.Children.Add(text);
        Place(label, x, y);
        _blocks.Add((block, new Rect(x, y, fit.Width, fit.Height), label));
    }

    private void Remove(TranslatedBlock block)
    {
        int index = _blocks.FindIndex(b => ReferenceEquals(b.Block, block));
        if (index < 0) return;
        _canvas.Children.Remove(_blocks[index].Label);
        _blocks.RemoveAt(index);
    }

    public void SetStatus(string? message)
    {
        _status.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        if (message is null) return;
        _statusText.Text = message;
        _status.Measure(new Size(_monitor.Width, _monitor.Height));
        Canvas.SetLeft(_status, _monitor.Width - _status.DesiredSize.Width - 24);
        Canvas.SetTop(_status, 24);
    }

    private void UpdateHover()
    {
        Native.GetCursorPos(out var p);
        var point = new Point(p.X - _monitor.X, p.Y - _monitor.Y);
        int index = _blocks.FindLastIndex(b => b.Area.Contains(point));
        var hovered = index < 0 ? null : _blocks[index].Block;
        if (ReferenceEquals(hovered, Hovered)) return;
        Hovered = hovered;
        _original.Visibility = hovered is null ? Visibility.Collapsed : Visibility.Visible;
        if (hovered is null) return;

        var area = _blocks[index].Area;
        _originalText.Text = hovered.Original;
        _original.Measure(new Size(Math.Min(700, _monitor.Width), _monitor.Height));
        var size = _original.DesiredSize;
        double below = area.Bottom + 6;
        Canvas.SetLeft(_original, Math.Clamp(area.X, 0, Math.Max(0, _monitor.Width - size.Width)));
        Canvas.SetTop(_original, below + size.Height <= _monitor.Height ? below : Math.Max(0, area.Y - 6 - size.Height));
    }

    private (Border, TextBlock) Bubble(Color colour, double fontSize)
    {
        var text = Label("", fontSize);
        text.Foreground = Brushes.White;
        var border = new Border
        {
            Background = new SolidColorBrush(colour), CornerRadius = new CornerRadius(5), Padding = new Thickness(9, 5, 9, 6),
            MaxWidth = 700, Child = text, Visibility = Visibility.Collapsed,
        };
        _canvas.Children.Add(border);
        return (border, text);
    }

    private void Place(UIElement element, double x, double y)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        _canvas.Children.Add(element);
    }

    private static TextBlock Label(string text, double fontSize) => new()
    {
        Text = text, FontFamily = Korean, FontSize = fontSize, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(2, 0, 2, 0),
    };

    private static TextSize Measure(string text, double fontSize, double maxWidth)
    {
        var label = Label(text, fontSize);
        label.Measure(new Size(maxWidth, double.PositiveInfinity));
        return new TextSize(label.DesiredSize.Width, label.DesiredSize.Height);
    }

    private static double MeasureLetterDrop()
    {
        const double size = 100;
        var text = new FormattedText("한글", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(Korean, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), size, Brushes.Black, 1);
        var letters = text.BuildGeometry(new Point()).Bounds;
        return (letters.Top + letters.Bottom - text.Height) / 2 / size;
    }

    private static SolidColorBrush Brush(Rgb c) => new(Color.FromRgb(c.R, c.G, c.B));
}
