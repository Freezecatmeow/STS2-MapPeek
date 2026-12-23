using System.Reflection;
using HarmonyLib;
using MapPeek.Config;
using MapPeek.UI;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

namespace MapPeek;

[ModInitializer(nameof(Initialize))]
public static class ModEntry
{
    private const string HarmonyId = "com.mappeek.sts2";
    private static Harmony? _harmony;

    public static void Initialize()
    {
        if (_harmony != null)
            return;

        MapPeekConfigManager.Initialize();
        MapOverlayManager.InitializeFromConfig();
        MapPeekSettingsMenu.Register();

        _harmony = new Harmony(HarmonyId);
        _harmony.PatchAll(Assembly.GetExecutingAssembly());
        Log.Info("[MapPeek] Initialized successfully (read-only UI mode, RitsuLib settings integrated, affects_gameplay=false).");
    }
}
