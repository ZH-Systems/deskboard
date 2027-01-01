using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace ZatchBridge;

// Only keys already accepted by OpenSSH, or an independently verified explicit
// SHA256 pin, are trusted. Never trust a key obtained from the current connection.
internal sealed class SshHostTrust
{
    private readonly HashSet<string> trusted;
    private readonly HashSet<string> revoked;
    internal HashSet<string> Algorithms { get; }

    private SshHostTrust(HashSet<string> trusted, HashSet<string> revoked, HashSet<string> algorithms)
    { this.trusted=trusted;this.revoked=revoked;Algorithms=algorithms; }

    internal bool Accepts(string fingerprint)=>trusted.Contains(fingerprint)&&!revoked.Contains(fingerprint);

    internal static SshHostTrust FromMatchedRecords(string records,string explicitPin)
    {
        var keys=new List<(string Algorithm,string Fingerprint,bool Revoked)>();
        foreach(string line in records.Split('\n'))
        {
            var fields=line.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if(fields.Length<3||fields[0].StartsWith('#'))continue;
            bool marked=fields[0].StartsWith('@');
            if(marked&&(fields[0]!="@revoked"||fields.Length<4))continue;
            int offset=marked?1:0;
            try{
                var fingerprint=Convert.ToBase64String(SHA256.HashData(Convert.FromBase64String(fields[offset+2]))).TrimEnd('=');
                keys.Add((fields[offset+1],fingerprint,marked));
            }catch(FormatException){/* Malformed key is never accepted. */}
        }
        var revoked=keys.Where(k=>k.Revoked).Select(k=>k.Fingerprint).ToHashSet(StringComparer.Ordinal);
        if(explicitPin.Length!=0&&!Regex.IsMatch(explicitPin,@"\ASHA256:[A-Za-z0-9+/]{43}\z"))
            throw new InvalidDataException("SSH host fingerprint must be the SHA256: value from the trusted server.");
        var selected=keys.Where(k=>!k.Revoked&&!revoked.Contains(k.Fingerprint)&&
            (explicitPin.Length==0||k.Fingerprint==explicitPin[7..])).ToArray();
        var trusted=selected.Select(k=>k.Fingerprint).ToHashSet(StringComparer.Ordinal);
        if(explicitPin.Length!=0&&!revoked.Contains(explicitPin[7..]))trusted.Add(explicitPin[7..]);
        if(trusted.Count==0)throw new InvalidDataException("No trusted SSH host key found. Verify the server fingerprint locally and enter it in the SSH host fingerprint field.");
        var algorithms=selected.Select(k=>k.Algorithm).ToHashSet(StringComparer.Ordinal);
        return new(trusted,revoked,algorithms);
    }

    internal static async Task<SshHostTrust> LoadAsync(string host,string explicitPin)
    {
        string sshKeygen=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"System32","OpenSSH","ssh-keygen.exe");
        string directory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".ssh");
        string records="";
        if(File.Exists(sshKeygen))
        {
            foreach(string name in new[]{"known_hosts","known_hosts2"})
            {
                string path=Path.Combine(directory,name);
                if(!File.Exists(path))continue;
                // OpenSSH itself handles hashed addresses, pattern matching and revocations.
                var info=new ProcessStartInfo(sshKeygen){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
                foreach(string arg in new[]{"-F",host,"-f",path})info.ArgumentList.Add(arg);
                using var process=Process.Start(info)??throw new InvalidOperationException("Could not read OpenSSH known_hosts.");
                var output=process.StandardOutput.ReadToEndAsync();
                var error=process.StandardError.ReadToEndAsync();
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try{await process.WaitForExitAsync(timeout.Token);}
                catch(OperationCanceledException){process.Kill();throw new TimeoutException("Reading SSH known_hosts timed out.");}
                string found=await output;
                string diagnostic=await error;
                if(process.ExitCode is not (0 or 1)||diagnostic.Length>0)
                    throw new InvalidOperationException("OpenSSH could not read known_hosts. Check that file before using password mode.");
                records+=found+"\n";
            }
        }
        return FromMatchedRecords(records,explicitPin);
    }

    internal bool AllowsAlgorithm(string name)
    {
        // No certificate algorithms, legacy DSA or SHA-1 RSA signatures.
        string keyType=name.StartsWith("rsa-sha2-",StringComparison.Ordinal)?"ssh-rsa":name;
        bool modern=name is "ssh-ed25519" or "ecdsa-sha2-nistp256" or "ecdsa-sha2-nistp384" or "ecdsa-sha2-nistp521" or "rsa-sha2-256" or "rsa-sha2-512";
        return modern&&(Algorithms.Count==0||Algorithms.Contains(keyType));
    }
}
