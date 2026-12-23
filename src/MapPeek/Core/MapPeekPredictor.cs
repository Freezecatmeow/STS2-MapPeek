using System.Text.RegularExpressions;
using MapPeek.Config;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Odds;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace MapPeek.Core;

/// <summary>
/// Pure read-only predictor that clones RNG/Odds/RoomSet snapshots from the current RunState
/// and evaluates exact node outcomes using the game's own generation logic.
/// </summary>
public static class MapPeekPredictor
{
    private const int MaxStatesPerNode = 24;
    private static readonly Regex BbCodeTagRegex = new(@"\[/?[^\]]+\]", RegexOptions.Compiled);
    public static string? LastError { get; private set; }

    private readonly struct SimState
    {
        public readonly int NormalIndex;
        public readonly int EliteIndex;
        public readonly int EventIndex;
        public readonly int BossIndex;
        public readonly SerializableRng UnknownRngSave;
        public readonly SerializableRunOddsSet OddsSave;
        public readonly bool PrevWasShop;
        public readonly int UnknownStepsTaken;
        public readonly HashSet<ModelId> VisitedEvents;

        public SimState(
            int normalIndex,
            int eliteIndex,
            int eventIndex,
            int bossIndex,
            SerializableRng unknownRngSave,
            SerializableRunOddsSet oddsSave,
            bool prevWasShop,
            int unknownStepsTaken,
            HashSet<ModelId> visitedEvents)
        {
            NormalIndex = normalIndex;
            EliteIndex = eliteIndex;
            EventIndex = eventIndex;
            BossIndex = bossIndex;
            UnknownRngSave = unknownRngSave;
            OddsSave = oddsSave;
            PrevWasShop = prevWasShop;
            UnknownStepsTaken = unknownStepsTaken;
            VisitedEvents = visitedEvents;
        }

        public string BuildDedupeKey(UnknownMapPointOdds odds)
        {
            return $"{NormalIndex}|{EliteIndex}|{EventIndex}|{UnknownRngSave.counter}|{PrevWasShop}|{odds.MonsterOdds:F3}|{odds.EliteOdds:F3}|{odds.ShopOdds:F3}|{odds.TreasureOdds:F3}";
        }
    }

    private sealed class NodeAccum
    {
        public readonly MapPoint Point;
        public readonly Dictionary<string, SimState> OutboundStates = new();
        public readonly Dictionary<string, NodeOutcome> Outcomes = new();
        public bool IsDirectlyReachable;
        public int MinStepsAhead = int.MaxValue;

        public NodeAccum(MapPoint point) => Point = point;
    }

