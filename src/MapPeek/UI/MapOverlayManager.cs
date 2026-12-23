using System.Text;
using Godot;
using HarmonyLib;
using MapPeek.Config;
using MapPeek.Core;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace MapPeek.UI;

/// <summary>
/// Manages local read-only map badges, hover tips, and the collapsible act queue panel on NMapScreen.
/// </summary>
public static class MapOverlayManager
{
    private const string BadgeNodeName = "MapPeekBadge";
    private const string HudNodeName = "MapPeekHudRoot";

    private static readonly System.Reflection.FieldInfo? RunStateField =
        AccessTools.Field(typeof(NMapScreen), "_runState");
    private static readonly System.Reflection.FieldInfo? MapDictField =
        AccessTools.Field(typeof(NMapScreen), "_mapPointDictionary");
    private static readonly System.Reflection.FieldInfo? BossNodeField =
        AccessTools.Field(typeof(NMapScreen), "_bossPointNode");
    private static readonly System.Reflection.FieldInfo? SecondBossNodeField =
        AccessTools.Field(typeof(NMapScreen), "_secondBossPointNode");
    private static readonly System.Reflection.FieldInfo? StartingNodeField =
        AccessTools.Field(typeof(NMapScreen), "_startingPointNode");
    private static readonly System.Reflection.FieldInfo? PointRunStateField =
        AccessTools.Field(typeof(NMapPoint), "_runState");

    private static BadgeDisplayMode _displayMode = BadgeDisplayMode.AllReachable;
    private static bool _queuePanelExpanded;
    private static BadgeDisplayMode _lastConfigBadgeMode = BadgeDisplayMode.AllReachable;
    private static bool _lastConfigQueueExpanded;
    private static bool _configSubscribed;
    private static MapPeekSnapshot? _cachedSnapshot;
    private static NMapScreen? _activeScreen;
    private static NMapPoint? _focusedMapPoint;

    public static BadgeDisplayMode DisplayMode => _displayMode;
    public static bool IsQueuePanelExpanded => _queuePanelExpanded;

    public static void InitializeFromConfig()
    {
        MapPeekConfig cfg = MapPeekConfigManager.Current;
        _displayMode = cfg.DefaultBadgeMode;
        _queuePanelExpanded = cfg.DefaultQueuePanelExpanded;
        _lastConfigBadgeMode = cfg.DefaultBadgeMode;
        _lastConfigQueueExpanded = cfg.DefaultQueuePanelExpanded;

        if (!_configSubscribed)
        {
            MapPeekConfigManager.ConfigChanged += OnConfigChanged;
            _configSubscribed = true;
        }
    }

    private static void OnConfigChanged(bool invalidateSnapshot)
    {
        MapPeekConfig cfg = MapPeekConfigManager.Current;

        if (cfg.DefaultBadgeMode != _lastConfigBadgeMode)
        {
            _displayMode = cfg.DefaultBadgeMode;
            _lastConfigBadgeMode = cfg.DefaultBadgeMode;
        }

        if (cfg.DefaultQueuePanelExpanded != _lastConfigQueueExpanded)
        {
            _queuePanelExpanded = cfg.DefaultQueuePanelExpanded;
            _lastConfigQueueExpanded = cfg.DefaultQueuePanelExpanded;
        }

        if (invalidateSnapshot)
            _cachedSnapshot = null;

        if (_activeScreen != null && GodotObject.IsInstanceValid(_activeScreen))
            RefreshScreen(_activeScreen, invalidateSnapshot);
    }

    public static void InvalidateCache()
    {
        _cachedSnapshot = null;
    }

