using System.Reflection;
using System.Text;
using Godot;
using HarmonyLib;
using MapPeek.Config;
using MapPeek.Core;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Rooms;

namespace MapPeek.UI;

internal static class HoverTipBuilder
{
    private static readonly FieldInfo? TitleField = AccessTools.Field(typeof(HoverTip), "<Title>k__BackingField");
    private static readonly FieldInfo? DescField = AccessTools.Field(typeof(HoverTip), "<Description>k__BackingField");
    private static readonly FieldInfo? IconField = AccessTools.Field(typeof(HoverTip), "<Icon>k__BackingField");
    private static readonly FieldInfo? IdField = AccessTools.Field(typeof(HoverTip), "<Id>k__BackingField");

    public static HoverTip CreateTip(string id, string title, string description, Texture2D? icon = null)
    {
        object boxed = new HoverTip { ShouldOverrideTextOverflow = true };
        IdField?.SetValue(boxed, id);
        TitleField?.SetValue(boxed, title);
        DescField?.SetValue(boxed, description);
        IconField?.SetValue(boxed, icon);
        return (HoverTip)boxed;
    }

    public static IReadOnlyList<IHoverTip> BuildForNode(NodePreview preview, int actIndex, bool isMultiplayer, MapPeekConfig? config = null)
    {
        MapPeekConfig cfg = config ?? MapPeekConfigManager.Current;
        string floorText = preview.PointType == MapPointType.Boss
            ? $"第 {actIndex + 1} 幕 · Boss"
            : preview.PointType == MapPointType.Ancient
                ? $"第 {actIndex + 1} 幕 · 先祖节点"
                : $"第 {preview.Coord.row + 1} 层 · {FormatPointTypeName(preview.PointType)}";

        var sb = new StringBuilder();

        if (!preview.IsReachable)
        {
            sb.AppendLine("[color=#9AA0A6]当前分支不可达[/color]");
        }
        else if (preview.IsDirectlyReachable)
        {
            sb.AppendLine("[color=#7CFC80]可直接前往（结果 100% 确定）[/color]");
        }
        else
        {
            string branchNote = preview.Outcomes.Count <= 1
                ? $"前方 {preview.MinStepsAhead} 步可达（结果确定）"
                : $"前方 {preview.MinStepsAhead} 步可达（随前置路线共 {preview.Outcomes.Count} 种可能）";
            sb.AppendLine($"[color=#FFD76A]{branchNote}[/color]");
        }

        if (preview.Outcomes.Count == 0)
        {
            if (preview.PointType is MapPointType.RestSite or MapPointType.Shop or MapPointType.Treasure)
                sb.AppendLine($"固定房间类型：{FormatRoomTypeLabel(ToRoomType(preview.PointType))}");
            else
                sb.AppendLine("[color=#9AA0A6]暂无前置推演结果（不在当前可达路径上）[/color]");
        }
        else
        {
            int shown = 0;
            int maxShown = Math.Clamp(cfg.MaxTooltipBranches, MapPeekConfig.TooltipBranchesMin, MapPeekConfig.TooltipBranchesMax);
            string queueHint = cfg.EnableHotkeys && HotkeyMatcher.TryParse(cfg.ToggleQueuePanelHotkey, out _)
                ? $"可按 {cfg.ToggleQueuePanelHotkey.Trim()} 查看本幕队列"
                : "可点击「本幕队列」查看详情";
            foreach (NodeOutcome outcome in preview.Outcomes)
            {
                if (shown >= maxShown)
                {
                    sb.AppendLine($"[color=#9AA0A6]…另有 {preview.Outcomes.Count - shown} 种分支结果，{queueHint}[/color]");
                    break;
                }

                if (preview.Outcomes.Count > 1)
                {
                    sb.AppendLine();
                    sb.AppendLine(FormatBranchHeader(preview.PointType, outcome, shown + 1));
                }

                AppendOutcomeDetails(sb, outcome, isMultiplayer, cfg.ShowMonsterDetailsInTooltip);
                shown++;
            }
        }

        sb.Append("[color=#808B96]MapPeek · 纯本地只读透视[/color]");

        string tipId = $"MapPeek_{preview.Coord.col}_{preview.Coord.row}";
        return new IHoverTip[] { CreateTip(tipId, floorText, sb.ToString().TrimEnd()) };
    }

    private static string FormatBranchHeader(MapPointType pointType, NodeOutcome outcome, int index)
    {
        if (pointType == MapPointType.Unknown)
            return $"[color=#B8C4D4]方案 {index}（第 {outcome.PriorUnknownCount} 个问号）[/color]";
        if (outcome.QueuePosition > 0 && outcome.ResolvedRoomType is RoomType.Monster or RoomType.Elite)
        {
            string kind = outcome.ResolvedRoomType == RoomType.Elite ? "精英战" : "普通战";
            return $"[color=#B8C4D4]方案 {index}（本幕第 {outcome.QueuePosition} 场{kind}）[/color]";
        }
        return $"[color=#B8C4D4]方案 {index}[/color]";
    }

