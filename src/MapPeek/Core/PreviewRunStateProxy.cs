using System.Collections;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Dread;
using MegaCrit.Sts2.Core.Odds;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using MegaCrit.Sts2.Core.Saves.Runs;
using MegaCrit.Sts2.Core.Unlocks;

namespace MapPeek.Core;

/// <summary>
/// Read-only wrapper around <see cref="RunState"/> used exclusively during local map-peek simulation.
/// Overrides floor numbers, visited events, and virtual history length without ever mutating the real RunState.
/// </summary>
internal sealed class PreviewRunStateProxy : IRunState
{
    private readonly RunState _real;
    private readonly int _totalFloor;
    private readonly int _actFloor;
    private readonly IReadOnlySet<ModelId> _visitedEventIds;
    private readonly IReadOnlyList<IReadOnlyList<MapPointHistoryEntry>> _mapPointHistory;

    public PreviewRunStateProxy(
        RunState real,
        int totalFloor,
        int actFloor,
        IReadOnlySet<ModelId> visitedEventIds,
        int extraUnknownHistoryCount = 0)
    {
        _real = real;
        _totalFloor = totalFloor;
        _actFloor = actFloor;
        _visitedEventIds = visitedEventIds;
        _mapPointHistory = extraUnknownHistoryCount > 0
            ? new VirtualHistoryList(real.MapPointHistory, extraUnknownHistoryCount, real)
            : real.MapPointHistory;
    }

    public IReadOnlyList<ActModel> Acts => _real.Acts;
    public int CurrentActIndex { get => _real.CurrentActIndex; set { } }
    public ActModel Act => _real.Act;
    public ActMap Map { get => _real.Map; set { } }
    public IReadOnlyList<MapCoord> VisitedMapCoords => _real.VisitedMapCoords;
    public MapCoord? CurrentMapCoord => _real.CurrentMapCoord;
    public GameMode GameMode => _real.GameMode;
    public bool IsCustomGame => _real.IsCustomGame;
    public MapPoint? CurrentMapPoint => _real.CurrentMapPoint;
    public RunLocation RunLocation => _real.RunLocation;
    public MapLocation MapLocation => _real.MapLocation;
    public int ActFloor { get => _actFloor; set { } }
    public int TotalFloor => _totalFloor;
    public int CurrentRoomCount => _real.CurrentRoomCount;
    public AbstractRoom? CurrentRoom => _real.CurrentRoom;
    public AbstractRoom? BaseRoom => _real.BaseRoom;
    public bool IsGameOver => _real.IsGameOver;
    public int AscensionLevel => _real.AscensionLevel;
    public RunRngSet Rng => _real.Rng;
    public RunOddsSet Odds => _real.Odds;
    public RelicGrabBag SharedRelicGrabBag => _real.SharedRelicGrabBag;
    public UnlockState UnlockState => _real.UnlockState;
    public IReadOnlyList<ModifierModel> Modifiers => _real.Modifiers;
    public IReadOnlyList<BadgeModel> BadgeModels => _real.BadgeModels;
    public IReadOnlyList<RunModel> RunModels => _real.RunModels;
    public DominionModel? Dominion => _real.Dominion;
    public IReadOnlyList<IReadOnlyList<MapPointHistoryEntry>> MapPointHistory => _mapPointHistory;
    public MapPointHistoryEntry? CurrentMapPointHistoryEntry => _real.CurrentMapPointHistoryEntry;
    public ExtraRunFields ExtraFields => _real.ExtraFields;
    public CardMultiplayerConstraint CardMultiplayerConstraint => ((IRunState)_real).CardMultiplayerConstraint;
    public IReadOnlySet<ModelId> VisitedEventIds => _visitedEventIds;

    // IPlayerCollection
    public IReadOnlyList<Player> Players => _real.Players;
    public int GetPlayerSlotIndex(Player player) => _real.GetPlayerSlotIndex(player);
    public Player? GetPlayer(ulong netId) => _real.GetPlayer(netId);

    // ICardScope (read-only / safe no-op mutations)
    public T CreateCard<T>(Player owner) where T : CardModel => _real.CreateCard<T>(owner);
    public CardModel CreateCard(CardModel canonicalCard, Player owner) => _real.CreateCard(canonicalCard, owner);
    public CardModel CloneCard(CardModel mutableCard) => _real.CloneCard(mutableCard);
    public void AddCard(CardModel mutableCard, Player owner) { }
    public void RemoveCard(CardModel card) { }
    public ICardScope DebugOnlyGet(CardScope scope) => this;

    // Read-only / safe no-op methods
    public bool ContainsCard(CardModel card) => _real.ContainsCard(card);
    public CardModel LoadCard(SerializableCard serializableCard, Player owner) => _real.LoadCard(serializableCard, owner);
    public void AppendToMapPointHistory(MapPointType mapPointType, RoomType initialRoomType, ModelId? modelId) { }
    public MapPointHistoryEntry? GetHistoryEntryFor(MapLocation location) => _real.GetHistoryEntryFor(location);
    public IEnumerable<AbstractModel> IterateHookListeners(ICombatState? childCombatState) => _real.IterateHookListeners(childCombatState);
    public int GetAndIncrementNextRoomId() => _real.GetAndIncrementNextRoomId();

    private sealed class VirtualHistoryList : IReadOnlyList<IReadOnlyList<MapPointHistoryEntry>>
    {
        private readonly IReadOnlyList<IReadOnlyList<MapPointHistoryEntry>> _inner;
        private readonly List<MapPointHistoryEntry> _extraAct;

        public VirtualHistoryList(IReadOnlyList<IReadOnlyList<MapPointHistoryEntry>> inner, int extraUnknownCount, IPlayerCollection players)
        {
            _inner = inner;
            _extraAct = new List<MapPointHistoryEntry>(extraUnknownCount);
            for (int i = 0; i < extraUnknownCount; i++)
            {
                var entry = new MapPointHistoryEntry(MapPointType.Unknown, players);
                _extraAct.Add(entry);
            }
        }

        public int Count => _inner.Count + 1;
        public IReadOnlyList<MapPointHistoryEntry> this[int index] => index < _inner.Count ? _inner[index] : _extraAct;

        public IEnumerator<IReadOnlyList<MapPointHistoryEntry>> GetEnumerator()
        {
            for (int i = 0; i < _inner.Count; i++)
                yield return _inner[i];
            yield return _extraAct;
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
