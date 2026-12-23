using Godot;
using HarmonyLib;
using MapPeek.Config;
using MapPeek.UI;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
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
    [HarmonyPatch(typeof(NMapPoint), "OnUnfocus")]
    private static void NMapPoint_OnUnfocus_Postfix(NMapPoint __instance)
    {
        try
        {
            MapOverlayManager.OnPointUnfocused(__instance);
        }
        catch (Exception ex)
        {
            Log.Error($"[MapPeek] NMapPoint.OnUnfocus patch error: {ex}");
        }
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(NHoverTipSet), nameof(NHoverTipSet.Remove))]
    private static void NHoverTipSet_Remove_Postfix(Control owner)
    {
        try
        {
            MapOverlayManager.OnHoverTipCleared(owner);
        }
        catch (Exception ex)
        {
            Log.Error($"[MapPeek] NHoverTipSet.Remove patch error: {ex}");
        }
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(NHoverTipSet), nameof(NHoverTipSet.Clear))]
    private static void NHoverTipSet_Clear_Postfix()
    {
        try
        {
            MapOverlayManager.OnHoverTipCleared(null);
        }
        catch (Exception ex)
        {
            Log.Error($"[MapPeek] NHoverTipSet.Clear patch error: {ex}");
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

            MapPeekConfig cfg = MapPeekConfigManager.Current;
            if (!cfg.Enabled || !cfg.EnableHotkeys)
                return;

            if (inputEvent is InputEventKey { Pressed: true, Echo: false } keyEvent)
            {
                if (HotkeyMatcher.Matches(keyEvent, cfg.CycleModeHotkey))
                    MapOverlayManager.CycleDisplayMode();
                else if (HotkeyMatcher.Matches(keyEvent, cfg.ToggleQueuePanelHotkey))
                    MapOverlayManager.ToggleQueuePanel();
            }
        }
        catch (Exception ex)
        {
            Log.Error($"[MapPeek] NMapScreen._Input patch error: {ex}");
        }
    }
}
