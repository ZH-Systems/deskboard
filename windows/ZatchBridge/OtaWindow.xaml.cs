using System.Windows;
using System.Windows.Threading;

namespace ZatchBridge;
public partial class OtaWindow : Window
{
    private readonly Func<Bridge?> bridge;
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(1)};
    private bool busy;
    private FirmwareIdentity? published=FirmwareIdentity.LastPublished();
    public OtaWindow(Func<Bridge?> getBridge)
    {
        InitializeComponent();bridge=getBridge;
        var settings=OtaSettings.Read();
        RepoBox.Text=settings.Repository;IdfBox.Text=settings.IdfDirectory;
        ToolsBox.Text=settings.ToolsDirectory;PythonBox.Text=settings.PythonEnvironment;ServerBox.Text=settings.Server;FingerprintBox.Text=settings.HostFingerprint;
        timer.Tick+=(_,_)=>RefreshStatus();
        Loaded+=(_,_)=>{RefreshStatus();timer.Start();};
        Closed+=(_,_)=>timer.Stop();
    }
    private void RefreshStatus()
    {
        var report=bridge()?.CurrentDevice;
        DeviceStatus.Text=report==null?"No fresh device heartbeat. On 1.2.0, install the published firmware from the touchscreen once; otherwise check broker ACL and bridge.":
            report.Description+(report.Busy?" | Updating":"");
        PublishedStatus.Text=published==null?"None":$"{published.Version} | Build {published.Build}";
        InstallButton.IsEnabled=!busy&&published!=null&&report?.Verified==true&&!report.Busy;
    }
    private OtaSettings GetSettings()=>new(){
        Repository=RepoBox.Text.Trim(),IdfDirectory=IdfBox.Text.Trim(),
        ToolsDirectory=ToolsBox.Text.Trim(),PythonEnvironment=PythonBox.Text.Trim(),Server=ServerBox.Text.Trim(),HostFingerprint=FingerprintBox.Text.Trim()
    };
    private void SetBusy(bool value)
    {
        busy=value;
        RepoBox.IsEnabled=IdfBox.IsEnabled=ToolsBox.IsEnabled=PythonBox.IsEnabled=ServerBox.IsEnabled=PasswordBox.IsEnabled=FingerprintBox.IsEnabled=CleanBox.IsEnabled=!value;
        BuildInstallButton.IsEnabled=PublishButton.IsEnabled=!value;RefreshStatus();
    }
    private async Task PerformAsync(bool build,bool install)
    {
        if(busy)return;
        if(MessageBox.Show(this,build?
            "Pull the latest source from the configured Git repository, build and publish the private firmware"+(install?" and request installation on your Deskboard?":"?"):
            "Install the last published firmware on your Deskboard? It may restart.",
            "Confirm firmware operation",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        SetBusy(true);
        try
        {
            if(build){
                string password=PasswordBox.Password;
                PasswordBox.Clear();
                published=await FirmwarePublisher.PublishAsync(GetSettings(),CleanBox.IsChecked==true,password,
                    s=>Dispatcher.InvokeAsync(()=>ProgressStatus.Text=s));
                RefreshStatus();ProgressStatus.Text=$"Published {published.Version} ({published.Build}).";
            }
            if(install)
            {
                var image=published??throw new InvalidOperationException("Build and publish firmware first.");
                var b=bridge()??throw new InvalidOperationException("Start the Windows bridge first. The image remains published.");
                if(b.CurrentDevice==null){
                    ProgressStatus.Text=$"Published and HTTPS verified {image.Version} (build {image.Build}), not installed. On firmware 1.2.0, tap Settings > Install firmware update > Update on the ESP32. After reboot check the device heartbeat or compare the build ID in Settings.";
                    return;
                }
                await b.InstallFirmwareAsync(image,s=>Dispatcher.Invoke(()=>ProgressStatus.Text=s),CancellationToken.None);
            }
        }
        catch(Exception ex){ProgressStatus.Text=ex.Message;}
        finally{SetBusy(false);}
    }
    private async void BuildInstall_Click(object sender,RoutedEventArgs e)=>await PerformAsync(true,true);
    private async void Publish_Click(object sender,RoutedEventArgs e)=>await PerformAsync(true,false);
    private async void Install_Click(object sender,RoutedEventArgs e)=>await PerformAsync(false,true);
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if(busy){e.Cancel=true;MessageBox.Show(this,"Wait for the current build or installation check to finish. Closing cannot safely cancel an OTA update.");return;}
        base.OnClosing(e);
    }
}