    public static MapPeekSnapshot? BuildSnapshot(RunState? runState, MapPeekConfig? config = null)
    {
        if (runState == null)
            return null;

        MapPeekConfig cfg = config ?? MapPeekConfigManager.Current;
        cfg.Sanitize();

        try
        {
            ActModel act = runState.Act;
            ActMap map = runState.Map;
            RoomSet liveRooms = act.GetRoomsDebug();
            SerializableRoomSet roomSave = liveRooms.ToSave();
            SerializableRng initialUnknownRng = runState.Rng.UnknownMapPoint.ToSerializable();
            SerializableRunOddsSet initialOddsSave = runState.Odds.ToSerializable();

            var initialState = new SimState(
                roomSave.NormalEncountersVisited,
                roomSave.EliteEncountersVisited,
                roomSave.EventsVisited,
                roomSave.BossEncountersVisited,
                initialUnknownRng with { },
                CloneOddsSave(initialOddsSave, initialUnknownRng),
                runState.CurrentMapPointHistoryEntry?.HasRoomOfType(RoomType.Shop) ?? false,
                0,
                new HashSet<ModelId>(runState.VisitedEventIds));

            var allPoints = CollectAllUniquePoints(map);
            var visitedSet = new HashSet<MapCoord>(runState.VisitedMapCoords);

            // Determine directly reachable points using the game's exact travelability rules
            var directPoints = GetDirectlyReachablePoints(runState, map);
            var accums = new Dictionary<MapCoord, NodeAccum>();
            foreach (var pt in allPoints)
                accums[pt.coord] = new NodeAccum(pt);

            // Frontier queue grouped by row order so DAG edges always process topologically
            var inboundByCoord = new Dictionary<MapCoord, Dictionary<string, (SimState State, int StepsAhead)>>();
            void EnqueueInbound(MapPoint target, SimState state, int stepsAhead, bool isDirect)
            {
                if (!accums.TryGetValue(target.coord, out var acc))
                {
                    acc = new NodeAccum(target);
                    accums[target.coord] = acc;
                }
                if (isDirect)
                    acc.IsDirectlyReachable = true;
                if (stepsAhead < acc.MinStepsAhead)
                    acc.MinStepsAhead = stepsAhead;

                if (!inboundByCoord.TryGetValue(target.coord, out var mapStates))
                {
                    mapStates = new Dictionary<string, (SimState, int)>();
                    inboundByCoord[target.coord] = mapStates;
                }
                if (mapStates.Count >= MaxStatesPerNode)
                    return;

                var tempOdds = RunOddsSet.FromSerializable(state.OddsSave, new Rng(state.UnknownRngSave));
                string key = state.BuildDedupeKey(tempOdds.UnknownMapPoint);
                if (!mapStates.ContainsKey(key))
                    mapStates[key] = (state, stepsAhead);
            }

            foreach (var dp in directPoints)
                EnqueueInbound(dp, initialState, 1, isDirect: true);

            // Topological order: sort all known points by (row, col)
            var orderedPoints = accums.Values
                .Select(a => a.Point)
                .OrderBy(p => p.coord.row)
                .ThenBy(p => p.coord.col)
                .ToList();

            int lastGridRow = map.GetRowCount() - 1;

            foreach (var pt in orderedPoints)
            {
                if (!inboundByCoord.TryGetValue(pt.coord, out var incoming) || incoming.Count == 0)
                    continue;

                var acc = accums[pt.coord];
                foreach (var kv in incoming)
                {
                    SimState inState = kv.Value.State;
                    int stepsAhead = kv.Value.StepsAhead;

                    (NodeOutcome? outcome, SimState outState) = EvaluateNode(
                        pt, inState, stepsAhead, runState, liveRooms, map, acc.IsDirectlyReachable);

                    if (outcome != null && !acc.Outcomes.ContainsKey(outcome.DedupeKey))
                        acc.Outcomes[outcome.DedupeKey] = outcome;

                    if (acc.OutboundStates.Count < MaxStatesPerNode)
                    {
                        var outOdds = RunOddsSet.FromSerializable(outState.OddsSave, new Rng(outState.UnknownRngSave));
                        string outKey = outState.BuildDedupeKey(outOdds.UnknownMapPoint);
                        if (!acc.OutboundStates.ContainsKey(outKey))
                            acc.OutboundStates[outKey] = outState;
                    }
                }

                // Propagate outbound states to children (plus Boss fallback from last row)
                var nextTargets = GetNextMapPoints(pt, map, lastGridRow);
                foreach (var child in nextTargets)
                {
                    foreach (var outState in acc.OutboundStates.Values)
                        EnqueueInbound(child, outState, acc.MinStepsAhead + 1, isDirect: false);
                }
            }

            var nodePreviews = new Dictionary<MapCoord, NodePreview>(accums.Count);
            foreach (var kv in accums)
            {
                var acc = kv.Value;
                bool isVisited = visitedSet.Contains(kv.Key);
                bool isReachable = !isVisited && acc.MinStepsAhead < int.MaxValue;
                var outcomes = acc.Outcomes.Values.ToList();
                (string badgeText, string badgeCategory) = BuildCompactBadge(acc.Point.PointType, isVisited, isReachable, outcomes, cfg.BadgeMaxChars);

                nodePreviews[kv.Key] = new NodePreview(
                    kv.Key,
                    acc.Point.PointType,
                    isVisited,
                    acc.IsDirectlyReachable,
                    isReachable,
                    isReachable ? acc.MinStepsAhead : -1,
                    outcomes,
                    badgeText,
                    badgeCategory);
            }

            ActQueueSummary queueSummary = BuildQueueSummary(runState, liveRooms, initialState, cfg);

            return new MapPeekSnapshot(
                runState.CurrentActIndex,
                SafeLoc(act.Title, act.Id.Entry),
                runState.Rng.Seed,
                runState.TotalFloor,
                runState.CurrentMapCoord,
                runState.Players.Count > 1,
                nodePreviews,
                queueSummary);
        }
        catch (Exception ex)
        {
            LastError = ex.ToString();
            Log.Error($"[MapPeek] BuildSnapshot failed: {ex}");
            return null;
        }
    }

