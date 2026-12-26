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
        if(args.ApplicationMessage.Topic!=Root+"commands"||args.ApplicationMessage.Retain||args.ApplicationMessage.PayloadSegment.Count>4096)return;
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
                    var subscription=new MqttClientSubscribeOptionsBuilder().WithTopicFilter(f=>f.WithTopic(Root+"commands").WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)).Build();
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
