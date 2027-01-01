using System.Security.Cryptography;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Net.Security;
using System.Security.Authentication;
using System.Text.Json;
using System.Text;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;

namespace ZatchBridge;
public sealed class Bridge : IAsyncDisposable
{
    private const string Root="zatch/v1/agents/windows/";
    private const string DeviceRoot="zatch/v1/device/";
    private const string DockerRoot="zatch/v1/agents/linux/docker/";
    private DockerCatalog? dockerCatalog;
    private DockerSelectionAttempt? dockerSelectionAttempt;
    internal DockerCatalog? CurrentDockerCatalog
    {
        get
        {
            var report=Volatile.Read(ref dockerCatalog);
            return client.IsConnected&&report?.Fresh==true?report:null;
        }
    }
    private DeviceReport? device;
    private InstallAttempt? installAttempt;
    public DeviceReport? CurrentDevice
    {
        get
        {
            var report=Volatile.Read(ref device);
            return client.IsConnected&&report?.Fresh==true?report:null;
        }
    }

    private readonly Config config;
    private readonly IMqttClient client;
    private readonly X509Certificate2 ca;
    private readonly MqttClientOptions options;
    private readonly NotificationCapture capture;
    private readonly Metrics metrics=new();
    private readonly Commands commands;
    private readonly Action<string> status;
    private readonly Action<int> count;
    private readonly SemaphoreSlim commandGate=new(1);
    private readonly CancellationTokenSource cancellation=new();
    public Bridge(Config c,NotificationCapture n,Action<string> onStatus,Action<int> onCount)
    {
        config=c;capture=n;status=onStatus;count=onCount;
        ca=X509Certificate2.CreateFromPem(File.ReadAllText(c.CaFile));
        commands=new(c.Macros);
        client=new MqttFactory().CreateMqttClient();
        client.ApplicationMessageReceivedAsync+=Handle;
        options=new MqttClientOptionsBuilder().WithClientId("zatch-windows").WithTcpServer(c.Broker,c.Port)
            .WithCredentials(c.Username,c.Password).WithCleanSession().WithKeepAlivePeriod(TimeSpan.FromSeconds(30))
            .WithTlsOptions(t=>t.UseTls().WithTargetHost(c.Broker).WithSslProtocols(SslProtocols.Tls12|SslProtocols.Tls13)
                .WithCertificateValidationHandler(ValidateCertificate))
            .WithWillTopic(Root+"status").WithWillPayload("{\"v\":1,\"online\":false}").WithWillRetain(true).WithWillQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).Build();
    }
    private bool ValidateCertificate(MqttClientCertificateValidationEventArgs args)
    {
        if(args.Certificate==null || (args.SslPolicyErrors & (SslPolicyErrors.RemoteCertificateNameMismatch|SslPolicyErrors.RemoteCertificateNotAvailable))!=0)return false;
        using var cert=new X509Certificate2(args.Certificate);
        using var chain=new X509Chain();
        chain.ChainPolicy.TrustMode=X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(ca);
        chain.ChainPolicy.RevocationMode=X509RevocationMode.NoCheck; // private CA has no revocation endpoint
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
        return chain.Build(cert);
    }
    private static Dictionary<string,object?> Envelope(Dictionary<string,object?> fields)
    {
        var d=new Dictionary<string,object?>{["v"]=1,["ts"]=DateTimeOffset.UtcNow.ToUnixTimeSeconds()};
        foreach(var kv in fields)d[kv.Key]=kv.Value;return d;
    }
    private async Task PublishAsync(string kind,Dictionary<string,object?> fields,bool retain=false,CancellationToken? publishToken=null)
    {
        if(!client.IsConnected)throw new InvalidOperationException("Broker not connected");
        var msg=new MqttApplicationMessageBuilder().WithTopic(Root+kind).WithPayload(JsonSerializer.Serialize(Envelope(fields)))
            .WithRetainFlag(retain).WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).Build();
        await client.PublishAsync(msg,publishToken??cancellation.Token);
    }
    private async Task Handle(MqttApplicationMessageReceivedEventArgs args)
    {
        string topic=args.ApplicationMessage.Topic;
        if(topic==DockerRoot+"catalog"||topic==DockerRoot+"selection/result")
        {
            // Inventory can be larger than the 32 display rows, but remains bounded.
            if(args.ApplicationMessage.PayloadSegment.Count<=(topic==DockerRoot+"catalog"?12288:512))
                HandleDockerMessage(args);
            return;
        }
        if(args.ApplicationMessage.PayloadSegment.Count>4096)return;
        if(topic==DeviceRoot+"status"||topic==DeviceRoot+"ota/result"){
            HandleDeviceMessage(args);return;
        }
        if(topic!=Root+"commands"||args.ApplicationMessage.Retain)return;
        var (cmd,id,error)=commands.Parse(args.ApplicationMessage.PayloadSegment.ToArray());
        if(error=="duplicate"||id==null)return;
        if(error!=null){await TryResult(id,false,error);return;}
        if(!await commandGate.WaitAsync(0)){await TryResult(id,false,"Bridge busy");return;}
        try
        {
            commands.Execute(cmd!);await TryResult(id,true,"Action dispatched");
        }
        catch{await TryResult(id,false,"Action failed");}
        finally{commandGate.Release();}
    }
    private void HandleDockerMessage(MqttApplicationMessageReceivedEventArgs args)
    {
        try
        {
            if(args.ApplicationMessage.Topic==DockerRoot+"catalog")
            {
                var report=JsonSerializer.Deserialize<DockerCatalog>(args.ApplicationMessage.PayloadSegment.ToArray());
                if(report?.Fresh==true)Volatile.Write(ref dockerCatalog,report);
                return;
            }
            if(args.ApplicationMessage.Retain)return;
            var attempt=Volatile.Read(ref dockerSelectionAttempt);
            if(attempt==null)return;
            using var document=JsonDocument.Parse(args.ApplicationMessage.PayloadSegment.ToArray());
            var root=document.RootElement;
            if(root.GetProperty("v").GetInt32()!=1||root.GetProperty("id").GetString()!=attempt.Id)return;
            long ts=root.GetProperty("ts").GetInt64(),now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if(ts<now-60||ts>now+10)return;
            bool ok=root.GetProperty("ok").GetBoolean();
            string? message=root.GetProperty("message").GetString();
            attempt.Result.TrySetResult(ok?null:(message is {Length:>0 and <=180}?message:"Linux rejected the selection."));
        }
        catch(Exception ex) when(ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException){}
    }

    internal async Task SaveDockerSelectionAsync(DockerSelection selection)
    {
        var catalog=CurrentDockerCatalog;
        if(catalog?.Monitoring!="enabled")throw new InvalidOperationException("No fresh Docker inventory. Check the Linux agent and broker ACL.");
        if(!selection.Valid(catalog.Limit))throw new InvalidOperationException($"Select at most {catalog.Limit} valid containers.");
        var attempt=new DockerSelectionAttempt(Guid.NewGuid().ToString("N"));
        if(Interlocked.CompareExchange(ref dockerSelectionAttempt,attempt,null)!=null)
            throw new InvalidOperationException("A Docker selection is already being saved.");
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var payload=new {v=1,id=attempt.Id,expires=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+35,mode=selection.Mode,names=selection.Names};
            var message=new MqttApplicationMessageBuilder().WithTopic(DockerRoot+"selection/set")
                .WithPayload(JsonSerializer.Serialize(payload)).WithRetainFlag(false)
                .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).Build();
            await client.PublishAsync(message,timeout.Token);
            string? error=await attempt.Result.Task.WaitAsync(timeout.Token);
            if(error!=null)throw new InvalidOperationException(error);
        }
        catch(OperationCanceledException)
        {
            throw new TimeoutException("No selection confirmation. Refresh the inventory and check the Linux agent before retrying.");
        }
        finally{Interlocked.CompareExchange(ref dockerSelectionAttempt,null,attempt);}
    }

    private void HandleDeviceMessage(MqttApplicationMessageReceivedEventArgs args)
    {
        try
        {
            if(args.ApplicationMessage.Topic==DeviceRoot+"status")
            {
                var report=JsonSerializer.Deserialize<DeviceReport>(args.ApplicationMessage.PayloadSegment.ToArray());
                if(report?.Fresh==true)Volatile.Write(ref device,report);
                return;
            }
            if(args.ApplicationMessage.Retain)return;
            var attempt=Volatile.Read(ref installAttempt);
            if(attempt==null)return;
            using var document=JsonDocument.Parse(args.ApplicationMessage.PayloadSegment.ToArray());
            var root=document.RootElement;
            if(root.GetProperty("v").GetInt32()!=1||root.GetProperty("id").GetString()!=attempt.Id)return;
            long ts=root.GetProperty("ts").GetInt64(),now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if(ts<now-60||ts>now+10)return;
            string? state=root.GetProperty("state").GetString();
            if(state is not ("accepted" or "downloading" or "verifying" or "restarting" or "current" or "failed"))return;
            string? detail=root.GetProperty("message").GetString();
            attempt.Detail=detail;
            attempt.State=state;
        }
        catch(Exception ex) when(ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException){}
    }

    public async Task InstallFirmwareAsync(FirmwareIdentity image,Action<string> onProgress,CancellationToken token)
    {
        if(!image.Valid)throw new InvalidOperationException("No valid published firmware identity.");
        var running=CurrentDevice;
        if(running==null)throw new InvalidOperationException("No fresh remote-update status from Deskboard. Install 1.3.0 on the touchscreen once and confirm the broker ACL was updated.");
        if(running.Verified&&running.ElfSha256==image.ElfSha256)
        {
            onProgress($"Already running verified firmware {image.Version} ({image.Build}).");return;
        }
        if(running.Busy||!running.Verified)throw new InvalidOperationException("Deskboard is busy or verifying a boot; try after it is ready.");
        var attempt=new InstallAttempt(Guid.NewGuid().ToString("N"));
        if(Interlocked.CompareExchange(ref installAttempt,attempt,null)!=null)throw new InvalidOperationException("An install is already being tracked.");
        try
        {
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,cancellation.Token);
            var ct=linked.Token;
            long requested=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var request=new {v=1,id=attempt.Id,elf_sha256=image.ElfSha256,expires=requested+45};
            var msg=new MqttApplicationMessageBuilder().WithTopic(DeviceRoot+"ota/request")
                .WithPayload(JsonSerializer.Serialize(request)).WithRetainFlag(false)
                .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).Build();
            using(var sendTimeout=CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                sendTimeout.CancelAfter(TimeSpan.FromSeconds(15));
                await client.PublishAsync(msg,sendTimeout.Token);
            }
            onProgress("Install requested; waiting for Deskboard acknowledgment...");
            long start=Environment.TickCount64;
            string? last=null;
            while(Environment.TickCount64-start<300000)
            {
                ct.ThrowIfCancellationRequested();
                running=CurrentDevice;
                // A successful download is not a successful install until the actual running ELF is confirmed.
                if(running?.Verified==true&&running.ElfSha256==image.ElfSha256&&running.Ts>=requested)
                {
                    onProgress($"Verified installed: {running.Description}");return;
                }
                string? state=attempt.State;
                if(state=="failed")throw new InvalidOperationException("Device rejected or failed the update: "+attempt.Detail);
                if(state!=last)
                {
                    onProgress(state switch {
                        "accepted"=>"Deskboard accepted the update.",
                        "downloading"=>"Deskboard is downloading firmware...",
                        "verifying"=>"Deskboard is verifying firmware...",
                        "restarting"=>"Installed image; waiting for reboot and broker verification...",
                        "current"=>"Checking the running firmware...",
                        _=>"Waiting for Deskboard acknowledgment..."
                    });last=state;
                }
                if(state==null&&Environment.TickCount64-start>=45000)
                    throw new TimeoutException("No acknowledgment. Check the display and broker ACL. The request may have been received; do not retry blindly.");
                await Task.Delay(1000,ct);
            }
            throw new TimeoutException("The requested running build was not verified within five minutes. Check the device and rollback logs before trying again.");
        }
        finally { Interlocked.CompareExchange(ref installAttempt,null,attempt); }
    }
    private async Task TryResult(string id,bool ok,string message)
    {try{await PublishAsync("results",new(){["id"]=id,["ok"]=ok,["message"]=message});}catch{}}
    public async Task SendTestAsync()=>await PublishAsync("notifications",new(){["id"]=Guid.NewGuid().ToString("N"),["app"]="Zatch Bridge",["title"]="Test notification",["body"]="The Windows bridge is connected."});
    public async Task RunAsync()
    {
        var token=cancellation.Token;
        long next=0;
        while(!token.IsCancellationRequested)
        {
            try
            {
                if(!client.IsConnected)
                {
                    status("Connecting to broker...");
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(15));
                    var result=await client.ConnectAsync(options,timeout.Token);
                    if(!client.IsConnected)throw new InvalidOperationException($"Broker refused ({result.ResultCode})");
                    var subscription=new MqttClientSubscribeOptionsBuilder()
                        .WithTopicFilter(f=>f.WithTopic(Root+"commands").WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce))
                        .WithTopicFilter(f=>f.WithTopic(DeviceRoot+"status").WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce))
                        .WithTopicFilter(f=>f.WithTopic(DeviceRoot+"ota/result").WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce))
                        .WithTopicFilter(f=>f.WithTopic(DockerRoot+"catalog").WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce))
                        .WithTopicFilter(f=>f.WithTopic(DockerRoot+"selection/result").WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce))
                        .Build();
                    await client.SubscribeAsync(subscription,token);
                    await PublishAsync("status",new(){["online"]=true,["name"]="Windows workstation"},true);
                    await PublishAsync("actions",new(){["items"]=config.Macros.Select(m=>new{id=m.Id,label=m.Label,confirm=m.Confirm}).ToArray()},true);
                    status("Connected");next=0;
                }
                if(Environment.TickCount64>=next)
                {
                    await PublishAsync("metrics",await metrics.ReadAsync(),true);
                    next=Environment.TickCount64+config.IntervalSeconds*1000;
                }
                try
                {
                    int n=await capture.PollAsync(config,d=>PublishAsync("notifications",d));
                    if(n>0)count(n);
                }catch(Exception e) when(e is not OperationCanceledException){status("Connected; notification read error: "+e.GetType().Name);}
                await Task.Delay(1500,token);
            }
            catch(OperationCanceledException) when(token.IsCancellationRequested){break;}
            catch(Exception e)
            {
                status("Connection retry: "+e.GetType().Name);
                try{await Task.Delay(3000,token);}catch(OperationCanceledException){break;}
            }
        }
    }
    public async ValueTask DisposeAsync()
    {
        if(client.IsConnected)
        {
            try{using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));await PublishAsync("status",new(){["online"]=false},true,timeout.Token);await client.DisconnectAsync(new MqttClientDisconnectOptions(),timeout.Token);}catch{}
        }
        cancellation.Cancel();
        client.Dispose();ca.Dispose();commandGate.Dispose();cancellation.Dispose();
    }
    public void Stop()=>cancellation.Cancel();
}