    private static List<MapPoint> CollectAllUniquePoints(ActMap map)
    {
        var seen = new Dictionary<MapCoord, MapPoint>();
        foreach (var pt in map.GetAllMapPoints())
        {
            if (pt != null)
                seen[pt.coord] = pt;
        }
        if (map.StartingMapPoint != null)
            seen[map.StartingMapPoint.coord] = map.StartingMapPoint;
        if (map.BossMapPoint != null)
            seen[map.BossMapPoint.coord] = map.BossMapPoint;
        if (map.SecondBossMapPoint != null)
            seen[map.SecondBossMapPoint.coord] = map.SecondBossMapPoint;
        return seen.Values.ToList();
    }

    private static IReadOnlyList<MapPoint> GetDirectlyReachablePoints(RunState runState, ActMap map)
    {
        if (runState.VisitedMapCoords.Count == 0)
        {
            if (map.StartingMapPoint != null)
                return new[] { map.StartingMapPoint };
            return map.GetPointsInRow(0).ToList();
        }

        MapCoord lastCoord = runState.VisitedMapCoords[^1];
        if (map.SecondBossMapPoint != null && map.BossMapPoint != null && lastCoord == map.BossMapPoint.coord)
            return new[] { map.SecondBossMapPoint };

        if (lastCoord.row == map.GetRowCount() - 1 && map.BossMapPoint != null)
            return new[] { map.BossMapPoint };

        if (!map.HasPoint(lastCoord))
        {
            return map.StartingMapPoint != null
                ? new[] { map.StartingMapPoint }
                : Array.Empty<MapPoint>();
        }

        MapPoint? lastPoint = map.GetPoint(lastCoord);
        if (lastPoint == null)
            return Array.Empty<MapPoint>();
        return MapTravel.GetTravelablePointsFrom(runState, lastPoint).ToList();
    }

    private static IEnumerable<MapPoint> GetNextMapPoints(MapPoint pt, ActMap map, int lastGridRow)
    {
        if (pt.Children.Count > 0)
        {
            foreach (var c in pt.Children)
                yield return c;
            yield break;
        }

        if (pt.coord.row == lastGridRow && map.BossMapPoint != null && pt.coord != map.BossMapPoint.coord)
        {
            yield return map.BossMapPoint;
        }
        else if (map.BossMapPoint != null && pt.coord == map.BossMapPoint.coord && map.SecondBossMapPoint != null)
        {
            yield return map.SecondBossMapPoint;
        }
    }

