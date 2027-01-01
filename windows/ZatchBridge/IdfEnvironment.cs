using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ZatchBridge;

/// <summary>Resolve an already installed Python environment for the selected ESP-IDF release.</summary>
public static class IdfEnvironment
{
    public static string ReadVersion(string framework)
    {
        var versionFile=Path.Combine(framework,"version.txt");
        if(File.Exists(versionFile))
        {
            var version=Regex.Match(File.ReadAllText(versionFile).Trim(),@"\Av(\d+\.\d+)");
            if(version.Success)return version.Groups[1].Value;
        }
        var header=Path.Combine(framework,"components","esp_common","include","esp_idf_version.h");
        if(File.Exists(header))
        {
            var source=File.ReadAllText(header);
            var major=Regex.Match(source,@"^#define\s+ESP_IDF_VERSION_MAJOR\s+(\d+)",RegexOptions.Multiline);
            var minor=Regex.Match(source,@"^#define\s+ESP_IDF_VERSION_MINOR\s+(\d+)",RegexOptions.Multiline);
            if(major.Success&&minor.Success)return major.Groups[1].Value+"."+minor.Groups[1].Value;
        }
        throw new InvalidDataException("Could not determine the selected ESP-IDF framework version.");
    }

    private static bool Compatible(string path,string version)
    {
        if(string.IsNullOrWhiteSpace(path)||!Path.IsPathFullyQualified(path)||
           !File.Exists(Path.Combine(path,"Scripts","python.exe")))return false;
        var marker=Path.Combine(path,"idf_version.txt");
        if(File.Exists(marker))return File.ReadAllText(marker).Trim()==version;
        // Older environments may lack the marker, but must have an IDF-specific name.
        return Regex.IsMatch(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)),
            @"\Aidf"+Regex.Escape(version)+@"_py\d+\.\d+_env\z",RegexOptions.IgnoreCase);
    }

    public static string Resolve(string framework,string tools,string explicitEnvironment,string? inheritedEnvironment)
    {
        var version=ReadVersion(framework);
        if(!string.IsNullOrWhiteSpace(explicitEnvironment))
        {
            if(!Compatible(explicitEnvironment,version))
                throw new InvalidDataException("The selected Python environment must contain Scripts\\python.exe and match ESP-IDF "+version+".");
            return Path.GetFullPath(explicitEnvironment);
        }
        if(inheritedEnvironment!=null&&Compatible(inheritedEnvironment,version))
            return Path.GetFullPath(inheritedEnvironment);

        if(string.IsNullOrWhiteSpace(tools))tools=Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".espressif");
        var root=Path.Combine(tools,"python_env");
        var candidates=Directory.Exists(root)?Directory.EnumerateDirectories(root)
            .Where(p=>Compatible(p,version)).OrderBy(p=>p,StringComparer.OrdinalIgnoreCase).ToArray():[];
        if(candidates.Length==1)return candidates[0];
        if(candidates.Length>1)
            throw new InvalidDataException("Multiple installed Python environments match ESP-IDF "+version+
                ". Enter the environment folder shown in your working ESP-IDF PowerShell ($env:IDF_PYTHON_ENV_PATH): "+
                string.Join("; ",candidates));
        throw new InvalidDataException("No installed Python environment for ESP-IDF "+version+
            " was found in "+root+". Enter the environment folder from your working ESP-IDF PowerShell.");
    }
}
