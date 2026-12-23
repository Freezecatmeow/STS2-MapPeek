using MapPeek.Core;
using MegaCrit.Sts2.Core.Logging;
using STS2RitsuLib;
using STS2RitsuLib.Settings;
using STS2RitsuLib.Utils.Persistence;

namespace MapPeek.Config;

/// <summary>
/// Registers MapPeek's configuration page in RitsuLib's Mod Settings menu.
/// </summary>
public static class MapPeekSettingsMenu
{
    public const string PageId = "mappeek_main";
    private static bool _registered;

    public static void Register()
    {
        if (_registered)
            return;

        try
        {
            RitsuLibFramework.RegisterModSettings(MapPeekConfigManager.ModId, ConfigurePage, PageId);
            _registered = true;
            Log.Info($"[MapPeek] Registered RitsuLib Mod Settings page (modId={MapPeekConfigManager.ModId}, pageId={PageId}).");
        }
        catch (Exception ex)
        {
            Log.Error($"[MapPeek] Failed to register RitsuLib Mod Settings page: {ex}");
        }
    }

    private static void ConfigurePage(ModSettingsPageBuilder page)
    {
        MapPeekConfig defaults = MapPeekConfig.CreateDefault();

        page.WithTitle(ModSettingsText.Literal("MapPeek 地图透视"))
            .WithModDisplayName(ModSettingsText.Literal("MapPeek 地图透视"))
            .WithDescription(ModSettingsText.Literal(
                "纯本地只读地图透视配置：自定义节点标签筛选与样式、悬停详情、本幕队列预览与快捷键。所有选项均不修改游戏逻辑或随机数，完全兼容原版联机。"))
            .AddSection("general", section =>
            {
                section.WithTitle(ModSettingsText.Literal("核心开关与默认行为"))
                    .WithDescription(ModSettingsText.Literal("控制地图透视总开关、默认标签模式以及地图内快捷操作是否自动保存。"))
                    .AddToggle(
                        "enabled",
                        ModSettingsText.Literal("启用地图透视"),
                        Bind("enabled", c => c.Enabled, (c, v) => c.Enabled = v, () => defaults.Enabled),
                        ModSettingsText.Literal("总开关。关闭后立刻隐藏地图标签、快捷工具栏、队列面板并停用透视悬停窗与快捷键。"))
                    .AddEnumChoice(
                        "default_badge_mode",
                        ModSettingsText.Literal("节点标签显示模式"),
                        Bind("default_badge_mode", c => c.DefaultBadgeMode, (c, v) => c.DefaultBadgeMode = v, () => defaults.DefaultBadgeMode),
                        mode => ModSettingsText.Literal(FormatBadgeMode(mode)),
                        ModSettingsText.Literal("控制地图节点下方紧凑标签的展示范围（修改后立即生效）。"),
                        ModSettingsChoicePresentation.Stepper)
                    .AddToggle(
                        "remember_runtime_toggles",
                        ModSettingsText.Literal("记住地图内快捷切换"),
                        Bind("remember_runtime_toggles", c => c.RememberRuntimeToggleChanges, (c, v) => c.RememberRuntimeToggleChanges = v, () => defaults.RememberRuntimeToggleChanges),
                        ModSettingsText.Literal("开启时，在地图界面点击工具栏或按快捷键切换标签模式/展开队列后自动保存，重启游戏后保持上次状态。"))
                    .WithEntryEnabledWhen("default_badge_mode", IsModEnabled)
                    .WithEntryEnabledWhen("remember_runtime_toggles", IsModEnabled);
            })
            .AddSection("badges", section =>
            {
                section.WithTitle(ModSettingsText.Literal("节点标签筛选与外观"))
                    .WithDescription(ModSettingsText.Literal("按节点类型筛选地图上的紧凑标签，并调整字号、字数上限与背景不透明度。"))
                    .WithEnabledWhen(IsModEnabled)
                    .AddToggle(
                        "show_monster_badges",
                        ModSettingsText.Literal("显示普通战斗标签"),
                        Bind("show_monster_badges", c => c.ShowMonsterBadges, (c, v) => c.ShowMonsterBadges = v, () => defaults.ShowMonsterBadges),
                        ModSettingsText.Literal("在普通战斗节点下方显示怪物/遭遇简称。"))
                    .AddToggle(
                        "show_elite_badges",
                        ModSettingsText.Literal("显示精英战斗标签"),
                        Bind("show_elite_badges", c => c.ShowEliteBadges, (c, v) => c.ShowEliteBadges = v, () => defaults.ShowEliteBadges),
                        ModSettingsText.Literal("在精英节点下方显示精英遭遇简称。"))
                    .AddToggle(
                        "show_unknown_badges",
                        ModSettingsText.Literal("显示未知节点 (?) 标签"),
                        Bind("show_unknown_badges", c => c.ShowUnknownBadges, (c, v) => c.ShowUnknownBadges = v, () => defaults.ShowUnknownBadges),
                        ModSettingsText.Literal("在问号节点下方显示推演出的事件名、战斗、商店或宝箱。"))
                    .AddToggle(
                        "show_boss_badges",
                        ModSettingsText.Literal("显示 Boss 节点标签"),
                        Bind("show_boss_badges", c => c.ShowBossBadges, (c, v) => c.ShowBossBadges = v, () => defaults.ShowBossBadges),
                        ModSettingsText.Literal("在本幕 Boss 节点下方显示 Boss 名称。"))
                    .AddIntSlider(
                        "badge_font_size",
                        ModSettingsText.Literal("标签字号"),
                        Bind("badge_font_size", c => c.BadgeFontSize, (c, v) => c.BadgeFontSize = v, () => defaults.BadgeFontSize),
                        MapPeekConfig.MinBadgeFontSize,
                        MapPeekConfig.MaxBadgeFontSize,
                        1,
                        v => $"{v} px",
                        ModSettingsText.Literal("调整地图节点下方标签文字大小。"))
                    .AddIntSlider(
                        "badge_max_chars",
                        ModSettingsText.Literal("标签最大字数"),
                        Bind("badge_max_chars", c => c.BadgeMaxChars, (c, v) => c.BadgeMaxChars = v, () => defaults.BadgeMaxChars, invalidateSnapshot: true),
                        MapPeekConfig.MinBadgeMaxChars,
                        MapPeekConfig.MaxBadgeMaxChars,
                        1,
                        v => $"{v} 字",
                        ModSettingsText.Literal("控制单个节点标签最多显示的字符数，超出部分用省略号截断。"))
                    .AddIntSlider(
                        "badge_opacity_percent",
                        ModSettingsText.Literal("标签背景不透明度"),
                        Bind("badge_opacity_percent", c => c.BadgeOpacityPercent, (c, v) => c.BadgeOpacityPercent = v, () => defaults.BadgeOpacityPercent),
                        MapPeekConfig.MinBadgeOpacityPercent,
                        MapPeekConfig.MaxBadgeOpacityPercent,
                        5,
                        v => $"{v}%",
                        ModSettingsText.Literal("调整标签底框的不透明度，在清晰度与减少地图遮挡之间取得平衡。"))
                    .AddToggle(
                        "hide_badges_on_node_hover",
                        ModSettingsText.Literal("查看节点详情时隐藏标签"),
                        Bind("hide_badges_on_node_hover", c => c.HideBadgesOnNodeHover, (c, v) => c.HideBadgesOnNodeHover = v, () => defaults.HideBadgesOnNodeHover),
                        ModSettingsText.Literal("鼠标悬停节点查看具体怪物/事件/历史详情时暂时隐藏所有节点标签，避免遮挡悬浮窗，移开后自动恢复。"));
            })
            .AddSection("tooltip", section =>
            {
                section.WithTitle(ModSettingsText.Literal("悬停详情窗"))
                    .WithDescription(ModSettingsText.Literal("控制鼠标悬停未访问地图节点时弹出的详细透视悬浮窗。"))
                    .WithEnabledWhen(IsModEnabled)
                    .AddToggle(
                        "show_hover_tip",
                        ModSettingsText.Literal("启用节点悬停详情窗"),
                        Bind("show_hover_tip", c => c.ShowHoverTip, (c, v) => c.ShowHoverTip = v, () => defaults.ShowHoverTip),
                        ModSettingsText.Literal("鼠标悬停未探索节点时展示详细怪物组成、事件类型与多分支推演。"))
                    .AddToggle(
                        "show_unreachable_hover_tip",
                        ModSettingsText.Literal("不可达节点也显示悬停窗"),
                        Bind("show_unreachable_hover_tip", c => c.ShowUnreachableHoverTip, (c, v) => c.ShowUnreachableHoverTip = v, () => defaults.ShowUnreachableHoverTip),
                        ModSettingsText.Literal("关闭后仅对当前可达路径上的节点弹出透视悬浮窗，已错过的分支不再提示。"))
                    .AddToggle(
                        "show_monster_details",
                        ModSettingsText.Literal("悬浮窗显示具体怪物组成"),
                        Bind("show_monster_details", c => c.ShowMonsterDetailsInTooltip, (c, v) => c.ShowMonsterDetailsInTooltip = v, () => defaults.ShowMonsterDetailsInTooltip),
                        ModSettingsText.Literal("列出遭遇内的每只怪物名称与数量；关闭后仅保留遭遇标题，界面更紧凑。"))
                    .AddIntSlider(
                        "max_tooltip_branches",
                        ModSettingsText.Literal("悬浮窗最多显示分支数"),
                        Bind("max_tooltip_branches", c => c.MaxTooltipBranches, (c, v) => c.MaxTooltipBranches = v, () => defaults.MaxTooltipBranches),
                        MapPeekConfig.TooltipBranchesMin,
                        MapPeekConfig.TooltipBranchesMax,
                        1,
                        v => $"{v} 条",
                        ModSettingsText.Literal("远期节点受前置路径影响存在多种可能时，最多在悬浮窗中展示的方案条数。"))
                    .WithEntryEnabledWhen("show_unreachable_hover_tip", IsHoverTipEnabled)
                    .WithEntryEnabledWhen("show_monster_details", IsHoverTipEnabled)
                    .WithEntryEnabledWhen("max_tooltip_branches", IsHoverTipEnabled);
            })
            .AddSection("queue_panel", section =>
            {
                section.WithTitle(ModSettingsText.Literal("本幕队列面板与快捷工具栏"))
                    .WithDescription(ModSettingsText.Literal("配置地图界面左上角的快捷按钮以及本幕队列预览的展示条数。"))
                    .WithEnabledWhen(IsModEnabled)
                    .AddToggle(
                        "show_toolbar",
                        ModSettingsText.Literal("显示地图左上角快捷工具栏"),
                        Bind("show_toolbar", c => c.ShowToolbar, (c, v) => c.ShowToolbar = v, () => defaults.ShowToolbar),
                        ModSettingsText.Literal("显示地图界面的「透视模式」与「本幕队列」按钮；隐藏后仍可通过快捷键操作。"))
                    .AddToggle(
                        "default_queue_expanded",
                        ModSettingsText.Literal("打开地图默认展开本幕队列"),
                        Bind("default_queue_expanded", c => c.DefaultQueuePanelExpanded, (c, v) => c.DefaultQueuePanelExpanded = v, () => defaults.DefaultQueuePanelExpanded),
                        ModSettingsText.Literal("控制本幕队列面板是否展开显示。"))
                    .AddIntSlider(
                        "queue_normal_count",
                        ModSettingsText.Literal("普通战斗队列预览条数"),
                        Bind("queue_normal_count", c => c.QueueNormalCount, (c, v) => c.QueueNormalCount = v, () => defaults.QueueNormalCount, invalidateSnapshot: true),
                        MapPeekConfig.MinQueueNormalCount,
                        MapPeekConfig.MaxQueueNormalCount,
                        1,
                        v => $"{v} 场",
                        ModSettingsText.Literal("本幕队列面板中展示的后续普通战斗场次数量。"))
                    .AddIntSlider(
                        "queue_elite_count",
                        ModSettingsText.Literal("精英战斗队列预览条数"),
                        Bind("queue_elite_count", c => c.QueueEliteCount, (c, v) => c.QueueEliteCount = v, () => defaults.QueueEliteCount, invalidateSnapshot: true),
                        MapPeekConfig.MinQueueEliteCount,
                        MapPeekConfig.MaxQueueEliteCount,
                        1,
                        v => $"{v} 场",
                        ModSettingsText.Literal("本幕队列面板中展示的后续精英战斗场次数量。"))
                    .AddIntSlider(
                        "queue_unknown_count",
                        ModSettingsText.Literal("连续问号推演条数"),
                        Bind("queue_unknown_count", c => c.QueueUnknownCount, (c, v) => c.QueueUnknownCount = v, () => defaults.QueueUnknownCount, invalidateSnapshot: true),
                        MapPeekConfig.MinQueueUnknownCount,
                        MapPeekConfig.MaxQueueUnknownCount,
                        1,
                        v => $"{v} 个",
                        ModSettingsText.Literal("本幕队列面板中连续未知节点 (?) 的推演步数。"));
            })
            .AddSection("hotkeys", section =>
            {
                section.WithTitle(ModSettingsText.Literal("快捷键与重置"))
                    .WithDescription(ModSettingsText.Literal("自定义地图界面快捷键（支持组合键，清空则禁用对应快捷键），或一键恢复默认设置。"))
                    .AddToggle(
                        "enable_hotkeys",
                        ModSettingsText.Literal("启用地图快捷键"),
                        Bind("enable_hotkeys", c => c.EnableHotkeys, (c, v) => c.EnableHotkeys = v, () => defaults.EnableHotkeys),
                        ModSettingsText.Literal("在地图界面启用快捷键切换标签模式与本幕队列面板。"))
                    .AddKeyBinding(
                        "cycle_mode_hotkey",
                        ModSettingsText.Literal("切换标签模式快捷键"),
                        Bind("cycle_mode_hotkey", c => c.CycleModeHotkey, (c, v) => c.CycleModeHotkey = v ?? string.Empty, () => defaults.CycleModeHotkey),
                        allowModifierCombos: true,
                        allowModifierOnly: false,
                        distinguishModifierSides: false,
                        description: ModSettingsText.Literal("在地图界面循环切换：全图可达 -> 仅下一步 -> 仅悬停。"))
                    .AddKeyBinding(
                        "toggle_queue_hotkey",
                        ModSettingsText.Literal("展开/收起本幕队列快捷键"),
                        Bind("toggle_queue_hotkey", c => c.ToggleQueuePanelHotkey, (c, v) => c.ToggleQueuePanelHotkey = v ?? string.Empty, () => defaults.ToggleQueuePanelHotkey),
                        allowModifierCombos: true,
                        allowModifierOnly: false,
                        distinguishModifierSides: false,
                        description: ModSettingsText.Literal("在地图界面展开或收起本幕队列预览面板。"))
                    .AddButton(
                        "reset_defaults",
                        ModSettingsText.Literal("恢复默认设置"),
                        ModSettingsText.Literal("重置全部选项"),
                        host =>
                        {
                            MapPeekConfigManager.ResetToDefaults();
                            host.RequestRefreshAfterDataModelBatchChange();
                        },
                        ModSettingsButtonTone.Danger,
                        ModSettingsText.Literal("将 MapPeek 所有配置项恢复为默认值、立即保存并刷新当前地图界面。"))
                    .WithEntryEnabledWhen("enable_hotkeys", IsModEnabled)
                    .WithEntryEnabledWhen("cycle_mode_hotkey", AreHotkeysEnabled)
                    .WithEntryEnabledWhen("toggle_queue_hotkey", AreHotkeysEnabled);
            });
    }

