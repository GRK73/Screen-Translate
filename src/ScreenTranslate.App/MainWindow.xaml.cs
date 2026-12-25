using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using ScreenTranslate.Core;
using ScreenTranslate.Core.Models;
using ScreenTranslate.Core.Translation;
using Forms = System.Windows.Forms;

namespace ScreenTranslate.App;

public partial class MainWindow : Window
{
    private const int ToggleHotkey = 1, ReportHotkey = 2, QuitHotkey = 3;

    private readonly Settings _settings = Settings.Load();
    private readonly Engine _engine = new(Path.Combine(Settings.Folder, "models"));
    private readonly FeedbackLog _feedback = new(Path.Combine(Settings.Folder, "feedback.jsonl"));
    private readonly Forms.NotifyIcon _tray;
    private OverlaySession? _session;
    private nint _handle;
    private bool _ready, _quitting;

    public MainWindow()
    {
        InitializeComponent();
        ModelBox.ItemsSource = ModelCatalog.Translation;
        ModelBox.SelectedItem = ModelCatalog.Translation.FirstOrDefault(m => m.Id == _settings.TranslationModel) ?? ModelCatalog.DefaultTranslation;
        GpuBox.IsChecked = _settings.UseGpu;

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("창 열기", null, (_, _) => Restore());
        menu.Items.Add("끝내기", null, (_, _) => Quit());
        _tray = new Forms.NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Application, Text = "화면 번역기", Visible = true, ContextMenuStrip = menu,
        };
        _tray.DoubleClick += (_, _) => Restore();

        _engine.FallingBack += reason => Dispatcher.InvokeAsync(() =>
        {
            string why = reason is TranslatorTooSlowException ? "그래픽카드가 느려져서" : "그래픽카드에 오류가 나서";
            StatusText.Text = $"{why} CPU로 바꿨습니다. 설정을 바꾸거나 다시 켜면 속도를 새로 비교합니다.";
            _session?.ShowProgress($"{why} CPU로 이어서 번역 중...");
        });