    private static void AppendOutcomeDetails(StringBuilder sb, NodeOutcome outcome, bool isMultiplayer, bool showMonsterDetails)
    {
        switch (outcome.ResolvedRoomType)
        {
            case RoomType.Monster:
            case RoomType.Elite:
            case RoomType.Boss:
            {
                string typeColor = outcome.ResolvedRoomType switch
                {
                    RoomType.Elite => "#FF7A7A",
                    RoomType.Boss => "#FF5C8A",
                    _ => "#E8ECF2"
                };
                string roomLabel = FormatRoomTypeLabel(outcome.ResolvedRoomType);
                sb.AppendLine($"房间类型：[color={typeColor}]{roomLabel}[/color]");
                if (outcome.Encounter != null)
                {
                    string weakTag = outcome.Encounter.IsWeak ? " [color=#9AA0A6](前期弱怪池)[/color]" : "";
                    sb.AppendLine($"遭遇名称：[color=#FFD76A]{outcome.Encounter.Title}[/color]{weakTag}");
                    if (showMonsterDetails && outcome.Encounter.Monsters.Count > 0)
                    {
                        sb.AppendLine(outcome.Encounter.IsFallbackAllPossible ? "可能怪物：" : "怪物组成：");
                        foreach (MonsterGroupEntry m in outcome.Encounter.Monsters)
                        {
                            string qty = m.Count > 1 ? $" × {m.Count}" : "";
                            sb.AppendLine($"  • {m.Name}{qty}");
                        }
                    }
                }
                break;
            }

            case RoomType.Event:
            {
                sb.AppendLine("房间类型：[color=#7CE0FF]事件[/color]");
                if (outcome.Event != null)
                {
                    sb.AppendLine($"事件名称：[color=#FFD76A]{outcome.Event.Title}[/color]");
                    sb.AppendLine($"事件类型：[color=#A6E3FF]{outcome.Event.EventTypeLabel}[/color]");
                    if (isMultiplayer && !outcome.Event.EventTypeLabel.Contains("共享") && !outcome.Event.EventTypeLabel.Contains("独立"))
                        sb.AppendLine($"联机属性：{(outcome.Event.IsShared ? "全队共享事件" : "各自独立事件")}");
                    if (outcome.Event.CombatEncounter != null)
                    {
                        sb.AppendLine($"附带战斗：[color=#FF9E64]{outcome.Event.CombatEncounter.Title}[/color]");
                        if (showMonsterDetails)
                        {
                            foreach (MonsterGroupEntry m in outcome.Event.CombatEncounter.Monsters)
                            {
                                string qty = m.Count > 1 ? $" × {m.Count}" : "";
                                sb.AppendLine($"  • {m.Name}{qty}");
                            }
                        }
                    }
                }
                break;
            }

            case RoomType.Shop:
                sb.AppendLine("房间类型：[color=#8EF08E]商店[/color]");
                break;

            case RoomType.Treasure:
                sb.AppendLine("房间类型：[color=#FFE066]宝箱[/color]");
                break;

            case RoomType.RestSite:
                sb.AppendLine("房间类型：[color=#A9DFBF]休息处[/color]");
                break;

            default:
                sb.AppendLine($"房间类型：{outcome.ResolvedRoomType}");
                break;
        }
    }

    private static string FormatPointTypeName(MapPointType pt) => pt switch
    {
        MapPointType.Monster => "普通战斗",
        MapPointType.Elite => "精英战斗",
        MapPointType.Unknown => "未知节点 (?)",
        MapPointType.Shop => "商店",
        MapPointType.Treasure => "宝箱",
        MapPointType.RestSite => "休息处",
        MapPointType.Boss => "Boss",
        MapPointType.Ancient => "先祖",
        _ => pt.ToString()
    };

    private static string FormatRoomTypeLabel(RoomType rt) => rt switch
    {
        RoomType.Monster => "普通战斗",
        RoomType.Elite => "精英战斗",
        RoomType.Boss => "Boss 战",
        RoomType.Event => "事件",
        RoomType.Shop => "商店",
        RoomType.Treasure => "宝箱",
        RoomType.RestSite => "休息处",
        _ => rt.ToString()
    };

    private static RoomType ToRoomType(MapPointType pt) => pt switch
    {
        MapPointType.Shop => RoomType.Shop,
        MapPointType.Treasure => RoomType.Treasure,
        MapPointType.RestSite => RoomType.RestSite,
        MapPointType.Elite => RoomType.Elite,
        MapPointType.Boss => RoomType.Boss,
        _ => RoomType.Monster
    };
}
