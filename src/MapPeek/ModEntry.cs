using System.Reflection;
using HarmonyLib;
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

        _harmony = new Harmony(HarmonyId);
        _harmony.PatchAll(Assembly.GetExecutingAssembly());
        Log.Info("[MapPeek] Initialized successfully (read-only UI mode, affects_gameplay=false).");
    }
}