    public static MapPeekSnapshot? EnsureSnapshot(RunState? runState)
    {
        if (runState == null)
            return null;

        if (_cachedSnapshot != null
            && _cachedSnapshot.ActIndex == runState.CurrentActIndex
            && _cachedSnapshot.Seed == runState.Rng.Seed
            && _cachedSnapshot.TotalFloor == runState.TotalFloor
            && _cachedSnapshot.CurrentCoord == runState.CurrentMapCoord)
        {
            return _cachedSnapshot;
        }

        _cachedSnapshot = MapPeekPredictor.BuildSnapshot(runState);
        return _cachedSnapshot;
    }

    public static void RefreshScreen(NMapScreen? screen, bool invalidateCache)
    {
        if (screen == null || !GodotObject.IsInstanceValid(screen))
            return;

        _activeScreen = screen;
        if (invalidateCache)
            _cachedSnapshot = null;

        MapPeekConfig cfg = MapPeekConfigManager.Current;
        if (!cfg.Enabled)
        {
            HideAllOverlayElements(screen);
            return;
        }

        var runState = RunStateField?.GetValue(screen) as RunState;
        MapPeekSnapshot? snapshot = EnsureSnapshot(runState);
        if (snapshot == null)
            return;

        RefreshPointBadges(screen, snapshot, cfg);
        EnsureAndUpdateHud(screen, snapshot, cfg);
    }

    private static void HideAllOverlayElements(NMapScreen screen)
    {
        _focusedMapPoint = null;
        NHoverTipSet.Clear();
        HideAllPointBadges(screen);

        var hud = screen.GetNodeOrNull<Control>(HudNodeName);
        if (hud != null && GodotObject.IsInstanceValid(hud))
            hud.Visible = false;
    }

    private static void HideAllPointBadges(NMapScreen screen)
    {
        foreach (NMapPoint node in EnumerateAllMapPointNodes(screen))
        {
            if (!GodotObject.IsInstanceValid(node))
                continue;

            var existing = node.GetNodeOrNull<PanelContainer>(BadgeNodeName);
            if (existing != null && GodotObject.IsInstanceValid(existing))
                existing.Visible = false;
        }
    }

    public static void OnMapClosed(NMapScreen? screen)
    {
        _focusedMapPoint = null;
        NHoverTipSet.Clear();
        if (screen != null && GodotObject.IsInstanceValid(screen))
        {
            var hud = screen.GetNodeOrNull<Control>(HudNodeName);
            if (hud != null && GodotObject.IsInstanceValid(hud))
                hud.Visible = false;
        }
    }

    public static void OnMapCleanedUp(NMapScreen? screen)
    {
        _focusedMapPoint = null;
        _cachedSnapshot = null;
        if (_activeScreen == screen)
            _activeScreen = null;
        NHoverTipSet.Clear();
    }

    public static void ShowHoverTipForPoint(NMapPoint mapPoint)
    {
        if (!GodotObject.IsInstanceValid(mapPoint))
            return;

        MapPeekConfig cfg = MapPeekConfigManager.Current;
        if (!cfg.Enabled)
            return;

        // Visited nodes display the game's own history hover tip; hide badges so they don't occlude it.
        if (mapPoint.State == MapPointState.Traveled)
        {
            if (cfg.HideBadgesOnNodeHover)
                BeginInspectingPoint(mapPoint);
            return;
        }

        if (!cfg.ShowHoverTip)
            return;

        RunState? runState = PointRunStateField?.GetValue(mapPoint) as RunState;
        if (runState == null && _activeScreen != null && GodotObject.IsInstanceValid(_activeScreen))
            runState = RunStateField?.GetValue(_activeScreen) as RunState;

        MapPeekSnapshot? snapshot = EnsureSnapshot(runState);
        if (snapshot == null || !snapshot.Nodes.TryGetValue(mapPoint.Point.coord, out NodePreview? preview))
            return;

        if (!preview.IsReachable && !cfg.ShowUnreachableHoverTip)
            return;

        var tips = HoverTipBuilder.BuildForNode(preview, snapshot.ActIndex, snapshot.IsMultiplayer, cfg);
        NHoverTipSet.CreateAndShow(mapPoint, tips, HoverTip.GetHoverTipAlignment(mapPoint, 0.5f));

        if (cfg.HideBadgesOnNodeHover)
            BeginInspectingPoint(mapPoint);
    }