    private static (NodeOutcome? Outcome, SimState OutState) EvaluateNode(
        MapPoint point,
        SimState inState,
        int stepsAhead,
        RunState realRunState,
        RoomSet liveRooms,
        ActMap map,
        bool isFirstStepFromCurrent)
    {
        int floorBeforeAppend = realRunState.TotalFloor + stepsAhead - 1;
        int floorAfterAppend = realRunState.TotalFloor + stepsAhead;
        int actFloor = point.coord.row + 1;

        switch (point.PointType)
        {
            case MapPointType.Monster:
            {
                if (liveRooms.normalEncounters.Count == 0)
                    return (null, inState);
                int idx = inState.NormalIndex % liveRooms.normalEncounters.Count;
                EncounterModel enc = liveRooms.normalEncounters[idx];
                EncounterPreview encPreview = ResolveEncounterPreview(enc, realRunState, floorAfterAppend, actFloor, RoomType.Monster);
                var outcome = new NodeOutcome(
                    RoomType.Monster,
                    encPreview,
                    null,
                    inState.NormalIndex + 1,
                    inState.UnknownStepsTaken,
                    $"M|{encPreview.EncounterId}|{floorAfterAppend}");
                var outState = new SimState(
                    inState.NormalIndex + 1,
                    inState.EliteIndex,
                    inState.EventIndex,
                    inState.BossIndex,
                    inState.UnknownRngSave,
                    inState.OddsSave,
                    false,
                    inState.UnknownStepsTaken,
                    inState.VisitedEvents);
                return (outcome, outState);
            }

            case MapPointType.Elite:
            {
                if (liveRooms.eliteEncounters.Count == 0)
                    return (null, inState);
                int idx = inState.EliteIndex % liveRooms.eliteEncounters.Count;
                EncounterModel enc = liveRooms.eliteEncounters[idx];
                EncounterPreview encPreview = ResolveEncounterPreview(enc, realRunState, floorAfterAppend, actFloor, RoomType.Elite);
                var outcome = new NodeOutcome(
                    RoomType.Elite,
                    encPreview,
                    null,
                    inState.EliteIndex + 1,
                    inState.UnknownStepsTaken,
                    $"E|{encPreview.EncounterId}|{floorAfterAppend}");
                var outState = new SimState(
                    inState.NormalIndex,
                    inState.EliteIndex + 1,
                    inState.EventIndex,
                    inState.BossIndex,
                    inState.UnknownRngSave,
                    inState.OddsSave,
                    false,
                    inState.UnknownStepsTaken,
                    inState.VisitedEvents);
                return (outcome, outState);
            }

            case MapPointType.Boss:
            {
                EncounterModel? boss = (inState.BossIndex != 0 && liveRooms.HasSecondBoss)
                    ? liveRooms.SecondBoss
                    : TryGetBoss(liveRooms);
                if (boss == null)
                    return (null, inState);
                EncounterPreview encPreview = ResolveEncounterPreview(boss, realRunState, floorAfterAppend, actFloor, RoomType.Boss);
                var outcome = new NodeOutcome(
                    RoomType.Boss,
                    encPreview,
                    null,
                    inState.BossIndex + 1,
                    inState.UnknownStepsTaken,
                    $"B|{encPreview.EncounterId}|{floorAfterAppend}");
                var outState = new SimState(
                    inState.NormalIndex,
                    inState.EliteIndex,
                    inState.EventIndex,
                    inState.BossIndex + 1,
                    inState.UnknownRngSave,
                    inState.OddsSave,
                    false,
                    inState.UnknownStepsTaken,
                    inState.VisitedEvents);
                return (outcome, outState);
            }

            case MapPointType.Ancient:
            {
                AncientEventModel? ancient = liveRooms.HasAncient ? liveRooms.Ancient : null;
                if (ancient == null)
                    return (null, inState);
                EventPreview evPreview = ResolveEventPreview(ancient, realRunState, floorBeforeAppend, floorAfterAppend, actFloor);
                var outcome = new NodeOutcome(
                    RoomType.Event,
                    evPreview.CombatEncounter,
                    evPreview,
                    0,
                    inState.UnknownStepsTaken,
                    $"A|{evPreview.EventId}");
                var outState = new SimState(
                    inState.NormalIndex,
                    inState.EliteIndex,
                    inState.EventIndex,
                    inState.BossIndex,
                    inState.UnknownRngSave,
                    inState.OddsSave,
                    false,
                    inState.UnknownStepsTaken,
                    inState.VisitedEvents);
                return (outcome, outState);
            }

            case MapPointType.Unknown:
            {
                return SimulateUnknownNode(
                    point, inState, realRunState, liveRooms, floorBeforeAppend, floorAfterAppend, actFloor, isFirstStepFromCurrent);
            }

            case MapPointType.Shop:
            {
                var outcome = new NodeOutcome(RoomType.Shop, null, null, 0, inState.UnknownStepsTaken, "S");
                var outState = new SimState(
                    inState.NormalIndex,
                    inState.EliteIndex,
                    inState.EventIndex,
                    inState.BossIndex,
                    inState.UnknownRngSave,
                    inState.OddsSave,
                    true,
                    inState.UnknownStepsTaken,
                    inState.VisitedEvents);
                return (outcome, outState);
            }

            case MapPointType.Treasure:
            {
                var outcome = new NodeOutcome(RoomType.Treasure, null, null, 0, inState.UnknownStepsTaken, "T");
                var outState = new SimState(
                    inState.NormalIndex,
                    inState.EliteIndex,
                    inState.EventIndex,
                    inState.BossIndex,
                    inState.UnknownRngSave,
                    inState.OddsSave,
                    false,
                    inState.UnknownStepsTaken,
                    inState.VisitedEvents);
                return (outcome, outState);
            }

            case MapPointType.RestSite:
            {
                var outcome = new NodeOutcome(RoomType.RestSite, null, null, 0, inState.UnknownStepsTaken, "R");
                var outState = new SimState(
                    inState.NormalIndex,
                    inState.EliteIndex,
                    inState.EventIndex,
                    inState.BossIndex,
                    inState.UnknownRngSave,
                    inState.OddsSave,
                    false,
                    inState.UnknownStepsTaken,
                    inState.VisitedEvents);
                return (outcome, outState);
            }

            default:
                return (null, inState);
        }
    }

