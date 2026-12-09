using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Rooms;

namespace MapPeek.Core;

public enum BadgeDisplayMode
{
    AllReachable = 0,
    NextStepOnly = 1,
    HoverOnly = 2
}

public sealed record MonsterGroupEntry(
    string MonsterId,
    string Name,
    int Count
);

public sealed record EncounterPreview(
    string EncounterId,
    string Title,
    bool IsWeak,
    RoomType RoomType,
    IReadOnlyList<MonsterGroupEntry> Monsters,
    bool IsFallbackAllPossible = false
);

public sealed record EventPreview(
    string EventId,
    string Title,
    string EventTypeLabel,
    bool IsShared,
    bool IsDeterministic,
    EncounterPreview? CombatEncounter
);

public sealed record NodeOutcome(
    RoomType ResolvedRoomType,
    EncounterPreview? Encounter,
    EventPreview? Event,
    int QueuePosition,
    int PriorUnknownCount,
    string DedupeKey
);

public sealed record NodePreview(
    MapCoord Coord,
    MapPointType PointType,
    bool IsVisited,
    bool IsDirectlyReachable,
    bool IsReachable,
    int MinStepsAhead,
    IReadOnlyList<NodeOutcome> Outcomes,
    string CompactBadgeText,
    string BadgeCategory
);

public sealed record ActQueueSummary(
    IReadOnlyList<EncounterPreview> UpcomingNormals,
    IReadOnlyList<EncounterPreview> UpcomingElites,
    IReadOnlyList<NodeOutcome> UpcomingUnknowns,
    EncounterPreview? Boss,
    EncounterPreview? SecondBoss,
    EventPreview? Ancient
);

public sealed record MapPeekSnapshot(
    int ActIndex,
    string ActTitle,
    ulong Seed,
    int TotalFloor,
    MapCoord? CurrentCoord,
    bool IsMultiplayer,
    IReadOnlyDictionary<MapCoord, NodePreview> Nodes,
    ActQueueSummary QueueSummary
);
