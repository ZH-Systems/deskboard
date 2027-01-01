using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ZatchBridge;

internal sealed record DockerSelection(string Mode,string[] Names)
{
    internal static bool ValidName(string? name)=>name!=null&&Regex.IsMatch(name,@"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,62}\z");
    internal bool Valid(int limit)=>limit is >=0 and <=32&&Mode is "all" or "selected"&&
        Names!=null&&Names.Length<=limit&&Names.All(ValidName)&&
        Names.Distinct(StringComparer.Ordinal).Count()==Names.Length&&(Mode!="all"||Names.Length==0);
}

internal sealed class DockerCatalog
{
    [JsonPropertyName("v")] public int V {get;set;}
    [JsonPropertyName("ts")] public long Ts {get;set;}
    [JsonPropertyName("docker_monitoring")] public string Monitoring {get;set;}="";
    [JsonPropertyName("containers")] public string[] Containers {get;set;}=[];
    [JsonPropertyName("mode")] public string Mode {get;set;}="";
    [JsonPropertyName("selected")] public string[] Selected {get;set;}=[];
    [JsonPropertyName("limit")] public int Limit {get;set;}
    [JsonPropertyName("visible")] public int Visible {get;set;}
    [JsonPropertyName("inventory_capped")] public bool InventoryCapped {get;set;}
    internal bool Valid=>V==1&&Monitoring is "enabled" or "disabled" or "unavailable"&&
        Containers!=null&&Containers.Length<=128&&Containers.All(DockerSelection.ValidName)&&
        Containers.Distinct(StringComparer.Ordinal).Count()==Containers.Length&&
        Limit is >=0 and <=32&&Visible>=0&&Visible<=Limit&&Visible<=Containers.Length&&
        new DockerSelection(Mode,Selected).Valid(32);
    internal bool Fresh {get{long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();return Valid&&Ts>=now-75&&Ts<=now+10;}}
}

internal sealed class DockerSelectionAttempt(string id)
{
    internal string Id {get;}=id;
    internal TaskCompletionSource<string?> Result {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
}
