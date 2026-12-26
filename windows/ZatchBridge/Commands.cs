using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ZatchBridge;
public sealed record Command(string Id,string Action,long Expires);
public sealed class Commands
{
    private readonly Dictionary<string,Macro> allowed;
    private readonly Dictionary<string,long> seen = new();
    private readonly object gate = new();
    public Commands(IEnumerable<Macro> macros) => allowed=macros.ToDictionary(m=>m.Id);
    public (Command? Command,string? Id,string? Error) Parse(byte[] payload)
    {
        try
        {
            using var doc=JsonDocument.Parse(payload);
            var root=doc.RootElement;
            if(root.GetProperty("v").GetInt32()!=1) return (null,null,"invalid protocol");
            string id=root.GetProperty("id").GetString()??"", action=root.GetProperty("action").GetString()??"";
            long expires=root.GetProperty("expires").GetInt64(), now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if(!Regex.IsMatch(id,@"^[A-Za-z0-9_-]{1,64}$")) return (null,null,"invalid id");
            if(expires<now||expires>now+60) return (null,id,"expired or invalid timestamp");
            if(!allowed.ContainsKey(action)) return (null,id,"action not allowed");
            lock(gate)
            {
                foreach(var old in seen.Where(x=>x.Value<now).Select(x=>x.Key).ToArray()) seen.Remove(old);
                if(seen.ContainsKey(id)) return (null,id,"duplicate");
                seen[id]=now+120;
            }
            return (new(id,action,expires),id,null);
        }
        catch(JsonException) {return (null,null,"invalid request");}
        catch(InvalidOperationException) {return (null,null,"invalid request");}
        catch(KeyNotFoundException) {return (null,null,"invalid request");}
        catch(FormatException) {return (null,null,"invalid request");}
    }
    public void Execute(Command cmd)
    {
        if(cmd.Expires<DateTimeOffset.UtcNow.ToUnixTimeSeconds()) throw new InvalidOperationException("Expired");
        Macro m=allowed[cmd.Action];
        switch(m.Kind)
        {
            case "builtin":
                if(m.Target=="lock"){if(!LockWorkStation())throw new InvalidOperationException("Lock failed");return;}
                byte key=m.Target switch{"mute"=>0xad,"volumedown"=>0xae,"volumeup"=>0xaf,_=>throw new InvalidOperationException("Invalid action")};
                keybd_event(key,0,0,UIntPtr.Zero);keybd_event(key,0,2,UIntPtr.Zero);return;
            case "uri": Process.Start(new ProcessStartInfo(m.Target){UseShellExecute=true});return;
            case "process":
                var p=new ProcessStartInfo(m.Target){UseShellExecute=false};
                foreach(var arg in m.Arguments)p.ArgumentList.Add(arg);
                Process.Start(p);return;
            default: throw new InvalidOperationException("Invalid action");
        }
    }
    [DllImport("user32.dll")]private static extern bool LockWorkStation();
    [DllImport("user32.dll")]private static extern void keybd_event(byte bVk,byte bScan,uint dwFlags,UIntPtr dwExtraInfo);
}
