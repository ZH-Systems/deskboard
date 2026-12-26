using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Windows.Storage;

namespace ZatchBridge;
public sealed class Macro
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Target { get; set; } = "";
    public string[] Arguments { get; set; } = [];
    public bool Confirm { get; set; } = true;
}
public sealed class Config
{
    public string Broker { get; set; } = "";
    public int Port { get; set; } = 8883;
    public string Username { get; set; } = "windows";
    public string Password { get; set; } = "";
    public string CaFile { get; set; } = "ca.crt";
    public int IntervalSeconds { get; set; } = 5;
    public bool ForwardNotifications { get; set; } = true;
    public bool IncludeMessageBody { get; set; }
    public string[] AllowedApps { get; set; } = ["Teams","Discord"];
    public string[] RequiredKeywords { get; set; } = [];
    public Macro[] Macros { get; set; } = [];
    public static string SettingsFolder
    {
        get
        {
            try { return ApplicationData.Current.LocalFolder.Path; }
            catch { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ZatchBridge"); }
        }
    }
    public static string FilePath => Path.Combine(SettingsFolder,"config.json");
    public static void Ensure()
    {
        Directory.CreateDirectory(SettingsFolder);
        if (!File.Exists(FilePath)) File.Copy(Path.Combine(AppContext.BaseDirectory,"config.example.json"),FilePath);
    }
    public static Config Read()
    {
        var c = JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath),new JsonSerializerOptions{PropertyNameCaseInsensitive=true})
                ?? throw new InvalidDataException("Missing configuration.");
        if(string.IsNullOrWhiteSpace(c.Broker)||c.Port is <1 or >65535||c.Username!="windows"||string.IsNullOrWhiteSpace(c.Password)||c.Password=="REPLACE_ME")
            throw new InvalidDataException("Configure the broker address, port and Windows credential.");
        c.CaFile=Path.GetFullPath(c.CaFile,SettingsFolder);
        if(!File.Exists(c.CaFile)) throw new InvalidDataException("Copy the broker CA certificate to the settings folder.");
        c.IntervalSeconds=Math.Clamp(c.IntervalSeconds,2,60);
        if(c.Macros.Length>20 || c.Macros.Select(m=>m.Id).Distinct().Count()!=c.Macros.Length)
            throw new InvalidDataException("Use at most 20 unique macro IDs.");
        foreach(var m in c.Macros)
        {
            if(!Regex.IsMatch(m.Id,@"^[A-Za-z0-9_.-]{1,96}$")||m.Label.Length is <1 or >63)
                throw new InvalidDataException("Invalid macro ID or label.");
            if(m.Kind=="builtin"&&new[]{"lock","mute","volumeup","volumedown"}.Contains(m.Target)) continue;
            if(m.Kind=="uri"&&new[]{"msteams:","discord:"}.Contains(m.Target)) continue;
            if(m.Kind=="process"&&Path.IsPathFullyQualified(m.Target)&&File.Exists(m.Target)&&
                string.Equals(Path.GetExtension(m.Target),".exe",StringComparison.OrdinalIgnoreCase)&&m.Confirm) continue;
            throw new InvalidDataException($"Unsupported macro: {m.Id}. Process actions require confirmation and a full executable path.");
        }
        return c;
    }
}
