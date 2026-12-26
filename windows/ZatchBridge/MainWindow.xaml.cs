using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace ZatchBridge;
public partial class MainWindow : Window
{
    private Bridge? bridge;
    private Task? worker;
    private readonly NotificationCapture capture=new();
    private int total;
    private bool closing;
    public MainWindow()
    {
        InitializeComponent();
        try{Config.Ensure();ConfigPath.Text=Config.FilePath;}catch(Exception e){ConnectionStatus.Text=e.Message;}
    }
    private void Status(string s)=>Dispatcher.InvokeAsync(()=>{ConnectionStatus.Text=s;ConnectionStatus.Foreground=new SolidColorBrush(s=="Connected"?Color.FromRgb(105,220,164):Color.FromRgb(255,198,107));});
    private void Count(int n)=>Dispatcher.InvokeAsync(()=>{total+=n;CountStatus.Text=$"Forwarded this session: {total}";});
    private async void Permission_Click(object sender,RoutedEventArgs e)
    {
        if(bridge!=null){MessageBox.Show("Stop the bridge before changing notification access.");return;}
        NotificationStatus.Text=await capture.RequestAccessAsync();
    }
    private void Start_Click(object sender,RoutedEventArgs e)
    {
        if(bridge!=null)return;
        try
        {
            bridge=new Bridge(Config.Read(),capture,Status,Count);
            StartButton.IsEnabled=false;StopButton.IsEnabled=true;
            worker=bridge.RunAsync();
        }
        catch(Exception ex){MessageBox.Show(ex.Message,"Configuration error");}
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
    private void Config_Click(object sender,RoutedEventArgs e)=>Process.Start(new ProcessStartInfo("notepad.exe",Config.FilePath){UseShellExecute=true});
    private void Folder_Click(object sender,RoutedEventArgs e)=>Process.Start(new ProcessStartInfo("explorer.exe",Config.SettingsFolder){UseShellExecute=true});
    private void Minimize_Click(object sender,RoutedEventArgs e)=>WindowState=WindowState.Minimized;
    protected override async void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if(closing){base.OnClosing(e);return;}
        if(bridge!=null){e.Cancel=true;closing=true;await StopAsync();Close();return;}
        base.OnClosing(e);
    }
}