    public static void OnPointUnfocused(NMapPoint? mapPoint)
    {
        if (mapPoint != null && GodotObject.IsInstanceValid(mapPoint) && mapPoint.State != MapPointState.Traveled)
            NHoverTipSet.Remove(mapPoint);

        EndInspectingPoint(mapPoint);
    }

    public static void OnHoverTipCleared(Control? owner)
    {
        if (owner == null || owner == _focusedMapPoint)
            EndInspectingPoint(_focusedMapPoint);
    }

    private static void BeginInspectingPoint(NMapPoint mapPoint)
    {
        _focusedMapPoint = mapPoint;
        if (_activeScreen != null && GodotObject.IsInstanceValid(_activeScreen))
            HideAllPointBadges(_activeScreen);
    }

    private static void EndInspectingPoint(NMapPoint? mapPoint)
    {
        if (_focusedMapPoint == null)
            return;

        if (mapPoint != null && _focusedMapPoint != mapPoint && GodotObject.IsInstanceValid(_focusedMapPoint))
            return;

        _focusedMapPoint = null;
        if (_activeScreen != null && GodotObject.IsInstanceValid(_activeScreen) && _activeScreen.IsOpen)
        {
            MapPeekConfig cfg = MapPeekConfigManager.Current;
            if (!cfg.Enabled)
                return;

            var runState = RunStateField?.GetValue(_activeScreen) as RunState;
            MapPeekSnapshot? snapshot = EnsureSnapshot(runState);
            if (snapshot != null)
                RefreshPointBadges(_activeScreen, snapshot, cfg);
        }
    }

    public static void CycleDisplayMode()
    {
        MapPeekConfig cfg = MapPeekConfigManager.Current;
        if (!cfg.Enabled)
            return;

        BadgeDisplayMode nextMode = (BadgeDisplayMode)(((int)_displayMode + 1) % 3);
        _displayMode = nextMode;

        if (cfg.RememberRuntimeToggleChanges)
        {
            _lastConfigBadgeMode = nextMode;
            MapPeekConfigManager.Modify(c => c.DefaultBadgeMode = nextMode, invalidateSnapshot: false, saveImmediately: true);
            return;
        }

        if (_activeScreen != null && GodotObject.IsInstanceValid(_activeScreen))
            RefreshScreen(_activeScreen, invalidateCache: false);
    }

    public static void ToggleQueuePanel()
    {
        MapPeekConfig cfg = MapPeekConfigManager.Current;
        if (!cfg.Enabled)
            return;

        bool nextExpanded = !_queuePanelExpanded;
        _queuePanelExpanded = nextExpanded;

        if (cfg.RememberRuntimeToggleChanges)
        {
            _lastConfigQueueExpanded = nextExpanded;
            MapPeekConfigManager.Modify(c => c.DefaultQueuePanelExpanded = nextExpanded, invalidateSnapshot: false, saveImmediately: true);
            return;
        }

        if (_activeScreen != null && GodotObject.IsInstanceValid(_activeScreen))
            RefreshScreen(_activeScreen, invalidateCache: false);
    }

