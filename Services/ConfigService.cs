using System.IO;
using System.Text.Json;
using BambuMonitor.Models;

namespace BambuMonitor.Services;

public static class ConfigService
{
    private static readonly string AppDirectory = AppContext.BaseDirectory;
    private static readonly string TokenPath = Path.Combine(AppDirectory, "bambu_token.json");
    private static readonly string LanConfigPath = Path.Combine(AppDirectory, "bambu_lan_config.json");
    private static readonly string PrefsPath = Path.Combine(AppDirectory, "bambu_prefs.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static void SaveToken(AppConfig config)
    {
        var json = JsonSerializer.Serialize(config, JsonOptions);
        File.WriteAllText(TokenPath, json);
    }

    public static AppConfig? LoadToken()
    {
        if (!File.Exists(TokenPath)) return null;
        try
        {
            var json = File.ReadAllText(TokenPath);
            return JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
        }
        catch { return null; }
    }

    public static void ClearToken()
    {
        if (File.Exists(TokenPath)) File.Delete(TokenPath);
    }

    public static void SaveLanConfig(LanConfig config)
    {
        var json = JsonSerializer.Serialize(config, JsonOptions);
        File.WriteAllText(LanConfigPath, json);
    }

    public static LanConfig? LoadLanConfig()
    {
        if (!File.Exists(LanConfigPath)) return null;
        try
        {
            var json = File.ReadAllText(LanConfigPath);
            return JsonSerializer.Deserialize<LanConfig>(json, JsonOptions);
        }
        catch { return null; }
    }

    public static void ClearLanConfig()
    {
        if (File.Exists(LanConfigPath)) File.Delete(LanConfigPath);
    }

    public static void SavePrefs(AppPrefs prefs)
    {
        try
        {
            var json = JsonSerializer.Serialize(prefs, JsonOptions);
            File.WriteAllText(PrefsPath, json);
        }
        catch { /* 忽略保存失败，不影响主流程 */ }
    }

    public static AppPrefs? LoadPrefs()
    {
        if (!File.Exists(PrefsPath)) return null;
        try
        {
            var json = File.ReadAllText(PrefsPath);
            return JsonSerializer.Deserialize<AppPrefs>(json, JsonOptions);
        }
        catch { return null; }
    }
}