    private static (NodeOutcome? Outcome, SimState OutState) SimulateUnknownNode(
        MapPoint? point,
        SimState inState,
        RunState realRunState,
        RoomSet liveRooms,
        int floorBeforeAppend,
        int floorAfterAppend,
        int actFloor,
        bool isFirstStepFromCurrent)
    {
        var clonedRng = new Rng(inState.UnknownRngSave);
        var clonedOdds = RunOddsSet.FromSerializable(inState.OddsSave, clonedRng);
        var proxyBeforeAppend = new PreviewRunStateProxy(
            realRunState,
            floorBeforeAppend,
            actFloor,
            inState.VisitedEvents,
            inState.UnknownStepsTaken);

        HashSet<RoomType> blacklist;
        if (isFirstStepFromCurrent && point != null)
        {
            blacklist = RunManager.BuildRoomTypeBlacklist(realRunState.CurrentMapPointHistoryEntry, point.Children);
        }
        else
        {
            blacklist = new HashSet<RoomType>();
            if (inState.PrevWasShop || (point != null && point.Children.Count > 0 && point.Children.All(c => c.PointType == MapPointType.Shop)))
                blacklist.Add(RoomType.Shop);
        }

        // Tutorial first-run rule (mirrors RunManager.TryGetRoomTypeForTutorial)
        RoomType rolledType;
        if (realRunState.Players.Count == 1
            && realRunState.UnlockState.NumberOfRuns == 0
            && inState.UnknownStepsTaken == 0
            && !realRunState.MapPointHistory.SelectMany(a => a).Any(e => e.MapPointType == MapPointType.Unknown))
        {
            rolledType = RoomType.Event;
        }
        else
        {
            rolledType = clonedOdds.UnknownMapPoint.Roll(blacklist, proxyBeforeAppend);
        }

        SerializableRng nextRngSave = clonedRng.ToSerializable();
        SerializableRunOddsSet nextOddsSave = clonedOdds.ToSerializable();

        switch (rolledType)
        {
            case RoomType.Event:
            {
                int eventIdx = inState.EventIndex;
                var nextVisited = new HashSet<ModelId>(inState.VisitedEvents);
                EventPreview? evPreview = null;

                if (liveRooms.events.Count > 0)
                {
                    for (int i = 0; i < liveRooms.events.Count; i++)
                    {
                        EventModel candidate = liveRooms.events[eventIdx % liveRooms.events.Count];
                        if (candidate.IsAllowed(proxyBeforeAppend) && !nextVisited.Contains(candidate.Id))
                            break;
                        eventIdx++;
                    }

                    EventModel picked = liveRooms.events[eventIdx % liveRooms.events.Count];
                    EventModel modified = Hook.ModifyNextEvent(proxyBeforeAppend, picked);
                    nextVisited.Add(modified.Id);
                    eventIdx++;
                    evPreview = ResolveEventPreview(modified, realRunState, floorBeforeAppend, floorAfterAppend, actFloor);
                }

                var outcome = new NodeOutcome(
                    RoomType.Event,
                    evPreview?.CombatEncounter,
                    evPreview,
                    eventIdx,
                    inState.UnknownStepsTaken + 1,
                    $"U:Ev|{evPreview?.EventId ?? "unknown"}|{floorAfterAppend}");

                var outState = new SimState(
                    inState.NormalIndex,
                    inState.EliteIndex,
                    eventIdx,
                    inState.BossIndex,
                    nextRngSave,
                    nextOddsSave,
                    false,
                    inState.UnknownStepsTaken + 1,
                    nextVisited);
                return (outcome, outState);
            }

            case RoomType.Monster:
            {
                EncounterPreview? encPreview = null;
                if (liveRooms.normalEncounters.Count > 0)
                {
                    EncounterModel enc = liveRooms.normalEncounters[inState.NormalIndex % liveRooms.normalEncounters.Count];
                    encPreview = ResolveEncounterPreview(enc, realRunState, floorAfterAppend, actFloor, RoomType.Monster);
                }
                int nextNormal = inState.NormalIndex + 1;
                var outcome = new NodeOutcome(
                    RoomType.Monster,
                    encPreview,
                    null,
                    nextNormal,
                    inState.UnknownStepsTaken + 1,
                    $"U:M|{encPreview?.EncounterId ?? "unknown"}|{floorAfterAppend}");
                var outState = new SimState(
                    nextNormal,
                    inState.EliteIndex,
                    inState.EventIndex,
                    inState.BossIndex,
                    nextRngSave,
                    nextOddsSave,
                    false,
                    inState.UnknownStepsTaken + 1,
                    inState.VisitedEvents);
                return (outcome, outState);
            }

            case RoomType.Elite:
            {
                EncounterPreview? encPreview = null;
                if (liveRooms.eliteEncounters.Count > 0)
                {
                    EncounterModel enc = liveRooms.eliteEncounters[inState.EliteIndex % liveRooms.eliteEncounters.Count];
                    encPreview = ResolveEncounterPreview(enc, realRunState, floorAfterAppend, actFloor, RoomType.Elite);
                }
                int nextElite = inState.EliteIndex + 1;
                var outcome = new NodeOutcome(
                    RoomType.Elite,
                    encPreview,
                    null,
                    nextElite,
                    inState.UnknownStepsTaken + 1,
                    $"U:E|{encPreview?.EncounterId ?? "unknown"}|{floorAfterAppend}");
                var outState = new SimState(
                    inState.NormalIndex,
                    nextElite,
                    inState.EventIndex,
                    inState.BossIndex,
                    nextRngSave,
                    nextOddsSave,
                    false,
                    inState.UnknownStepsTaken + 1,
                    inState.VisitedEvents);
                return (outcome, outState);
            }

            case RoomType.Shop:
            {
                var outcome = new NodeOutcome(
                    RoomType.Shop,
                    null,
                    null,
                    0,
                    inState.UnknownStepsTaken + 1,
                    "U:Shop");
                var outState = new SimState(
                    inState.NormalIndex,
                    inState.EliteIndex,
                    inState.EventIndex,
                    inState.BossIndex,
                    nextRngSave,
                    nextOddsSave,
                    true,
                    inState.UnknownStepsTaken + 1,
                    inState.VisitedEvents);
                return (outcome, outState);
            }

            case RoomType.Treasure:
            {
                var outcome = new NodeOutcome(
                    RoomType.Treasure,
                    null,
                    null,
                    0,
                    inState.UnknownStepsTaken + 1,
                    "U:Treasure");
                var outState = new SimState(
                    inState.NormalIndex,
                    inState.EliteIndex,
                    inState.EventIndex,
                    inState.BossIndex,
                    nextRngSave,
                    nextOddsSave,
                    false,
                    inState.UnknownStepsTaken + 1,
                    inState.VisitedEvents);
                return (outcome, outState);
            }

            default:
            {
                var outcome = new NodeOutcome(
                    rolledType,
                    null,
                    null,
                    0,
                    inState.UnknownStepsTaken + 1,
                    $"U:{rolledType}");
                var outState = new SimState(
                    inState.NormalIndex,
                    inState.EliteIndex,
                    inState.EventIndex,
                    inState.BossIndex,
                    nextRngSave,
                    nextOddsSave,
                    false,
                    inState.UnknownStepsTaken + 1,
                    inState.VisitedEvents);
                return (outcome, outState);
            }
        }
    }

