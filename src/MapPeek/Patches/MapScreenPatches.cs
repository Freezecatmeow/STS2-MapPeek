using Godot;
using HarmonyLib;
using MapPeek.UI;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;

namespace MapPeek.Patches;

[HarmonyPatch]
internal static class MapScreenPatches
{
    private static readonly System.Reflection.MethodInfo? PointIsInputAllowedMethod =
        AccessTools.Method(typeof(NMapPoint), "IsInputAllowed");

    [HarmonyPostfix]
    [HarmonyPatch(typeof(NMapPoint), "OnFocus")]
    private static void NMapPoint_OnFocus_Postfix(NMapPoint __instance)
    {
        try
        {
            if (PointIsInputAllowedMethod != null && PointIsInputAllowedMethod.Invoke(__instance, null) is bool allowed && !allowed)
                return;

            MapOverlayManager.ShowHoverTipForPoint(__instance);
        }
        catch (Exception ex)
        {
            Log.Error($"[MapPeek] NMapPoint.OnFocus patch error: {ex}");
        }
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.SetMap))]
    private static void NMapScreen_SetMap_Postfix(NMapScreen __instance)
    {
        try
        {
            MapOverlayManager.RefreshScreen(__instance, invalidateCache: true);
        }
        catch (Exception ex)
        {
            Log.Error($"[MapPeek] NMapScreen.SetMap patch error: {ex}");
        }
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.Open))]
    private static void NMapScreen_Open_Postfix(NMapScreen __instance)
    {
        try
        {
            MapOverlayManager.RefreshScreen(__instance, invalidateCache: true);
        }
        catch (Exception ex)
        {
            Log.Error($"[MapPeek] NMapScreen.Open patch error: {ex}");
        }
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(NMapScreen), "RecalculateTravelability")]
    private static void NMapScreen_RecalculateTravelability_Postfix(NMapScreen __instance)
    {
        try
        {
            MapOverlayManager.RefreshScreen(__instance, invalidateCache: true);
        }
        catch (Exception ex)
        {
            Log.Error($"[MapPeek] NMapScreen.RecalculateTravelability patch error: {ex}");
        }
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.Close))]
    private static void NMapScreen_Close_Postfix(NMapScreen __instance)
    {
        try
        {
            MapOverlayManager.OnMapClosed(__instance);
        }
        catch (Exception ex)
        {
            Log.Error($"[MapPeek] NMapScreen.Close patch error: {ex}");
        }
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.CleanUp))]
    private static void NMapScreen_CleanUp_Postfix(NMapScreen __instance)
    {
        try
        {
            MapOverlayManager.OnMapCleanedUp(__instance);
        }
        catch (Exception ex)
        {
            Log.Error($"[MapPeek] NMapScreen.CleanUp patch error: {ex}");
        }
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen._Input))]
    private static void NMapScreen_Input_Postfix(NMapScreen __instance, InputEvent inputEvent)
    {
        try
        {
            if (!__instance.IsOpen || !__instance.IsVisibleInTree())
                return;

            if (inputEvent is InputEventKey { Pressed: true, Echo: false } keyEvent)
            {
                if (keyEvent.Keycode == Key.F8)
                    MapOverlayManager.CycleDisplayMode();
                else if (keyEvent.Keycode == Key.F9)
                    MapOverlayManager.ToggleQueuePanel();
            }
        }
        catch (Exception ex)
        {
            Log.Error($"[MapPeek] NMapScreen._Input patch error: {ex}");
        }
    }
}
