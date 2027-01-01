using System.Security.Cryptography;
using ZatchBridge;

static void Assert(bool condition,string description)
{
    if(!condition)throw new Exception(description);
}
static async Task Reject(Func<Task> operation,string expected)
{
    try{await operation();}
    catch(Exception ex) when(ex.Message.Contains(expected,StringComparison.OrdinalIgnoreCase)){return;}
    throw new Exception("Expected rejection: "+expected);
}
string publicKey=Convert.ToBase64String(new byte[]{1,2,3});
string pin=Convert.ToBase64String(SHA256.HashData(new byte[]{1,2,3})).TrimEnd('=');
string line="127.0.0.1 ssh-ed25519 "+publicKey;
var trust=SshHostTrust.FromMatchedRecords(line,"");
Assert(trust.Accepts(pin),"Known host fingerprint accepted");
Assert(!trust.Accepts(new string('A',43)),"Unknown key rejected");
Assert(trust.AllowsAlgorithm("ssh-ed25519")&&!trust.AllowsAlgorithm("ssh-rsa"),"Only trusted modern key algorithms");
var rsa=SshHostTrust.FromMatchedRecords("server ssh-rsa "+publicKey,"");
Assert(rsa.AllowsAlgorithm("rsa-sha2-256")&&!rsa.AllowsAlgorithm("ssh-rsa"),"RSA SHA2 allowed without SHA1");
await Reject(()=>Task.FromResult(SshHostTrust.FromMatchedRecords(line+"\n@revoked "+line,"SHA256:"+pin)),"No trusted");
await Reject(()=>Task.FromResult(SshHostTrust.FromMatchedRecords("","abc")),"SHA256");
await Reject(()=>Task.FromResult(SshHostTrust.FromMatchedRecords("","")),"No trusted");
await Reject(()=>{PasswordPublisher.ValidatePassword("password\nsecond");return Task.CompletedTask;},"single-line");
Console.WriteLine("PASS: host pin, revocation, modern algorithms and password validation");

if(args.Length==3)
{
    string image=args[0],hostKey=File.ReadAllText(args[1]).Trim(),password=Environment.GetEnvironmentVariable("ZATCH_CI_TEST_PASSWORD")!;
    string hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(image))).ToLowerInvariant();
    int port=int.Parse(args[2]);
    var actualTrust=SshHostTrust.FromMatchedRecords("127.0.0.1 "+hostKey,"");
    var wrongTrust=SshHostTrust.FromMatchedRecords(line,"");
    await Reject(()=>PasswordPublisher.PublishAsync("zatchci@127.0.0.1",password,wrongTrust,image,hash,Console.WriteLine,port),"host key does not match");
    await Reject(()=>PasswordPublisher.PublishAsync("zatchci@127.0.0.1",password+"wrong",actualTrust,image,hash,Console.WriteLine,port),"authentication failed");
    await PasswordPublisher.PublishAsync("zatchci@127.0.0.1",password,actualTrust,image,hash,Console.WriteLine,port);
    Console.WriteLine("PASS: live SSH password, verified host, image upload and authenticated sudo publication");
}