        Loaded += async (_, _) => await LoadEngineAsync();
        Closing += (_, e) =>
        {
            if (_quitting) return;
            e.Cancel = true;
            Hide();
            _tray.ShowBalloonTip(3000, "화면 번역기", "계속 켜져 있습니다. Ctrl+Alt+T로 번역하고, Ctrl+Alt+Q로 끝냅니다.", Forms.ToolTipIcon.Info);
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_handle)!.AddHook(OnMessage);
        const uint modifiers = Native.ModControl | Native.ModAlt | Native.ModNoRepeat;
        bool registered = Native.RegisterHotKey(_handle, ToggleHotkey, modifiers, 'T');
        registered &= Native.RegisterHotKey(_handle, ReportHotkey, modifiers, 'B');
        registered &= Native.RegisterHotKey(_handle, QuitHotkey, modifiers, 'Q');
        Log.Write($"Hotkeys registered: {registered}");
        if (!registered) StatsText.Text = "다른 프로그램이 같은 단축키를 쓰고 있어 일부 단축키가 동작하지 않습니다.";
    }

    private nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != Native.WmHotkey) return 0;
        handled = true;
        Log.Write($"Hotkey {wParam}");
        if (wParam == ToggleHotkey) Toggle();
        else if (wParam == ReportHotkey) Report();
        else if (wParam == QuitHotkey) Quit();
        return 0;
    }

    private async Task LoadEngineAsync()
    {
        _ready = false;
        ModelBox.IsEnabled = GpuBox.IsEnabled = TranslateButton.IsEnabled = false;
        Progress.Visibility = Visibility.Visible;
        try
        {
            var progress = new Progress<DownloadProgress>(p =>
            {
                if (_ready || Progress.IsIndeterminate) return;
                Progress.Value = p.Fraction;
                StatusText.Text = $"모델 내려받는 중 (처음 한 번만) — {p.Received / 1e9:F2} / {p.Total / 1e9:F2} GB";
            });
            await _engine.LoadAsync((TranslationModel)ModelBox.SelectedItem, GpuBox.IsChecked == true, progress, () =>
            {
                Progress.IsIndeterminate = true;
                StatusText.Text = "모델 불러오는 중...";
            }, default);
            _ready = true;
            Log.Write("Ready");
            StatusText.Text = $"준비됐습니다. (번역: {(_engine.OnGpu ? "그래픽카드" : "CPU")}, 글자 읽기: {(_engine.ReadsOnGpu ? "그래픽카드와 CPU 중 빠른 쪽" : "CPU")}{Describe(_engine.Speed)})";
        }
        catch (Exception e)
        {
            Log.Write(e.ToString());
            StatusText.Text = $"모델을 준비하지 못했습니다: {e.Message}";
        }
        Progress.IsIndeterminate = false;
        Progress.Visibility = Visibility.Collapsed;
        ModelBox.IsEnabled = GpuBox.IsEnabled = true;
        TranslateButton.IsEnabled = _ready;
    }

    private async void OnSettingsChanged(object sender, RoutedEventArgs e)
    {
        if (!ModelBox.IsEnabled) return;
        _settings.TranslationModel = ((TranslationModel)ModelBox.SelectedItem).Id;
        _settings.UseGpu = GpuBox.IsChecked == true;
        _settings.Save();
        await StopAsync();
        await LoadEngineAsync();
    }

    private async void OnTranslateClick(object sender, RoutedEventArgs e)
    {
        // Get out of the way first; the pause lets Windows redraw what was behind this window.
        WindowState = WindowState.Minimized;
        await Task.Delay(350);
        Toggle();
    }

    private async void Toggle()
    {
        if (_session is not null)
        {
            await StopAsync();
            return;
        }
        if (!_ready)
        {
            _tray.ShowBalloonTip(2000, "화면 번역기", "아직 모델을 준비하고 있습니다.", Forms.ToolTipIcon.Info);
            return;
        }
        var session = _session = new OverlaySession(_engine.Translator!);
        if (await session.Completion is { } stats) StatsText.Text = Describe(stats);
    }

    private async Task StopAsync()
    {
        if (_session is not { } session) return;
        _session = null;
        await session.CloseAsync();
    }

    private static string Describe(SpeedTest? speed) => speed switch
    {
        null => "",
        { Gpu: { } gpu } => $" · 시험 번역: 그래픽카드 {gpu.TotalSeconds:F2}초, CPU {speed.Cpu.TotalSeconds:F2}초",
        _ => " · 그래픽카드에서는 모델을 돌리지 못했습니다",
    };

    internal static string Describe(TranslationStats s) =>
        $"글자 찾기 {s.Detect.TotalSeconds:F1}초 · 읽기 {s.Recognize.TotalSeconds:F1}초 · 첫 번역 {s.FirstShown.TotalSeconds:F1}초 · 전체 {s.Total.TotalSeconds:F1}초\n" +
        $"용어 사전 {s.FromGlossary}개 · 저장된 번역 {s.FromCache}개 · 모델 {s.FromModel}개" +
        (s.FromModel > 0 ? $" (문장당 {s.ModelTime.TotalSeconds / s.FromModel:F2}초)" : "");

    private void Report()
    {
        if (_session?.Hovered is not { } block) return;
        _feedback.Add(block.Original, block.Korean, block.Source, _engine.Model.Id);
        _session.Notify("오역으로 저장했습니다.");
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(Settings.Folder) { UseShellExecute = true });

    private void Restore()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private async void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        await StopAsync();
        Native.UnregisterHotKey(_handle, ToggleHotkey);
        Native.UnregisterHotKey(_handle, ReportHotkey);
        Native.UnregisterHotKey(_handle, QuitHotkey);
        _tray.Dispose();
        // Models still being loaded cannot be freed: the graphics driver crashes. Downloads resume next time.
        if (!_ready) Process.GetCurrentProcess().Kill();
        _engine.Dispose();
        Application.Current.Shutdown();
    }
}