    private static void RefreshPointBadges(NMapScreen screen, MapPeekSnapshot snapshot, MapPeekConfig cfg)
    {
        if (cfg.HideBadgesOnNodeHover && _focusedMapPoint != null && GodotObject.IsInstanceValid(_focusedMapPoint))
        {
            HideAllPointBadges(screen);
            return;
        }

        foreach (NMapPoint node in EnumerateAllMapPointNodes(screen))
        {
            if (!GodotObject.IsInstanceValid(node))
                continue;

            var existing = node.GetNodeOrNull<PanelContainer>(BadgeNodeName);

            if (_displayMode == BadgeDisplayMode.HoverOnly
                || !snapshot.Nodes.TryGetValue(node.Point.coord, out NodePreview? preview)
                || !cfg.ShouldShowBadgeFor(preview.PointType)
                || string.IsNullOrEmpty(preview.CompactBadgeText)
                || (_displayMode == BadgeDisplayMode.NextStepOnly && !preview.IsDirectlyReachable))
            {
                if (existing != null && GodotObject.IsInstanceValid(existing))
                    existing.Visible = false;
                continue;
            }

            PanelContainer badge = existing != null && GodotObject.IsInstanceValid(existing)
                ? existing
                : CreateBadgeNode(node);

            var label = badge.GetNodeOrNull<Label>("BadgeLabel");
            if (label != null)
            {
                label.Text = preview.CompactBadgeText;
                label.AddThemeFontSizeOverride("font_size", cfg.BadgeFontSize);
            }

            float minWidth = Math.Max(76f, cfg.BadgeFontSize * 8.4f);
            badge.CustomMinimumSize = new Vector2(minWidth, 0f);
            badge.Position = new Vector2(-minWidth * 0.5f, 22f);

            ApplyBadgeStyle(badge, preview.BadgeCategory, preview.IsDirectlyReachable, cfg.BadgeOpacityPercent);
            badge.Visible = true;
        }
    }

    private static IEnumerable<NMapPoint> EnumerateAllMapPointNodes(NMapScreen screen)
    {
        var seen = new HashSet<NMapPoint>();
        if (MapDictField?.GetValue(screen) is Dictionary<MapCoord, NMapPoint> dict)
        {
            foreach (NMapPoint pt in dict.Values)
            {
                if (pt != null && seen.Add(pt))
                    yield return pt;
            }
        }

        if (StartingNodeField?.GetValue(screen) is NMapPoint start && seen.Add(start))
            yield return start;
        if (BossNodeField?.GetValue(screen) is NMapPoint boss && seen.Add(boss))
            yield return boss;
        if (SecondBossNodeField?.GetValue(screen) is NMapPoint boss2 && seen.Add(boss2))
            yield return boss2;
    }

