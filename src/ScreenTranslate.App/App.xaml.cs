using System.Windows;

namespace ScreenTranslate.App;

public partial class App : Application
{
    private Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Log.Start();
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Write(args.Exception.ToString());
            MessageBox.Show(args.Exception.Message, "화면 번역기", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        if (e.Args is ["--smoke", var picture, var result, var models])
        {
            SmokeTest.Run(picture, result, models);
            return;
        }

        _single = new Mutex(true, "ScreenTranslate.SingleInstance", out bool first);
        if (!first)
        {
            MessageBox.Show("화면 번역기가 이미 실행 중입니다. 작업 표시줄 오른쪽 아래의 아이콘을 확인해 주세요.", "화면 번역기");
            Shutdown();
            return;
        }
        new MainWindow().Show();
    }
}