    private static bool IsModEnabled() => MapPeekConfigManager.Current.Enabled;

    private static bool IsHoverTipEnabled()
    {
        MapPeekConfig cfg = MapPeekConfigManager.Current;
        return cfg.Enabled && cfg.ShowHoverTip;
    }

    private static bool AreHotkeysEnabled()
    {
        MapPeekConfig cfg = MapPeekConfigManager.Current;
        return cfg.Enabled && cfg.EnableHotkeys;
    }

    private static string FormatBadgeMode(BadgeDisplayMode mode) => mode switch
    {
        BadgeDisplayMode.AllReachable => "全图可达节点",
        BadgeDisplayMode.NextStepOnly => "仅下一步节点",
        BadgeDisplayMode.HoverOnly => "仅悬停显示",
        _ => mode.ToString()
    };

    private static IModSettingsValueBinding<TValue> Bind<TValue>(
        string keySuffix,
        Func<MapPeekConfig, TValue> getter,
        Action<MapPeekConfig, TValue> setter,
        Func<TValue> defaultFactory,
        bool invalidateSnapshot = false)
    {
        IModSettingsValueBinding<TValue> inner = ModSettingsBindings.Callback(
            MapPeekConfigManager.ModId,
            $"{MapPeekConfigManager.DataKey}.{keySuffix}",
            read: () => getter(MapPeekConfigManager.Current),
            write: value =>
            {
                TValue current = getter(MapPeekConfigManager.Current);
                if (EqualityComparer<TValue>.Default.Equals(current, value))
                    return;

                MapPeekConfigManager.Modify(
                    cfg => setter(cfg, value),
                    invalidateSnapshot: invalidateSnapshot,
                    saveImmediately: true);
            },
            save: MapPeekConfigManager.Save,
            scope: SaveScope.Global);

        return ModSettingsBindings.WithDefault(inner, defaultFactory);
    }
}
