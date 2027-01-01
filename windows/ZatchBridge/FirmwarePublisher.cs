using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ZatchBridge;

public sealed class FirmwareIdentity
{
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("build")] public string Build { get; set; } = "";
    [JsonPropertyName("elf_sha256")] public string ElfSha256 { get; set; } = "";
    [JsonPropertyName("sha256")] public string Sha256 { get; set; } = "";
    public bool Valid => Version is {Length: >0 and <=31} && ElfSha256 is {Length:64} && Sha256 is {Length:64} &&
        Regex.IsMatch(ElfSha256, @"\A[0-9a-f]{64}\z") &&
        Regex.IsMatch(Sha256, @"\A[0-9a-f]{64}\z") && Build==ElfSha256[..12];
    public static string LastPath => Path.Combine(Config.SettingsFolder,"last-published-firmware.json");
    public static FirmwareIdentity? LastPublished()
    {
        try { var value=JsonSerializer.Deserialize<FirmwareIdentity>(File.ReadAllText(LastPath)); return value?.Valid==true?value:null; }
        catch { return null; }
    }
}
public sealed class OtaSettings
{
    public string Repository { get; set; } = "";
    public string IdfDirectory { get; set; } = "";
    public string ToolsDirectory { get; set; } = "";
    public string PythonEnvironment { get; set; } = "";
    public string Server { get; set; } = "";
    public string HostFingerprint { get; set; } = "";
    private static string SettingsPath => Path.Combine(Config.SettingsFolder,"ota-settings.json");
    public static OtaSettings Read()
    {
        try { if(File.Exists(SettingsPath))return JsonSerializer.Deserialize<OtaSettings>(File.ReadAllText(SettingsPath))??new(); }
        catch { /* Invalid saved settings can be replaced in the dialog. */ }
        var idf=Environment.GetEnvironmentVariable("IDF_PATH")??"";
        if(string.IsNullOrWhiteSpace(idf))
        {
            try { idf=Directory.EnumerateDirectories(@"C:\Espressif\frameworks","esp-idf-*")
                .OrderByDescending(x=>x,StringComparer.OrdinalIgnoreCase).FirstOrDefault()??""; }
            catch { }
        }
        var tools=Environment.GetEnvironmentVariable("IDF_TOOLS_PATH")??"";
        if(tools.Length==0&&Directory.Exists(@"C:\Espressif\tools"))tools=@"C:\Espressif";
        string server="";
        try { server=Environment.UserName.ToLowerInvariant()+"@"+Config.Read().Broker; } catch {}
        return new(){Repository=Directory.Exists(@"C:\Dev\deskboard")?@"C:\Dev\deskboard":"",IdfDirectory=idf,ToolsDirectory=tools,Server=server};
    }
    public string ValidateAndSave()
    {
        if(!Path.IsPathFullyQualified(Repository)||!Directory.Exists(Repository)||
           !File.Exists(Path.Combine(Repository,"tools","Publish-Firmware.ps1"))||
           !File.Exists(Path.Combine(Repository,"firmware","sdkconfig"))||
           !File.Exists(Path.Combine(Repository,"firmware","main","ca.pem")))
            throw new InvalidDataException("Select the existing configured Deskboard Git clone, not a new download.");
        if(!Path.IsPathFullyQualified(IdfDirectory)||!File.Exists(Path.Combine(IdfDirectory,"export.ps1")))
            throw new InvalidDataException("Select the ESP-IDF framework directory containing export.ps1.");
        if(ToolsDirectory.Length>0&&(!Path.IsPathFullyQualified(ToolsDirectory)||!Directory.Exists(ToolsDirectory)))
            throw new InvalidDataException("ESP-IDF tools directory does not exist.");
        if(!Regex.IsMatch(Server,@"\A[A-Za-z0-9_][A-Za-z0-9_.-]*@[A-Za-z0-9][A-Za-z0-9.-]*\z"))
            throw new InvalidDataException("Enter the SSH target as username@server.");
        string python=IdfEnvironment.Resolve(IdfDirectory,ToolsDirectory,PythonEnvironment,
            Environment.GetEnvironmentVariable("IDF_PYTHON_ENV_PATH"));
        Directory.CreateDirectory(Config.SettingsFolder);
        File.WriteAllText(SettingsPath,JsonSerializer.Serialize(this,new JsonSerializerOptions{WriteIndented=true}));
        return python;
    }
}
public static class FirmwarePublisher
{
    // All user-selected paths are quoted PowerShell literals, not shell fragments.
    private static string Literal(string s)=>"'"+s.Replace("'","''")+"'";
    public static async Task<FirmwareIdentity> PublishAsync(OtaSettings settings,bool clean,string password,Action<string> progress)
    {
        SshHostTrust? hostTrust=null;
        if(password.Length>0)
        {
            PasswordPublisher.ValidatePassword(password);
            if(!Regex.IsMatch(settings.Server,@"\A[A-Za-z0-9_][A-Za-z0-9_.-]*@[A-Za-z0-9][A-Za-z0-9.-]*\z"))
                throw new InvalidDataException("Enter the SSH target as username@server.");
            hostTrust=await SshHostTrust.LoadAsync(settings.Server.Split('@')[1],settings.HostFingerprint);
        }
        string pythonEnvironment=settings.ValidateAndSave();
        string result=Path.Combine(Config.SettingsFolder,$"publish-{Guid.NewGuid():N}.json");
        string repo=Literal(settings.Repository);
        string idf=Literal(settings.IdfDirectory);
        string publisher=Literal(Path.Combine(settings.Repository,"tools","Publish-Firmware.ps1"));
        string tools=settings.ToolsDirectory.Length>0?$"$env:IDF_TOOLS_PATH={Literal(settings.ToolsDirectory)};":"";
        string pythonScripts=Literal(Path.Combine(pythonEnvironment,"Scripts"));
        string pythonSetup=$"$env:IDF_PYTHON_ENV_PATH={Literal(pythonEnvironment)}; "+
            $"$env:PATH={pythonScripts}+';'+$env:PATH; "+
            "Write-Host ('Using ESP-IDF Python: '+$env:IDF_PYTHON_ENV_PATH); ";
        // The build console never receives the entered password. With a password
        // we build only, then publish through a separate verified SSH connection.
        // Without one, preserve the original OpenSSH interactive path.
        string command=
            "$ErrorActionPreference='Stop'; try { "+
            tools+pythonSetup+$"Set-Location -LiteralPath {idf}; . {Literal(Path.Combine(settings.IdfDirectory,"export.ps1"))}; "+
            $"if($env:IDF_PYTHON_ENV_PATH -ne {Literal(pythonEnvironment)}){{throw 'ESP-IDF selected a different Python environment'}}; "+
            "if(!(Get-Command idf.py -ErrorAction SilentlyContinue)){throw 'ESP-IDF shell activation did not complete'}; "+
            $"Set-Location -LiteralPath {repo}; git pull --ff-only; if($LASTEXITCODE -ne 0){{throw 'Git pull failed'}}; "+
            $"& {publisher} -Server {Literal(settings.Server)} -ResultFile {Literal(result)}"+(clean?" -CleanBuild":"")+(hostTrust!=null?" -BuildOnly":"")+
            "; exit 0 } catch { Write-Host $_ -ForegroundColor Red; Read-Host 'Press Enter to close'; exit 1 }";
        string powershell=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "System32","WindowsPowerShell","v1.0","powershell.exe");
        var info=new ProcessStartInfo(powershell){UseShellExecute=true,WorkingDirectory=settings.Repository};
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-EncodedCommand");
        info.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(command)));
        try
        {
            progress(hostTrust==null?"Building and publishing in the opened console...":"Building locally in the opened console...");
            using var process=Process.Start(info)??throw new InvalidOperationException("Could not open build console.");
            await process.WaitForExitAsync();
            if(process.ExitCode!=0||!File.Exists(result))throw new InvalidOperationException("Build or publication failed. Check the build console.");
            var identity=JsonSerializer.Deserialize<FirmwareIdentity>(File.ReadAllText(result));
            if(identity?.Valid!=true)throw new InvalidDataException("Publisher did not return a valid firmware identity.");
            if(hostTrust!=null)
            {
                string image=Path.Combine(settings.Repository,"firmware","build","zatch_command_centre.bin");
                await PasswordPublisher.PublishAsync(settings.Server,password,hostTrust,image,identity.Sha256,progress);
                progress("Verifying the exact image through the configured HTTPS OTA endpoint...");
                await VerifyEndpointAsync(settings.Repository,pythonEnvironment,identity.Sha256);
            }
            // The result is non-secret metadata, not the credential-bearing app image.
            File.WriteAllText(FirmwareIdentity.LastPath,JsonSerializer.Serialize(identity));
            return identity;
        }
        finally { try{File.Delete(result);}catch{} }
    }
    private static async Task VerifyEndpointAsync(string repository,string pythonEnvironment,string hash)
    {
        var info=new ProcessStartInfo(Path.Combine(pythonEnvironment,"Scripts","python.exe")){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
            WorkingDirectory=Path.Combine(repository,"firmware")
        };
        foreach(string arg in new[]{Path.Combine(repository,"ota","verify_endpoint.py"),"--sdkconfig","sdkconfig","--ca","main/ca.pem","--sha256",hash})
            info.ArgumentList.Add(arg);
        using var process=Process.Start(info)??throw new InvalidOperationException("Could not start HTTPS image verifier.");
        var output=process.StandardOutput.ReadToEndAsync();
        var error=process.StandardError.ReadToEndAsync();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try{await process.WaitForExitAsync(timeout.Token);}
        catch(OperationCanceledException){process.Kill();throw new TimeoutException("Published image, but HTTPS verification timed out. Do not install yet.");}
        await output;
        string detail=(await error).Trim();
        if(process.ExitCode!=0)
        {
            // Display only the verifier's controlled diagnostics, never a raw
            // traceback that might contain a private configuration value.
            string safe=detail.StartsWith("OTA ",StringComparison.Ordinal)&&!detail.Contains('\n')&&detail.Length<180?detail:"Check the configured HTTPS URL, CA and server image.";
            throw new InvalidOperationException("Published server file, but HTTPS verification failed: "+safe);
        }
    }
}
