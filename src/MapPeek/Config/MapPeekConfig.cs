using MapPeek.Core;
using MegaCrit.Sts2.Core.Map;

namespace MapPeek.Config;

/// <summary>
/// Persisted user configuration for MapPeek (pure local UI display settings; never affects gameplay or RNG).
/// </summary>
public sealed class MapPeekConfig
{
    public const int MinBadgeFontSize = 9;
    public const int MaxBadgeFontSize = 16;
    public const int MinBadgeMaxChars = 4;
    public const int MaxBadgeMaxChars = 16;
    public const int MinBadgeOpacityPercent = 30;
    public const int MaxBadgeOpacityPercent = 100;
    public const int TooltipBranchesMin = 1;
    public const int TooltipBranchesMax = 10;
    public const int MinQueueNormalCount = 1;
    public const int MaxQueueNormalCount = 12;
    public const int MinQueueEliteCount = 1;
    public const int MaxQueueEliteCount = 8;
    public const int MinQueueUnknownCount = 1;
    public const int MaxQueueUnknownCount = 10;

    // General
    public bool Enabled { get; set; } = true;
    public BadgeDisplayMode DefaultBadgeMode { get; set; } = BadgeDisplayMode.AllReachable;
    public bool RememberRuntimeToggleChanges { get; set; } = true;

    // Map node badges
    public bool ShowMonsterBadges { get; set; } = true;
    public bool ShowEliteBadges { get; set; } = true;
    public bool ShowUnknownBadges { get; set; } = true;
    public bool ShowBossBadges { get; set; } = true;
    public int BadgeFontSize { get; set; } = 11;
    public int BadgeMaxChars { get; set; } = 9;
    public int BadgeOpacityPercent { get; set; } = 85;
    public bool HideBadgesOnNodeHover { get; set; } = true;

    // Hover tooltip
    public bool ShowHoverTip { get; set; } = true;
    public bool ShowUnreachableHoverTip { get; set; } = true;
    public bool ShowMonsterDetailsInTooltip { get; set; } = true;
    public int MaxTooltipBranches { get; set; } = 5;

    // Toolbar & act queue panel
    public bool ShowToolbar { get; set; } = true;
    public bool DefaultQueuePanelExpanded { get; set; } = false;
    public int QueueNormalCount { get; set; } = 8;
    public int QueueEliteCount { get; set; } = 5;
    public int QueueUnknownCount { get; set; } = 6;

    // Hotkeys
    public bool EnableHotkeys { get; set; } = true;
    public string CycleModeHotkey { get; set; } = "F8";
    public string ToggleQueuePanelHotkey { get; set; } = "F9";

    public static MapPeekConfig CreateDefault() => new();

    public void ResetToDefaults()
    {
        var defaults = CreateDefault();
        Enabled = defaults.Enabled;
        DefaultBadgeMode = defaults.DefaultBadgeMode;
        RememberRuntimeToggleChanges = defaults.RememberRuntimeToggleChanges;
        ShowMonsterBadges = defaults.ShowMonsterBadges;
        ShowEliteBadges = defaults.ShowEliteBadges;
        ShowUnknownBadges = defaults.ShowUnknownBadges;
        ShowBossBadges = defaults.ShowBossBadges;
        BadgeFontSize = defaults.BadgeFontSize;
        BadgeMaxChars = defaults.BadgeMaxChars;
        BadgeOpacityPercent = defaults.BadgeOpacityPercent;
        HideBadgesOnNodeHover = defaults.HideBadgesOnNodeHover;
        ShowHoverTip = defaults.ShowHoverTip;
        ShowUnreachableHoverTip = defaults.ShowUnreachableHoverTip;
        ShowMonsterDetailsInTooltip = defaults.ShowMonsterDetailsInTooltip;
        MaxTooltipBranches = defaults.MaxTooltipBranches;
        ShowToolbar = defaults.ShowToolbar;
        DefaultQueuePanelExpanded = defaults.DefaultQueuePanelExpanded;
        QueueNormalCount = defaults.QueueNormalCount;
        QueueEliteCount = defaults.QueueEliteCount;
        QueueUnknownCount = defaults.QueueUnknownCount;
        EnableHotkeys = defaults.EnableHotkeys;
        CycleModeHotkey = defaults.CycleModeHotkey;
        ToggleQueuePanelHotkey = defaults.ToggleQueuePanelHotkey;
    }

    public void Sanitize()
    {
        if (!Enum.IsDefined(typeof(BadgeDisplayMode), DefaultBadgeMode))
            DefaultBadgeMode = BadgeDisplayMode.AllReachable;

        BadgeFontSize = Math.Clamp(BadgeFontSize, MinBadgeFontSize, MaxBadgeFontSize);
        BadgeMaxChars = Math.Clamp(BadgeMaxChars, MinBadgeMaxChars, MaxBadgeMaxChars);
        BadgeOpacityPercent = Math.Clamp(BadgeOpacityPercent, MinBadgeOpacityPercent, MaxBadgeOpacityPercent);
        MaxTooltipBranches = Math.Clamp(MaxTooltipBranches, TooltipBranchesMin, TooltipBranchesMax);
        QueueNormalCount = Math.Clamp(QueueNormalCount, MinQueueNormalCount, MaxQueueNormalCount);
        QueueEliteCount = Math.Clamp(QueueEliteCount, MinQueueEliteCount, MaxQueueEliteCount);
        QueueUnknownCount = Math.Clamp(QueueUnknownCount, MinQueueUnknownCount, MaxQueueUnknownCount);

        CycleModeHotkey = (CycleModeHotkey ?? string.Empty).Trim();
        ToggleQueuePanelHotkey = (ToggleQueuePanelHotkey ?? string.Empty).Trim();
    }

    public bool ShouldShowBadgeFor(MapPointType pointType) => pointType switch
    {
        MapPointType.Monster => ShowMonsterBadges,
        MapPointType.Elite => ShowEliteBadges,
        MapPointType.Unknown => ShowUnknownBadges,
        MapPointType.Boss => ShowBossBadges,
        _ => false
    };
}
