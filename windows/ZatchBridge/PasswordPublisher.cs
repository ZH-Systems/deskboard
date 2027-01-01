using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace ZatchBridge;

internal static class PasswordPublisher
{
    internal static void ValidatePassword(string password)
    {
        if(password.Length==0||password.Length>1024||password.IndexOfAny(['\r','\n','\0'])>=0)
            throw new InvalidDataException("Enter a single-line SSH/sudo password, or leave it blank for interactive SSH.");
    }

    // Never put the password into a command line, environment variable, on disk,
    // or in the build process. The SSH library sends it after host verification.
    internal static async Task PublishAsync(string server,string password,SshHostTrust trust,string imagePath,string hash,Action<string> progress,int port=22)
    {
        ValidatePassword(password);
        if(!Regex.IsMatch(server,@"\A[A-Za-z0-9_][A-Za-z0-9_.-]*@[A-Za-z0-9][A-Za-z0-9.-]*\z")||
           !Regex.IsMatch(hash,@"\A[0-9a-f]{64}\z"))throw new InvalidDataException("Invalid publication target or image identity.");
        var parts=server.Split('@');
        var info=new PasswordConnectionInfo(parts[1],port,parts[0],password){Timeout=TimeSpan.FromSeconds(15)};
        foreach(var algorithm in info.HostKeyAlgorithms.Keys.ToArray())
            if(!trust.AllowsAlgorithm(algorithm))info.HostKeyAlgorithms.Remove(algorithm);
        if(info.HostKeyAlgorithms.Count==0)throw new InvalidOperationException("No supported trusted SSH host key. Verify the server's modern host key.");
        // Hash the exact bytes that will be uploaded, not a second reopening.
        byte[] image;
        using(var file=File.OpenRead(imagePath))
        {
            if(file.Length is <288 or >0x600000)throw new InvalidDataException("Firmware image size does not fit an OTA slot.");
            image=new byte[(int)file.Length];await file.ReadExactlyAsync(image);
        }
        try{
            if(!Convert.ToHexString(SHA256.HashData(image)).Equals(hash,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Firmware changed after build validation; nothing published.");
            await Task.Run(async ()=>{
                using var client=new SshClient(info);
                bool rejected=false;
                client.HostKeyReceived+=(_,args)=>{args.CanTrust=trust.Accepts(args.FingerPrintSHA256);if(!args.CanTrust)rejected=true;};
                progress("Connecting to the trusted OTA server...");
                try{client.Connect();}
                catch(Exception) when(rejected){throw new InvalidOperationException("SSH host key does not match a trusted fingerprint. No password was sent to the untrusted server.");}
                catch(SshAuthenticationException){throw new InvalidOperationException("SSH authentication failed. Check the server password or use interactive SSH for keys/MFA.");}
                catch(SshException){throw new InvalidOperationException("SSH connection failed. Check the server and host-key settings.");}
                string id=Guid.NewGuid().ToString("N");
                // Shell commands contain only fixed text and validated hex IDs.
                // A private, unique staging directory prevents accidental collisions.
                string stage="$HOME/deskboard-ota-stage/"+id;
                string path=stage+"/firmware.bin";
                progress("Uploading validated firmware over SSH...");
                using(var upload=client.CreateCommand($"umask 077; mkdir -p \"$HOME/deskboard-ota-stage\" && chmod 700 \"$HOME/deskboard-ota-stage\" && mkdir \"{stage}\" && cat > \"{path}\""))
                {
                    upload.CommandTimeout=TimeSpan.FromSeconds(90);
                    await RunWithInputAsync(upload,image);
                    if(upload.ExitStatus!=0)throw new InvalidOperationException("Firmware upload failed. No installation requested.");
                }
                progress("Publishing the image using sudo...");
                using(var publish=client.CreateCommand($"sudo -S -k -p '' -- /usr/bin/python3 /opt/zatch-ota/publish.py \"{path}\" {hash}"))
                {
                    publish.CommandTimeout=TimeSpan.FromSeconds(60);
                    byte[] input=Encoding.UTF8.GetBytes(password+"\n");
                    try{await RunWithInputAsync(publish,input);}
                    finally{CryptographicOperations.ZeroMemory(input);}
                    if(publish.ExitStatus!=0||!publish.Result.Split('\n').Any(line=>line.Trim()=="Published SHA256: "+hash))
                        throw new InvalidOperationException("Server rejected publication or sudo authentication. Confirm the SSH and sudo passwords match; private staging file retained.");
                }
                // Cleanup is best effort, after verified publication only.
                try{
                    using var cleanup=client.CreateCommand($"rm -f \"{path}\" && rmdir \"{stage}\"");
                    cleanup.CommandTimeout=TimeSpan.FromSeconds(10);cleanup.Execute();
                }catch(SshException){}
            });
        }finally{CryptographicOperations.ZeroMemory(image);}
    }

    private static async Task RunWithInputAsync(SshCommand command,byte[] bytes)
    {
        // The dedicated SSH channel is not a terminal: password input is not
        // echoed. Closing stdin signals EOF and prevents repeated sudo prompts.
        Task execution=command.ExecuteAsync();
        try
        {
            if(!execution.IsCompleted)
            {
                using Stream input=command.CreateInputStream();
                await input.WriteAsync(bytes);
            }
            await execution;
        }
        catch(Exception ex) when(ex is SshException or IOException or InvalidOperationException)
        {
            throw new InvalidOperationException("SSH command failed or timed out. Check the server; no update was requested.");
        }
    }
}
