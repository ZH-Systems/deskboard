using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace ZatchBridge;
public partial class App : System.Windows.Application
{
    private Mutex? instance;
    private EventWaitHandle? activate;
    private DispatcherTimer? activationTimer;
    private bool ownsInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // StartupTask and a manual launch share one bridge in the signed-in session.
        activate = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\ZatchBridge.Activate");
        instance = new Mutex(true, @"Local\ZatchBridge.Instance", out ownsInstance);
        if (!ownsInstance)
        {
            activate.Set();
            Shutdown();
            return;
        }
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
        window.AutoStart();
        activationTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        activationTimer.Tick += (_, _) =>
        {
            if (activate.WaitOne(0))
            {
                window.RestoreWindow();
            }
        };
        activationTimer.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        activationTimer?.Stop();
        (MainWindow as ZatchBridge.MainWindow)?.DisposeTray();
        if (ownsInstance) instance?.ReleaseMutex();
        instance?.Dispose();
        activate?.Dispose();
        base.OnExit(e);
    }
}