    public static EncounterPreview ResolveEncounterPreview(
        EncounterModel canonicalOrMutable,
        RunState realRunState,
        int targetTotalFloor,
        int targetActFloor,
        RoomType roomType)
    {
        string title = SafeLoc(canonicalOrMutable.Title, canonicalOrMutable.Id.Entry);
        var entries = new List<MonsterGroupEntry>();
        bool usedFallback = false;

        try
        {
            EncounterModel mutable = canonicalOrMutable.CanonicalInstance.ToMutable();
            var proxy = new PreviewRunStateProxy(realRunState, targetTotalFloor, targetActFloor, realRunState.VisitedEventIds);
            mutable.GenerateMonstersWithSlots(proxy);

            var order = new List<string>();
            var names = new Dictionary<string, string>();
            var counts = new Dictionary<string, int>();

            foreach ((MonsterModel monster, string? _) in mutable.MonstersWithSlots)
            {
                string id = monster.Id.Entry;
                if (!counts.ContainsKey(id))
                {
                    order.Add(id);
                    names[id] = SafeLoc(monster.Title, id);
                    counts[id] = 0;
                }
                counts[id]++;
            }

            foreach (string id in order)
                entries.Add(new MonsterGroupEntry(id, names[id], counts[id]));
        }
        catch
        {
            usedFallback = true;
            foreach (MonsterModel m in canonicalOrMutable.AllPossibleMonsters)
            {
                string id = m.Id.Entry;
                if (entries.All(e => e.MonsterId != id))
                    entries.Add(new MonsterGroupEntry(id, SafeLoc(m.Title, id), 1));
            }
        }

        return new EncounterPreview(
            canonicalOrMutable.Id.Entry,
            title,
            canonicalOrMutable.IsWeak,
            roomType,
            entries,
            usedFallback);
    }

