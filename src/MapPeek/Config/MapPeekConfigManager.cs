using System.Text.Json;
using MegaCrit.Sts2.Core.Logging;
using STS2RitsuLib;
using STS2RitsuLib.Data;
using STS2RitsuLib.Utils.Persistence;

namespace MapPeek.Config;

/// <summary>
/// Manages MapPeek configuration persistence via RitsuLib's ModDataStore (SaveScope.Global)
/// with resilient fallback for missing/corrupt files or headless unit test execution.
/// </summary>
public static class MapPeekConfigManager
{
    public const string ModId = "MapPeek";
    public const string DataKey = "settings";
    public const string FileName = "settings.json";

    private static readonly JsonSerializerOptions FallbackJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static ModDataStore? _store;
    private static MapPeekConfig _fallbackConfig = MapPeekConfig.CreateDefault();
    private static string? _fileBackendPath;
    private static bool _initialized;

    /// <summary>
    /// Raised whenever configuration changes. Argument indicates whether cached map snapshots must be rebuilt.
    /// </summary>
    public static event Action<bool>? ConfigChanged;

    public static bool IsUsingRitsuStore => _store != null;

    public static MapPeekConfig Current
    {
        get
        {
            if (_store != null)
            {
                try
                {
                    MapPeekConfig? stored = _store.Get<MapPeekConfig>(DataKey);
                    if (stored != null)
                    {
                        stored.Sanitize();
                        return stored;
                    }
                }
                catch (Exception ex)
                {
                    Log.Error($"[MapPeek] Failed reading config from RitsuLib ModDataStore, using fallback: {ex.Message}");
                }
            }

            _fallbackConfig.Sanitize();
            return _fallbackConfig;
        }
    }

    public static void Initialize()
    {
        if (_initialized)
            return;

        _initialized = true;
        _fileBackendPath = null;

        try
        {
            using (RitsuLibFramework.BeginModDataRegistration(ModId))
            {
                ModDataStore store = RitsuLibFramework.GetDataStore(ModId);
                store.Register(
                    DataKey,
                    FileName,
                    SaveScope.Global,
                    defaultFactory: MapPeekConfig.CreateDefault,
                    autoCreateIfMissing: true);
                _store = store;
            }

            MapPeekConfig loaded = Current;
            loaded.Sanitize();
            Log.Info($"[MapPeek] Config initialized via RitsuLib ModDataStore (modId={ModId}, file={FileName}, scope=Global).");
        }
        catch (Exception ex)
        {
            _store = null;
            _fallbackConfig = MapPeekConfig.CreateDefault();
            Log.Error($"[MapPeek] Failed to initialize RitsuLib ModDataStore; falling back to in-memory defaults: {ex}");
        }
    }

    /// <summary>
    /// Initializes a standalone file-backed config store for automated tests without requiring Godot's user:// runtime.
    /// </summary>
    internal static void InitializeWithFileBackendForTests(string filePath)
    {
        _store = null;
        _fileBackendPath = filePath;
        _initialized = true;

        if (!File.Exists(filePath))
        {
            _fallbackConfig = MapPeekConfig.CreateDefault();
            SaveToFileBackend();
            return;
        }

        try
        {
            string json = File.ReadAllText(filePath);
            MapPeekConfig? parsed = JsonSerializer.Deserialize<MapPeekConfig>(json, FallbackJsonOptions);
            _fallbackConfig = parsed ?? MapPeekConfig.CreateDefault();
            _fallbackConfig.Sanitize();
        }
        catch
        {
            _fallbackConfig = MapPeekConfig.CreateDefault();
            SaveToFileBackend();
        }
    }

    internal static void ResetForTests()
    {
        _store = null;
        _fileBackendPath = null;
        _fallbackConfig = MapPeekConfig.CreateDefault();
        _initialized = false;
    }

    public static void Modify(Action<MapPeekConfig> mutator, bool invalidateSnapshot = false, bool saveImmediately = true)
    {
        if (mutator == null)
            return;

        if (_store != null)
        {
            try
            {
                _store.Modify<MapPeekConfig>(DataKey, cfg =>
                {
                    mutator(cfg);
                    cfg.Sanitize();
                });
            }
            catch (Exception ex)
            {
                Log.Error($"[MapPeek] Failed modifying config in RitsuLib ModDataStore: {ex}");
                mutator(_fallbackConfig);
                _fallbackConfig.Sanitize();
            }
        }
        else
        {
            mutator(_fallbackConfig);
            _fallbackConfig.Sanitize();
        }

        if (saveImmediately)
            Save();

        NotifyConfigChanged(invalidateSnapshot);
    }

    public static void Save()
    {
        if (_store != null)
        {
            try
            {
                _store.Save(DataKey);
                return;
            }
            catch (Exception ex)
            {
                Log.Error($"[MapPeek] Failed saving config to RitsuLib ModDataStore: {ex}");
            }
        }

        if (!string.IsNullOrEmpty(_fileBackendPath))
            SaveToFileBackend();
    }

    public static void ResetToDefaults()
    {
        Modify(cfg => cfg.ResetToDefaults(), invalidateSnapshot: true, saveImmediately: true);
    }

    private static void SaveToFileBackend()
    {
        if (string.IsNullOrEmpty(_fileBackendPath))
            return;

        string? dir = Path.GetDirectoryName(_fileBackendPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tempPath = _fileBackendPath + ".tmp";
        string json = JsonSerializer.Serialize(_fallbackConfig, FallbackJsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _fileBackendPath, overwrite: true);
    }

    private static void NotifyConfigChanged(bool invalidateSnapshot)
    {
        try
        {
            ConfigChanged?.Invoke(invalidateSnapshot);
        }
        catch (Exception ex)
        {
            Log.Error($"[MapPeek] Error in ConfigChanged subscriber: {ex}");
        }
    }
}
