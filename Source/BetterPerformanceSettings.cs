using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace BaroTurbo;

internal sealed class BetterPerformanceConfig
{
    public bool OptimizationsEnabled { get; set; } = true;
    public bool ThirdPartyModOptimizationsEnabled { get; set; } = true;
#if CLIENT
    public bool HudCacheEnabled { get; set; } = true;
    public int FrameLimitMode { get; set; } = ClientFrameLimitOpt.AutoMode;
#endif
}

internal static class BetterPerformanceSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    internal static event Action? Changed;

    internal static string GetDataPath(string fileName) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Daedalic Entertainment GmbH",
        "Barotrauma",
        fileName);

    internal static string ConfigPath => GetDataPath(
#if CLIENT
        "BetterPerformance.Client.json");
#else
        "BetterPerformance.Server.json");
#endif

    internal static BetterPerformanceConfig Load()
    {
        string path = ConfigPath;
        if (!File.Exists(path))
        {
            return new BetterPerformanceConfig();
        }

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            BetterPerformanceConfig? cfg = JsonSerializer.Deserialize<BetterPerformanceConfig>(json, JsonOptions);
            if (cfg == null)
            {
                return new BetterPerformanceConfig();
            }

#if CLIENT
            if (!ClientFrameLimitOpt.IsValidFrameLimitMode(cfg.FrameLimitMode))
            {
                cfg.FrameLimitMode = ClientFrameLimitOpt.AutoMode;
            }
#endif
            return cfg;
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"Failed loading settings from {path}: {ex.Message}");
            return new BetterPerformanceConfig();
        }
    }

    internal static void Apply(BetterPerformanceConfig cfg, bool save, bool resetForceIgnore = false)
    {
#if CLIENT
        ClientDrawMapAndHudCacheOpt.SetHudCacheEnabled(cfg.HudCacheEnabled);
        int mode = ClientFrameLimitOpt.IsValidFrameLimitMode(cfg.FrameLimitMode)
            ? cfg.FrameLimitMode
            : ClientFrameLimitOpt.AutoMode;
        ClientFrameLimitOpt.TrySetFrameLimitMode(mode);
#endif
        BaroTurboPlugin.ApplyRuntimeSettings(
            cfg.OptimizationsEnabled,
            cfg.ThirdPartyModOptimizationsEnabled,
            resetForceIgnore);
        if (save)
        {
            SaveCurrent();
        }
        NotifyChanged();
    }

    internal static void SetOptimizationsEnabled(bool enabled, bool forceIgnoreFingerprints = false)
    {
        BaroTurboPlugin.SetOptimizationsEnabledFromSettings(enabled, forceIgnoreFingerprints);
        SaveCurrent();
        NotifyChanged();
    }

    internal static void SetThirdPartyModOptimizationsEnabled(bool enabled)
    {
        BaroTurboPlugin.SetThirdPartyModOptimizationsEnabledFromSettings(enabled);
        SaveCurrent();
        NotifyChanged();
    }

#if CLIENT
    internal static void SetHudCacheEnabled(bool enabled)
    {
        ClientDrawMapAndHudCacheOpt.SetHudCacheEnabled(enabled);
        SaveCurrent();
        NotifyChanged();
    }

    internal static bool TrySetFrameLimitMode(int mode)
    {
        if (!ClientFrameLimitOpt.TrySetFrameLimitMode(mode))
        {
            return false;
        }

        SaveCurrent();
        NotifyChanged();
        return true;
    }
#endif

    internal static void ResetDefaults()
    {
        Apply(new BetterPerformanceConfig(), save: true, resetForceIgnore: true);
    }

    internal static void ClearSubscribers()
    {
        Changed = null;
    }

    private static void SaveCurrent()
    {
        string path = ConfigPath;
        string tmpPath = path + ".tmp";
        try
        {
            var cfg = new BetterPerformanceConfig
            {
                OptimizationsEnabled = BaroTurboPlugin.TurboEnabled,
                ThirdPartyModOptimizationsEnabled = BaroTurboPlugin.ThirdPartyModOptimizationsEnabled,
#if CLIENT
                HudCacheEnabled = ClientDrawMapAndHudCacheOpt.HudCacheEnabled,
                FrameLimitMode = ClientFrameLimitOpt.FrameLimitOverrideMode,
#endif
            };

            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(cfg, JsonOptions);
            File.WriteAllText(tmpPath, json, Encoding.UTF8);
            File.Move(tmpPath, path, overwrite: true);
        }
        catch (Exception ex)
        {
            try
            {
                if (File.Exists(tmpPath)) { File.Delete(tmpPath); }
            }
            catch
            {
            }
            BaroTurboPlugin.LogWarning($"Failed saving settings to {path}: {ex.Message}");
        }
    }

    private static void NotifyChanged()
    {
        Changed?.Invoke();
    }
}