    public static EventPreview ResolveEventPreview(
        EventModel eventModel,
        RunState realRunState,
        int floorBeforeAppend,
        int floorAfterAppend,
        int actFloor)
    {
        string title = SafeLoc(eventModel.Title, eventModel.Id.Entry);
        string typeLabel = ClassifyEventType(eventModel, realRunState.Players.Count > 1);

        EncounterPreview? combat = null;
        EncounterModel? enc = eventModel.CanonicalEncounter;
        if (enc != null)
        {
            combat = ResolveEncounterPreview(enc, realRunState, floorAfterAppend, actFloor, RoomType.Monster);
        }

        return new EventPreview(
            eventModel.Id.Entry,
            title,
            typeLabel,
            eventModel.IsShared,
            eventModel.IsDeterministic,
            combat);
    }

    private static string ClassifyEventType(EventModel eventModel, bool isMultiplayer)
    {
        string baseType;
        if (eventModel is AncientEventModel || eventModel.LayoutType == EventLayoutType.Ancient)
            baseType = "先祖事件";
        else if (eventModel.LayoutType == EventLayoutType.Combat || eventModel.CanonicalEncounter != null)
            baseType = "战斗事件";
        else if (eventModel.LayoutType == EventLayoutType.Custom)
            baseType = "特殊事件";
        else
            baseType = "普通事件";

        if (!isMultiplayer)
            return baseType;

        return eventModel.IsShared ? $"{baseType}·共享" : $"{baseType}·独立";
    }

    private static ActQueueSummary BuildQueueSummary(RunState runState, RoomSet liveRooms, SimState initialState, MapPeekConfig cfg)
    {
        var upcomingNormals = new List<EncounterPreview>();
        if (liveRooms.normalEncounters.Count > 0)
        {
            int count = Math.Min(cfg.QueueNormalCount, liveRooms.normalEncounters.Count);
            for (int i = 0; i < count; i++)
            {
                int idx = (initialState.NormalIndex + i) % liveRooms.normalEncounters.Count;
                upcomingNormals.Add(ResolveEncounterPreview(
                    liveRooms.normalEncounters[idx],
                    runState,
                    runState.TotalFloor + i + 1,
                    Math.Max(1, runState.ActFloor + i + 1),
                    RoomType.Monster));
            }
        }

        var upcomingElites = new List<EncounterPreview>();
        if (liveRooms.eliteEncounters.Count > 0)
        {
            int count = Math.Min(cfg.QueueEliteCount, liveRooms.eliteEncounters.Count);
            for (int i = 0; i < count; i++)
            {
                int idx = (initialState.EliteIndex + i) % liveRooms.eliteEncounters.Count;
                upcomingElites.Add(ResolveEncounterPreview(
                    liveRooms.eliteEncounters[idx],
                    runState,
                    runState.TotalFloor + i + 1,
                    Math.Max(1, runState.ActFloor + i + 1),
                    RoomType.Elite));
            }
        }

        var upcomingUnknowns = new List<NodeOutcome>();
        SimState cur = initialState;
        for (int i = 0; i < cfg.QueueUnknownCount; i++)
        {
            (NodeOutcome? outcome, SimState next) = SimulateUnknownNode(
                null,
                cur,
                runState,
                liveRooms,
                runState.TotalFloor + i,
                runState.TotalFloor + i + 1,
                Math.Max(1, runState.ActFloor + i + 1),
                isFirstStepFromCurrent: i == 0);
            if (outcome != null)
                upcomingUnknowns.Add(outcome);
            cur = next;
        }

        int bossActFloor = Math.Max(1, runState.Map.GetRowCount() + 1);
        int bossTotalFloor = runState.TotalFloor + Math.Max(1, bossActFloor - runState.ActFloor);
        EncounterModel? bossModel = TryGetBoss(liveRooms);
        EncounterPreview? boss = bossModel != null
            ? ResolveEncounterPreview(bossModel, runState, bossTotalFloor, bossActFloor, RoomType.Boss)
            : null;
        EncounterPreview? secondBoss = liveRooms.HasSecondBoss && liveRooms.SecondBoss != null
            ? ResolveEncounterPreview(liveRooms.SecondBoss, runState, bossTotalFloor + 1, bossActFloor + 1, RoomType.Boss)
            : null;
        EventPreview? ancient = liveRooms.HasAncient
            ? ResolveEventPreview(liveRooms.Ancient, runState, runState.TotalFloor, runState.TotalFloor + 1, 1)
            : null;

        return new ActQueueSummary(upcomingNormals, upcomingElites, upcomingUnknowns, boss, secondBoss, ancient);
    }

