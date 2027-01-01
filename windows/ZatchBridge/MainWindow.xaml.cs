using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Windows.ApplicationModel;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace ZatchBridge;
public partial class MainWindow : Window
{
    private Bridge? bridge;
    private Task? worker, stopping;
    private readonly NotificationCapture capture=new();
    private readonly Forms.NotifyIcon tray;
    private readonly Forms.ContextMenuStrip trayMenu;
    private readonly Drawing.Icon? customIcon;
    private Window? settingsWindow;
    private int total;
    private bool exiting, permissionPending, trayDisposed;
    private StartupTask? startupTask;

    public MainWindow()
    {
        InitializeComponent();
        try{Config.Ensure();ConfigPath.Text=Config.FilePath;}catch(Exception e){ConnectionStatus.Text=e.Message;}
        trayMenu=new Forms.ContextMenuStrip();
        trayMenu.Items.Add("Open Zatch Bridge",null,(_,_)=>Dispatcher.InvokeAsync(RestoreWindow));
        trayMenu.Items.Add(new Forms.ToolStripSeparator());
        trayMenu.Items.Add("Exit",null,(_,_)=>Dispatcher.InvokeAsync(new Action(async ()=>await ExitAsync())));
        // Minimize/close must never hide the only route back to the UI.
        try{
            var path=Path.Combine(AppContext.BaseDirectory,"Assets","ZatchTray.ico");
            if(File.Exists(path))customIcon=new Drawing.Icon(path);
        }catch(ArgumentException){}
        catch(IOException){}
        tray=new Forms.NotifyIcon{
            Icon=customIcon??Drawing.SystemIcons.Application,
            Text="Zatch Bridge: Stopped",
            ContextMenuStrip=trayMenu,
            Visible=true
        };
        tray.DoubleClick+=(_,_)=>Dispatcher.InvokeAsync(RestoreWindow);
        Loaded+=async (_,_)=>await RefreshStartupAsync();
        StateChanged+=(_,_)=>{if(WindowState==WindowState.Minimized&&!exiting)HideToTray();};
    }

    private void SetTrayStatus(string status)
    {
        if(trayDisposed)return;
        string text="Zatch Bridge: "+status;
        tray.Text=text.Length>63?text[..63]:text;
    }

    private void Status(string s)=>Dispatcher.InvokeAsync(()=>{
        if(exiting)return;
        ConnectionStatus.Text=s;
        ConnectionStatus.Foreground=new SolidColorBrush(s=="Connected"?Color.FromRgb(105,220,164):Color.FromRgb(255,198,107));
        SetTrayStatus(s);
    });
    private void Count(int n)=>Dispatcher.InvokeAsync(()=>{total+=n;CountStatus.Text=$"Forwarded this session: {total}";});

    private async void Permission_Click(object sender,RoutedEventArgs e)
    {
        if(bridge!=null||stopping!=null){MessageBox.Show("Stop the bridge before changing notification access.");return;}
        if(permissionPending)return;
        permissionPending=true;
        StartButton.IsEnabled=false;
        try{NotificationStatus.Text=await capture.RequestAccessAsync();}
        finally{permissionPending=false;StartButton.IsEnabled=!exiting;}
    }
    public void AutoStart()
    {
        // A configured bridge starts without a prompt; first-time setup remains visible.
        if(StartBridge(false))HideToTray();
    }
    private bool StartBridge(bool showError)
    {
        if(exiting||permissionPending||stopping!=null)return false;
        if(bridge!=null)return true;
        try
        {
            var config=Config.Read();
            NotificationStatus.Text=capture.RestoreAccess();
            bridge=new Bridge(config,capture,Status,Count);
            StartButton.IsEnabled=false;StopButton.IsEnabled=true;
            SetTrayStatus("Starting");
            worker=bridge.RunAsync();
            return true;
        }
        catch(Exception ex)
        {
            ConnectionStatus.Text=ex.Message;
            SetTrayStatus("Configuration required");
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
        if(stopping!=null){await stopping;return;}
        var b=bridge;if(b==null)return;
        Task operation=StopCoreAsync(b);
        stopping=operation;
        try{await operation;}
        finally{stopping=null;StartButton.IsEnabled=!exiting;}
    }
    private async Task StopCoreAsync(Bridge b)
    {
        StopButton.IsEnabled=false;StartButton.IsEnabled=false;
        try
        {
            b.Stop();
            if(worker!=null)try{await worker;}catch{}
            await b.DisposeAsync();
        }
        finally
        {
            bridge=null;worker=null;
            ConnectionStatus.Text="Stopped";
            SetTrayStatus("Stopped");
        }
    }
    private async void Stop_Click(object sender,RoutedEventArgs e)=>await StopAsync();
    private async void Test_Click(object sender,RoutedEventArgs e)
    {
        if(bridge==null){MessageBox.Show("Start the bridge first.");return;}
        try{await bridge.SendTestAsync();}catch(Exception ex){MessageBox.Show(ex.Message);}
    }
    private void Firmware_Click(object sender,RoutedEventArgs e)
    {
        if(exiting||settingsWindow!=null)return;
        settingsWindow=new OtaWindow(()=>bridge){Owner=this};
        try{settingsWindow.ShowDialog();}
        finally{settingsWindow=null;}
    }
    private void Docker_Click(object sender,RoutedEventArgs e)
    {
        if(exiting||settingsWindow!=null)return;
        if(bridge==null){MessageBox.Show(this,"Start the bridge first.");return;}
        settingsWindow=new DockerWindow(()=>bridge){Owner=this};
        try{settingsWindow.ShowDialog();}
        finally{settingsWindow=null;}
    }
    private void Config_Click(object sender,RoutedEventArgs e)=>Process.Start(new ProcessStartInfo("notepad.exe",Config.FilePath){UseShellExecute=true});
    private void Folder_Click(object sender,RoutedEventArgs e)=>Process.Start(new ProcessStartInfo("explorer.exe",Config.SettingsFolder){UseShellExecute=true});
    private void Minimize_Click(object sender,RoutedEventArgs e)=>HideToTray();

    private void HideToTray()
    {
        if(exiting||settingsWindow!=null)return;
        Hide();
    }
    public void RestoreWindow()
    {
        if(exiting)return;
        if(settingsWindow!=null){settingsWindow.WindowState=WindowState.Normal;settingsWindow.Activate();return;}
        Show();
        WindowState=WindowState.Normal;
        Activate();
    }
    private async Task ExitAsync()
    {
        if(exiting)return;
        // Never quit underneath the firmware dialog or interrupt its verification.
        if(settingsWindow!=null||permissionPending)
        {
            RestoreWindow();
            MessageBox.Show((Window?)settingsWindow??this,"Close the settings window or finish the permission request before exiting Zatch Bridge.","Zatch Bridge");
            return;
        }
        exiting=true;
        trayMenu.Enabled=false;
        SetTrayStatus("Stopping");
        try{await StopAsync();}
        catch(Exception ex){MessageBox.Show("Bridge stop: "+ex.Message);}
        finally{DisposeTray();System.Windows.Application.Current.Shutdown();}
    }

    public void DisposeTray()
    {
        if(trayDisposed)return;
        trayDisposed=true;
        tray.Visible=false;
        tray.Dispose();
        trayMenu.Dispose();
        customIcon?.Dispose();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if(exiting)return;
        e.Cancel=true;
        HideToTray();
    }
}