    private static PanelContainer CreateBadgeNode(NMapPoint parent)
    {
        var panel = new PanelContainer
        {
            Name = BadgeNodeName,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            ZIndex = 2,
            TopLevel = false
        };

        // Anchor below the center of the NMapPoint icon without interfering with clicks
        panel.SetAnchorsPreset(Control.LayoutPreset.CenterBottom);
        panel.GrowHorizontal = Control.GrowDirection.Both;
        panel.GrowVertical = Control.GrowDirection.End;
        panel.Position = new Vector2(-46f, 22f);
        panel.CustomMinimumSize = new Vector2(92f, 0f);

        var label = new Label
        {
            Name = "BadgeLabel",
            MouseFilter = Control.MouseFilterEnum.Ignore,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        label.AddThemeFontSizeOverride("font_size", 11);
        label.AddThemeColorOverride("font_shadow_color", new Color(0f, 0f, 0f, 0.9f));
        label.AddThemeConstantOverride("shadow_offset_x", 1);
        label.AddThemeConstantOverride("shadow_offset_y", 1);

        panel.AddChild(label);
        parent.AddChild(panel);
        return panel;
    }

    private static void ApplyBadgeStyle(PanelContainer badge, string category, bool isDirectlyReachable, int opacityPercent)
    {
        (Color border, Color textColor) = category switch
        {
            "elite" => (new Color(0.95f, 0.38f, 0.35f, 0.95f), new Color(1.0f, 0.78f, 0.75f)),
            "boss" => (new Color(1.0f, 0.30f, 0.55f, 0.98f), new Color(1.0f, 0.75f, 0.85f)),
            "unknown_event" => (new Color(0.38f, 0.78f, 1.0f, 0.95f), new Color(0.75f, 0.93f, 1.0f)),
            "unknown_combat" => (new Color(1.0f, 0.58f, 0.28f, 0.95f), new Color(1.0f, 0.86f, 0.72f)),
            "unknown_elite" => (new Color(1.0f, 0.32f, 0.32f, 0.98f), new Color(1.0f, 0.72f, 0.72f)),
            "unknown_shop" => (new Color(0.42f, 0.88f, 0.48f, 0.95f), new Color(0.76f, 0.98f, 0.80f)),
            "unknown_treasure" => (new Color(1.0f, 0.84f, 0.32f, 0.95f), new Color(1.0f, 0.94f, 0.72f)),
            "multi" => (new Color(0.74f, 0.62f, 0.95f, 0.85f), new Color(0.90f, 0.85f, 1.0f)),
            _ => (new Color(0.72f, 0.76f, 0.82f, 0.82f), new Color(0.94f, 0.96f, 0.98f))
        };

        float baseAlpha = Math.Clamp(opacityPercent / 100f, 0.30f, 1.0f);
        float bgAlpha = isDirectlyReachable
            ? Math.Min(1.0f, baseAlpha + 0.08f)
            : Math.Max(0.25f, baseAlpha - 0.07f);

        var style = new StyleBoxFlat
        {
            BgColor = isDirectlyReachable
                ? new Color(0.06f, 0.08f, 0.13f, bgAlpha)
                : new Color(0.05f, 0.06f, 0.10f, bgAlpha),
            BorderColor = border,
            BorderWidthLeft = isDirectlyReachable ? 2 : 1,
            BorderWidthRight = isDirectlyReachable ? 2 : 1,
            BorderWidthTop = isDirectlyReachable ? 2 : 1,
            BorderWidthBottom = isDirectlyReachable ? 2 : 1,
            CornerRadiusTopLeft = 5,
            CornerRadiusTopRight = 5,
            CornerRadiusBottomLeft = 5,
            CornerRadiusBottomRight = 5,
            ContentMarginLeft = 5,
            ContentMarginRight = 5,
            ContentMarginTop = 1,
            ContentMarginBottom = 2
        };

        badge.AddThemeStyleboxOverride("panel", style);
        var label = badge.GetNodeOrNull<Label>("BadgeLabel");
        label?.AddThemeColorOverride("font_color", textColor);
    }

    private static void EnsureAndUpdateHud(NMapScreen screen, MapPeekSnapshot snapshot, MapPeekConfig cfg)
    {
        var hudRoot = screen.GetNodeOrNull<VBoxContainer>(HudNodeName);
        if (hudRoot == null || !GodotObject.IsInstanceValid(hudRoot))
        {
            hudRoot = CreateHudRoot(screen);
        }

        var toolbar = hudRoot.GetNodeOrNull<Control>("Toolbar");
        if (toolbar != null)
            toolbar.Visible = cfg.ShowToolbar;

        hudRoot.Visible = screen.IsOpen && (cfg.ShowToolbar || _queuePanelExpanded);

        string modeKeySuffix = HotkeyMatcher.FormatButtonSuffix(cfg.EnableHotkeys, cfg.CycleModeHotkey);
        string queueKeySuffix = HotkeyMatcher.FormatButtonSuffix(cfg.EnableHotkeys, cfg.ToggleQueuePanelHotkey);

        var modeBtn = hudRoot.GetNodeOrNull<Button>("Toolbar/ModeButton");
        if (modeBtn != null)
        {
            modeBtn.Text = _displayMode switch
            {
                BadgeDisplayMode.AllReachable => $"透视: 全图{modeKeySuffix}",
                BadgeDisplayMode.NextStepOnly => $"透视: 下一步{modeKeySuffix}",
                _ => $"透视: 仅悬停{modeKeySuffix}"
            };
        }

        var queueBtn = hudRoot.GetNodeOrNull<Button>("Toolbar/QueueButton");
        if (queueBtn != null)
            queueBtn.Text = _queuePanelExpanded ? $"收起队列{queueKeySuffix}" : $"本幕队列{queueKeySuffix}";

        var queuePanel = hudRoot.GetNodeOrNull<PanelContainer>("QueuePanel");
        if (queuePanel != null)
        {
            queuePanel.Visible = _queuePanelExpanded;
            if (_queuePanelExpanded)
            {
                var rtl = queuePanel.GetNodeOrNull<RichTextLabel>("Scroll/QueueText");
                if (rtl != null)
                    rtl.Text = BuildQueuePanelBbCode(snapshot);
            }
        }
    }

    private static VBoxContainer CreateHudRoot(NMapScreen screen)
    {
        var root = new VBoxContainer
        {
            Name = HudNodeName,
            Position = new Vector2(20f, 110f),
            ZIndex = 20,
            MouseFilter = Control.MouseFilterEnum.Pass
        };
        root.AddThemeConstantOverride("separation", 6);

        var toolbar = new HBoxContainer
        {
            Name = "Toolbar",
            MouseFilter = Control.MouseFilterEnum.Pass
        };
        toolbar.AddThemeConstantOverride("separation", 6);

        var modeBtn = CreateHudButton("ModeButton", "透视: 全图 [F8]");
        modeBtn.Pressed += CycleDisplayMode;

        var queueBtn = CreateHudButton("QueueButton", "本幕队列 [F9]");
        queueBtn.Pressed += ToggleQueuePanel;

        toolbar.AddChild(modeBtn);
        toolbar.AddChild(queueBtn);
        root.AddChild(toolbar);

        var queuePanel = new PanelContainer
        {
            Name = "QueuePanel",
            Visible = false,
            CustomMinimumSize = new Vector2(320f, 410f),
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        var panelStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.05f, 0.07f, 0.11f, 0.92f),
            BorderColor = new Color(0.45f, 0.62f, 0.85f, 0.80f),
            BorderWidthLeft = 1,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 8,
            CornerRadiusTopRight = 8,
            CornerRadiusBottomLeft = 8,
            CornerRadiusBottomRight = 8,
            ContentMarginLeft = 10,
            ContentMarginRight = 10,
            ContentMarginTop = 8,
            ContentMarginBottom = 8
        };
        queuePanel.AddThemeStyleboxOverride("panel", panelStyle);

        var scroll = new ScrollContainer
        {
            Name = "Scroll",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(300f, 390f)
        };

        var rtl = new RichTextLabel
        {
            Name = "QueueText",
            BbcodeEnabled = true,
            FitContent = true,
            SelectionEnabled = true,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        rtl.AddThemeFontSizeOverride("normal_font_size", 13);

        scroll.AddChild(rtl);
        queuePanel.AddChild(scroll);
        root.AddChild(queuePanel);

        screen.AddChild(root);
        return root;
    }

    private static Button CreateHudButton(string name, string text)
    {
        var btn = new Button
        {
            Name = name,
            Text = text,
            FocusMode = Control.FocusModeEnum.None
        };
        btn.AddThemeFontSizeOverride("font_size", 12);

        var normal = new StyleBoxFlat
        {
            BgColor = new Color(0.07f, 0.09f, 0.14f, 0.86f),
            BorderColor = new Color(0.48f, 0.64f, 0.88f, 0.78f),
            BorderWidthLeft = 1,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
            ContentMarginLeft = 8,
            ContentMarginRight = 8,
            ContentMarginTop = 4,
            ContentMarginBottom = 4
        };
        var hover = (StyleBoxFlat)normal.Duplicate();
        hover.BgColor = new Color(0.13f, 0.17f, 0.25f, 0.94f);
        hover.BorderColor = new Color(0.72f, 0.86f, 1.0f, 0.95f);

        btn.AddThemeStyleboxOverride("normal", normal);
        btn.AddThemeStyleboxOverride("hover", hover);
        btn.AddThemeStyleboxOverride("pressed", hover);
        btn.AddThemeColorOverride("font_color", new Color(0.92f, 0.95f, 1.0f));
        return btn;
    }

    private static string BuildQueuePanelBbCode(MapPeekSnapshot snapshot)
    {
        ActQueueSummary q = snapshot.QueueSummary;
        var sb = new StringBuilder();
        sb.AppendLine($"[b][color=#FFD76A]{snapshot.ActTitle} · 本幕队列预览[/color][/b]");
        sb.AppendLine($"[color=#9AA0A6]当前层数: {snapshot.TotalFloor}  |  只读模式 · 联机兼容[/color]");
        sb.AppendLine();

        if (q.Boss != null)
        {
            sb.AppendLine($"[b][color=#FF5C8A]◆ 本幕 Boss[/color][/b]：{q.Boss.Title} ({FormatMonstersInline(q.Boss)})");
            if (q.SecondBoss != null)
                sb.AppendLine($"[b][color=#FF5C8A]◆ 第二 Boss[/color][/b]：{q.SecondBoss.Title} ({FormatMonstersInline(q.SecondBoss)})");
        }
        if (q.Ancient != null)
            sb.AppendLine($"[b][color=#A6E3FF]◆ 本幕先祖[/color][/b]：{q.Ancient.Title}");

        sb.AppendLine();
        sb.AppendLine("[b][color=#7CE0FF]◆ 连续未知节点 (?) 推演序列[/color][/b]");
        for (int i = 0; i < q.UpcomingUnknowns.Count; i++)
        {
            NodeOutcome o = q.UpcomingUnknowns[i];
            sb.AppendLine($"  {i + 1}. {FormatOutcomeOneLine(o)}");
        }

        sb.AppendLine();
        sb.AppendLine("[b][color=#E8ECF2]◆ 普通战斗队列（按次序）[/color][/b]");
        for (int i = 0; i < q.UpcomingNormals.Count; i++)
        {
            EncounterPreview e = q.UpcomingNormals[i];
            sb.AppendLine($"  {i + 1}. {e.Title} — {FormatMonstersInline(e)}");
        }

        sb.AppendLine();
        sb.AppendLine("[b][color=#FF7A7A]◆ 精英战斗队列（按次序）[/color][/b]");
        for (int i = 0; i < q.UpcomingElites.Count; i++)
        {
            EncounterPreview e = q.UpcomingElites[i];
            sb.AppendLine($"  {i + 1}. {e.Title} — {FormatMonstersInline(e)}");
        }

        return sb.ToString().TrimEnd();
    }

    private static string FormatOutcomeOneLine(NodeOutcome o)
    {
        return o.ResolvedRoomType switch
        {
            RoomType.Event when o.Event != null =>
                $"[color=#7CE0FF]事件[/color] {o.Event.Title} ({o.Event.EventTypeLabel})",
            RoomType.Monster when o.Encounter != null =>
                $"[color=#FF9E64]普通战[/color] {o.Encounter.Title} — {FormatMonstersInline(o.Encounter)}",
            RoomType.Elite when o.Encounter != null =>
                $"[color=#FF7A7A]精英战[/color] {o.Encounter.Title} — {FormatMonstersInline(o.Encounter)}",
            RoomType.Shop => "[color=#8EF08E]商店[/color]",
            RoomType.Treasure => "[color=#FFE066]宝箱[/color]",
            _ => o.ResolvedRoomType.ToString()
        };
    }

    private static string FormatMonstersInline(EncounterPreview enc)
    {
        if (enc.Monsters.Count == 0)
            return "未知怪物";
        return string.Join(", ", enc.Monsters.Select(m => m.Count > 1 ? $"{m.Name}×{m.Count}" : m.Name));
    }
}