    private static EncounterModel? TryGetBoss(RoomSet liveRooms)
    {
        try
        {
            return liveRooms.Boss;
        }
        catch
        {
            return null;
        }
    }

    private static (string Text, string Category) BuildCompactBadge(
        MapPointType pointType,
        bool isVisited,
        bool isReachable,
        IReadOnlyList<NodeOutcome> outcomes,
        int maxChars)
    {
        if (isVisited || !isReachable || outcomes.Count == 0)
            return (string.Empty, string.Empty);

        if (pointType is not (MapPointType.Monster or MapPointType.Elite or MapPointType.Unknown or MapPointType.Boss))
            return (string.Empty, string.Empty);

        if (outcomes.Count == 1)
        {
            NodeOutcome o = outcomes[0];
            return o.ResolvedRoomType switch
            {
                RoomType.Monster => (ShortenBadge(FormatMonsterBadge(o.Encounter), maxChars), pointType == MapPointType.Unknown ? "unknown_combat" : "monster"),
                RoomType.Elite => (ShortenBadge(FormatMonsterBadge(o.Encounter), maxChars), pointType == MapPointType.Unknown ? "unknown_elite" : "elite"),
                RoomType.Boss => (ShortenBadge(o.Encounter?.Title ?? "Boss", maxChars), "boss"),
                RoomType.Event => (ShortenBadge(o.Event?.Title ?? "事件", maxChars), o.Event?.CombatEncounter != null ? "unknown_combat" : "unknown_event"),
                RoomType.Shop => ("商店", "unknown_shop"),
                RoomType.Treasure => ("宝箱", "unknown_treasure"),
                _ => (o.ResolvedRoomType.ToString(), "multi")
            };
        }

        // Multiple path-dependent outcomes
        if (pointType == MapPointType.Unknown)
        {
            var distinctTypes = outcomes.Select(o => o.ResolvedRoomType).Distinct().ToList();
            if (distinctTypes.Count == 1 && distinctTypes[0] == RoomType.Event)
                return ($"{outcomes.Count}种事件", "multi");
            return ($"{outcomes.Count}种可能", "multi");
        }

        string firstLabel = outcomes[0].Encounter != null
            ? FormatMonsterBadge(outcomes[0].Encounter)
            : outcomes[0].ResolvedRoomType.ToString();
        int prefixLimit = Math.Max(3, maxChars - 3);
        return ($"{ShortenBadge(firstLabel, prefixLimit)}等{outcomes.Count}", "multi");
    }

    private static string FormatMonsterBadge(EncounterPreview? enc)
    {
        if (enc == null)
            return "战斗";
        if (enc.Monsters.Count == 0)
            return enc.Title;
        if (enc.Monsters.Count == 1)
        {
            var m = enc.Monsters[0];
            return m.Count > 1 ? $"{m.Name}×{m.Count}" : m.Name;
        }
        return enc.Title;
    }

    public static string ShortenBadge(string text, int maxChars = 9)
    {
        string clean = StripBbCode(text).Trim();
        if (clean.Length <= maxChars)
            return clean;
        return clean[..(maxChars - 1)] + "…";
    }

    public static string StripBbCode(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        return BbCodeTagRegex.Replace(text, string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
    }

    private static string SafeLoc(LocString? loc, string fallback)
    {
        if (loc == null)
            return fallback;
        try
        {
            string? formatted = loc.GetFormattedText();
            if (!string.IsNullOrWhiteSpace(formatted))
                return StripBbCode(formatted);
        }
        catch
        {
            // Fallback to raw text or ID
        }
        try
        {
            string? raw = loc.GetRawText();
            if (!string.IsNullOrWhiteSpace(raw))
                return StripBbCode(raw);
        }
        catch
        {
            // Fallback to ID
        }
        return fallback;
    }

    private static SerializableRunOddsSet CloneOddsSave(SerializableRunOddsSet src, SerializableRng rng)
    {
        // Round-trip through RunOddsSet to deep-clone internal dictionaries without sharing references
        var tmp = RunOddsSet.FromSerializable(src, new Rng(rng));
        return tmp.ToSerializable();
    }
}
