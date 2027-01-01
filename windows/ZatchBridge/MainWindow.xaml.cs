using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using Windows.ApplicationModel;

namespace ZatchBridge;
public partial class MainWindow : Window
{
    private Bridge? bridge;
    private Task? worker;
    private readonly NotificationCapture capture=new();
    private int total;
    private bool closing, allowClose;
    private StartupTask? startupTask;
    public MainWindow()
    {
        InitializeComponent();
        try{Config.Ensure();ConfigPath.Text=Config.FilePath;}catch(Exception e){ConnectionStatus.Text=e.Message;}
        Loaded+=async (_,_)=>await RefreshStartupAsync();
    }
    private void Status(string s)=>Dispatcher.InvokeAsync(()=>{ConnectionStatus.Text=s;ConnectionStatus.Foreground=new SolidColorBrush(s=="Connected"?Color.FromRgb(105,220,164):Color.FromRgb(255,198,107));});
    private void Count(int n)=>Dispatcher.InvokeAsync(()=>{total+=n;CountStatus.Text=$"Forwarded this session: {total}";});
    private async void Permission_Click(object sender,RoutedEventArgs e)
    {
        if(bridge!=null){MessageBox.Show("Stop the bridge before changing notification access.");return;}
        NotificationStatus.Text=await capture.RequestAccessAsync();
    }
    public void AutoStart()
    {
        // A configured bridge starts without a prompt; first-time setup remains visible.
        if(StartBridge(false))WindowState=WindowState.Minimized;
    }
    private bool StartBridge(bool showError)
    {
        if(bridge!=null)return true;
        try
        {
            var config=Config.Read();
            NotificationStatus.Text=capture.RestoreAccess();
            bridge=new Bridge(config,capture,Status,Count);
            StartButton.IsEnabled=false;StopButton.IsEnabled=true;
            worker=bridge.RunAsync();
            return true;
        }
        catch(Exception ex)
        {
            ConnectionStatus.Text=ex.Message;
            if(showError)MessageBox.Show(ex.Message,"Configuration error");
            return false;
        }
    }
    private void Start_Click(object sender,RoutedEventArgs e)=>StartBridge(true);

    private async Task RefreshStartupAsync()
    {
        try
        {
            startupTask=await StartupTask.GetAsync("ZatchBridgeStartup");
            StartupStatus.Text=$"Start at sign-in: {startupTask.State}";
            StartupButton.IsEnabled=true;
            StartupButton.Content=startupTask.State==StartupTaskState.Enabled?"Disable startup":"Enable startup";
        }
        catch { StartupStatus.Text="Startup control requires installed MSIX";StartupButton.IsEnabled=false; }
    }
    private async void Startup_Click(object sender,RoutedEventArgs e)
    {
        if(startupTask==null)return;
        StartupButton.IsEnabled=false;
        try
        {
            if(startupTask.State==StartupTaskState.Enabled)startupTask.Disable();
            else if(startupTask.State==StartupTaskState.Disabled)await startupTask.RequestEnableAsync();
            else MessageBox.Show("Manage startup permission in Windows Settings > Apps > Startup (or contact your administrator).");
        }
        catch(Exception ex){MessageBox.Show(ex.Message,"Startup setting");}
        await RefreshStartupAsync();
    }
    private async Task StopAsync()
    {
        var b=bridge;if(b==null)return;
        StopButton.IsEnabled=false;b.Stop();
        if(worker!=null)try{await worker;}catch{}
        await b.DisposeAsync();bridge=null;worker=null;StartButton.IsEnabled=true;ConnectionStatus.Text="Stopped";
    }
    private async void Stop_Click(object sender,RoutedEventArgs e)=>await StopAsync();
    private async void Test_Click(object sender,RoutedEventArgs e)
    {
        if(bridge==null){MessageBox.Show("Start the bridge first.");return;}
        try{await bridge.SendTestAsync();}catch(Exception ex){MessageBox.Show(ex.Message);}
    }
    private void Firmware_Click(object sender,RoutedEventArgs e)=>new OtaWindow(()=>bridge){Owner=this}.ShowDialog();
    private void Config_Click(object sender,RoutedEventArgs e)=>Process.Start(new ProcessStartInfo("notepad.exe",Config.FilePath){UseShellExecute=true});
    private void Folder_Click(object sender,RoutedEventArgs e)=>Process.Start(new ProcessStartInfo("explorer.exe",Config.SettingsFolder){UseShellExecute=true});
    private void Minimize_Click(object sender,RoutedEventArgs e)=>WindowState=WindowState.Minimized;
    protected override async void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if(allowClose){base.OnClosing(e);return;}
        if(closing){e.Cancel=true;return;}
        if(bridge!=null){e.Cancel=true;closing=true;await StopAsync();allowClose=true;Close();return;}
        base.OnClosing(e);
    }
}
