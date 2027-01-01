using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ZatchBridge;
public sealed class DeviceReport
{
    [JsonPropertyName("v")] public int V { get; set; }
    [JsonPropertyName("ts")] public long Ts { get; set; }
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("elf_sha256")] public string ElfSha256 { get; set; } = "";
    [JsonPropertyName("slot")] public string Slot { get; set; } = "";
    [JsonPropertyName("verified")] public bool Verified { get; set; }
    [JsonPropertyName("busy")] public bool Busy { get; set; }
    public bool Valid=>V==1&&Version is {Length: >0 and <=31}&&ElfSha256 is {Length:64}&&
        Regex.IsMatch(ElfSha256,@"\A[0-9a-f]{64}\z")&&Slot is {Length: >0 and <=16};
    public bool Fresh {get{long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();return Valid&&Ts>=now-25&&Ts<=now+10;}}
    public string Description=>$"{Version} | Build {ElfSha256[..12]} | {Slot}"+(Verified?"":" | Boot pending");
}
internal sealed class InstallAttempt(string id)
{
    public string Id {get;}=id;
    public volatile string? State;
    public volatile string? Detail;
}
