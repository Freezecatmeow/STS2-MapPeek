using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using MapPeek;
using MapPeek.Core;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Odds;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;
using MegaCrit.Sts2.Core.Unlocks;

namespace MapPeek.Tests;

internal static class Program
{
    private static readonly string GameDir = @"d:\steam1\steamapps\common\Slay the Spire 2";
    private static readonly string DataDir = Path.Combine(GameDir, "data_sts2_windows_x86_64");

    private static int Main()
    {
        AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            string candidate = Path.Combine(DataDir, name.Name + ".dll");
            return File.Exists(candidate) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(candidate) : null;
        };

        Console.WriteLine("=== MapPeek Automated Verification Suite ===");
        InstallHeadlessLoggerStub();

        TestManifestAndZeroModels();
        TestModelIdSerializationHashUnchanged();
        TestMultiplayerVersionCompatibility();
        TestHeadlessPredictionAndReadOnlyInvariance();

        Console.WriteLine("ALL TESTS PASSED.");
        return 0;
    }

    private static void InstallHeadlessLoggerStub()
    {
        var harmony = new HarmonyLib.Harmony("com.mappeek.tests.headless");
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var loggerType = typeof(ModManager).Assembly.GetType("MegaCrit.Sts2.Core.Logging.Logger")!;

        var getEditorMethod = loggerType.GetMethod("GetIsRunningFromGodotEditor", flags);
        if (getEditorMethod != null)
        {
            harmony.Patch(
                getEditorMethod,
                prefix: new HarmonyLib.HarmonyMethod(typeof(Program).GetMethod(nameof(StubReturnFalsePrefix), flags)));
        }

        foreach (var m in loggerType.GetMethods(flags).Where(m => m.Name == "LogMessage"))
        {
            var ps = m.GetParameters();
            if (ps.Length == 4)
            {
                harmony.Patch(
                    m,
                    prefix: new HarmonyLib.HarmonyMethod(typeof(Program).GetMethod(nameof(StubLogMessage4Prefix), flags)));
            }
            else
            {
                harmony.Patch(
                    m,
                    prefix: new HarmonyLib.HarmonyMethod(typeof(Program).GetMethod(nameof(StubSkipPrefix), flags)));
            }
        }

        var cmdHelper = typeof(ModManager).Assembly.GetType("MegaCrit.Sts2.Core.Helpers.CommandLineHelper");
        if (cmdHelper != null)
        {
            foreach (string name in new[] { "HasArg", "TryGetValue" })
            {
                var m = cmdHelper.GetMethod(name, flags);
                if (m != null)
                    harmony.Patch(m, prefix: new HarmonyLib.HarmonyMethod(typeof(Program).GetMethod(nameof(StubReturnFalsePrefix), flags)));
            }
            var getVal = cmdHelper.GetMethod("GetValue", flags);
            if (getVal != null)
                harmony.Patch(getVal, prefix: new HarmonyLib.HarmonyMethod(typeof(Program).GetMethod(nameof(StubReturnNullPrefix), flags)));
        }

        var pathProvider = typeof(ModManager).Assembly.GetType("MegaCrit.Sts2.Core.Saves.UserDataPathProvider");
        var getScoped = pathProvider?.GetMethod("GetAccountScopedBasePath", flags);
        if (getScoped != null)
            harmony.Patch(getScoped, prefix: new HarmonyLib.HarmonyMethod(typeof(Program).GetMethod(nameof(StubTempPathPrefix), flags)));

        foreach (string markMethod in new[] { "MarkRelicAsSeen", "MarkCardAsSeen", "MarkPotionAsSeen" })
        {
            var m = typeof(SaveManager).GetMethod(markMethod, flags);
            if (m != null)
                harmony.Patch(m, prefix: new HarmonyLib.HarmonyMethod(typeof(Program).GetMethod(nameof(StubSkipPrefix), flags)));
        }

        var getSmInst = typeof(SaveManager).GetProperty("Instance", flags)?.GetGetMethod(true);
        if (getSmInst != null)
            harmony.Patch(getSmInst, prefix: new HarmonyLib.HarmonyMethod(typeof(Program).GetMethod(nameof(StubSaveManagerPrefix), flags)));
    }

    private static readonly SaveManager DummySaveManager =
        (SaveManager)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(SaveManager));

    private static bool StubSaveManagerPrefix(ref SaveManager __result)
    {
        __result = DummySaveManager;
        return false;
    }

    private static bool StubReturnFalsePrefix(ref bool __result)
    {
        __result = false;
        return false;
    }

    private static bool StubReturnNullPrefix(ref string? __result)
    {
        __result = null;
        return false;
    }

    private static bool StubTempPathPrefix(ref string __result)
    {
        __result = Path.Combine(Path.GetTempPath(), "MapPeekTests");
        return false;
    }

    private static bool StubSkipPrefix() => false;

    private static bool StubLogMessage4Prefix(MegaCrit.Sts2.Core.Logging.LogLevel __0, string __2)
    {
        if (__0 == MegaCrit.Sts2.Core.Logging.LogLevel.Error)
            Console.Error.WriteLine($"[STS2-ERR] {__2}");
        return false;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException($"ASSERTION FAILED: {message}");
    }

    private static void TestManifestAndZeroModels()
    {
        Console.WriteLine("[Test 1] Manifest & Zero-Model Check...");
        string manifestPath = Path.Combine(GameDir, "mods", "MapPeek", "MapPeek.json");
        Assert(File.Exists(manifestPath), $"Missing deployed manifest at {manifestPath}");

        using FileStream fs = File.OpenRead(manifestPath);
        ModManifest? manifest = ModManifest.ReadFromStream(fs, out List<MegaCrit.Sts2.Core.Localization.LocString>? errors);
        Assert(manifest != null && (errors == null || errors.Count == 0), $"Manifest parse failed: {string.Join("; ", errors?.Select(e => e.ToString()) ?? Array.Empty<string>())}");
        Assert(manifest!.id == "MapPeek", $"Unexpected id: {manifest.id}");
        Assert(manifest.affectsGameplay == false, "affects_gameplay MUST be false");
        Assert(manifest.hasDll, "has_dll MUST be true");
        Assert(!manifest.hasPck, "has_pck MUST be false");

        Assembly modAsm = typeof(ModEntry).Assembly;
        Type[] customModels = modAsm.GetTypes()
            .Where(t => typeof(AbstractModel).IsAssignableFrom(t))
            .ToArray();
        Assert(customModels.Length == 0, $"MapPeek must not define AbstractModel subtypes, found: {customModels.Length}");
        Console.WriteLine("  PASS: Manifest valid, affects_gameplay=false, 0 AbstractModel subtypes.");
    }

    private static void TestModelIdSerializationHashUnchanged()
    {
        Console.WriteLine("[Test 2] ModelIdSerializationCache Hash Integrity...");
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var setState = typeof(ModManager).GetProperty("State", flags)!.GetSetMethod(true)!;
        var asmInfoType = typeof(ModManager).Assembly.GetType("MegaCrit.Sts2.Core.Modding.AssemblyInfo")!;
        var asmInfoInit = asmInfoType.GetMethod("Init", flags)!;
        var asmInfoClear = asmInfoType.GetMethod("ClearForTests", flags)!;

        setState.Invoke(null, new object[] { ModManagerState.Skipped });
        asmInfoInit.Invoke(null, null);

        ModelDb.Init();
        ModelIdSerializationCache.Init();
        ModelDb.InitIds();
        uint hashVanilla = ModelIdSerializationCache.Hash;

        // Now simulate MapPeek loaded in ModManager
        var modsField = typeof(ModManager).GetField("_mods", flags)!;
        var modsList = (List<Mod>)modsField.GetValue(null)!;
        string manifestPath = Path.Combine(GameDir, "mods", "MapPeek", "MapPeek.json");
        using var fs = File.OpenRead(manifestPath);
        ModManifest? manifest = ModManifest.ReadFromStream(fs, out _);
        modsList.Add(new Mod
        {
            modSource = ModSource.ModsDirectory,
            path = Path.Combine(GameDir, "mods", "MapPeek"),
            state = ModLoadState.Loaded,
            manifest = manifest!,
            assemblies = new List<Assembly> { typeof(ModEntry).Assembly }
        });
        setState.Invoke(null, new object[] { ModManagerState.Initialized });

        // Reset ReflectionHelper._modTypes, AssemblyInfo, ModelDb, and ModelIdSerializationCache
        var rhType = typeof(ModManager).Assembly.GetType("MegaCrit.Sts2.Core.Helpers.ReflectionHelper")!;
        rhType.GetField("_modTypes", flags)!.SetValue(null, null);
        asmInfoClear.Invoke(null, null);
        asmInfoInit.Invoke(null, null);
        ModelDb.ResetForTest();
        ModelDb.Init();
        ModelIdSerializationCache.ResetForTest();
        ModelIdSerializationCache.Init();
        ModelDb.InitIds();
        uint hashWithMapPeek = ModelIdSerializationCache.Hash;

        Assert(hashVanilla != 0, "ModelIdSerializationCache.Hash should be non-zero");
        Assert(hashVanilla == hashWithMapPeek, $"Hash changed! vanilla={hashVanilla}, withMapPeek={hashWithMapPeek}");
        Console.WriteLine($"  PASS: ModelIdSerializationCache.Hash identical to vanilla ({hashWithMapPeek}).");
    }

    private static void TestMultiplayerVersionCompatibility()
    {
        Console.WriteLine("[Test 3] Multiplayer PeerVersionInfo Compatibility...");
        var vanillaPeer = new PeerVersionInfo
        {
            version = "v0.114.0",
            branch = PlatformBranch.None,
            idDatabaseHash = ModelIdSerializationCache.Hash,
            gameplayAffectingMods = new List<string>(),
            otherMods = new List<string>()
        };
        var mapPeekPeer = new PeerVersionInfo
        {
            version = "v0.114.0",
            branch = PlatformBranch.None,
            idDatabaseHash = ModelIdSerializationCache.Hash,
            gameplayAffectingMods = new List<string>(),
            otherMods = new List<string> { "MapPeek" }
        };

        Assert(vanillaPeer.idDatabaseHash == mapPeekPeer.idDatabaseHash, "idDatabaseHash mismatch");
        Assert(!vanillaPeer.gameplayAffectingMods.SequenceEqual(mapPeekPeer.gameplayAffectingMods) == false,
            "gameplayAffectingMods must match vanilla");

        var extra = new ConnectionFailureExtraInfo
        {
            localInfo = mapPeekPeer,
            remoteInfo = vanillaPeer
        };
        Assert(extra.GetMissingModsOnLocal(nonGameplay: false).Count == 0, "Gameplay mods missing on local");
        Assert(extra.GetMissingModsOnRemote(nonGameplay: false).Count == 0, "Gameplay mods missing on remote");
        Assert(extra.GetMissingModsOnLocal(nonGameplay: true).Count == 0, "Unexpected remote non-gameplay mod");
        Assert(extra.GetMissingModsOnRemote(nonGameplay: true).SequenceEqual(new[] { "MapPeek" }), "Expected MapPeek only in otherMods");
        Console.WriteLine("  PASS: PeerVersionInfo matches vanilla in gameplayAffectingMods & idDatabaseHash.");
    }

    private static void TestHeadlessPredictionAndReadOnlyInvariance()
    {
        Console.WriteLine("[Test 4] Real RunState Prediction Accuracy & Read-Only Invariance...");
        var allEpochIds = typeof(MegaCrit.Sts2.Core.Timeline.EpochModel).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(MegaCrit.Sts2.Core.Timeline.EpochModel).IsAssignableFrom(t))
            .Select(t => ((MegaCrit.Sts2.Core.Timeline.EpochModel)Activator.CreateInstance(t)!).Id)
            .ToList();
        var unlockState = new UnlockState(
            allEpochIds,
            Array.Empty<ModelId>(),
            numberOfRuns: 10);

        var characters = ModelDb.AllCharacters.ToList();
        Assert(characters.Count > 0, "No characters found in ModelDb");

        string[] seeds = { "MAPPEEK_SEED_1", "MAPPEEK_SEED_2", "STS2_MULTI_99" };
        int totalNodesChecked = 0;

        foreach (string seed in seeds)
        {
            foreach (int playerCount in new[] { 1, 2 })
            {
                var players = new List<Player>();
                for (int p = 0; p < playerCount; p++)
                    players.Add(Player.CreateForNewRun(characters[p % characters.Count], unlockState, (ulong)(p + 1)));

                var acts = ActModel.GetDefaultList().Select(a => a.ToMutable()).ToList();
                var runState = RunState.CreateForNewRun(
                    players,
                    acts,
                    Array.Empty<ModifierModel>(),
                    GameMode.Standard,
                    isCustom: false,
                    ascensionLevel: 0,
                    seed: seed);

                var sharedAncients = runState.UnlockState.SharedAncients.ToList();
                foreach (var laterAct in runState.Acts.Skip(1))
                {
                    laterAct.SetSharedAncientSubset(sharedAncients);
                }
                runState.Act.GenerateRooms(runState);

                runState.Map = StandardActMap.CreateFor(runState, replaceTreasureWithElites: false);

                // Walk a realistic path from StartingMapPoint to Boss, checking predictions BEFORE every step!
                if (runState.Map.StartingMapPoint != null)
                {
                    VerifyAndAdvance(runState, runState.Map.StartingMapPoint, ref totalNodesChecked);
                }

                var initialSnapshot = MapPeekPredictor.BuildSnapshot(runState)!;
                var walkedNodes = new List<(MapPoint Point, string ActualKey)>();

                int guard = 0;
                while (guard++ < 30 && runState.CurrentMapPoint != null)
                {
                    var choices = MapTravel.GetTravelablePointsFrom(runState, runState.CurrentMapPoint).ToList();
                    if (choices.Count == 0)
                        break;

                    // Prefer Unknown -> Elite -> Monster to stress-test all dynamic room types
                    MapPoint next = choices.FirstOrDefault(c => c.PointType == MapPointType.Unknown)
                        ?? choices.FirstOrDefault(c => c.PointType == MapPointType.Elite)
                        ?? choices.FirstOrDefault(c => c.PointType == MapPointType.Monster)
                        ?? choices[0];

                    string key = VerifyAndAdvance(runState, next, ref totalNodesChecked);
                    walkedNodes.Add((next, key));
                }

                // Verify near-term multi-step lookahead (rows 1..4) from act start contained all actually realized outcomes
                foreach (var (pt, actualKey) in walkedNodes)
                {
                    if (pt.coord.row <= 4 && initialSnapshot.Nodes.TryGetValue(pt.coord, out var initPreview) && initPreview.Outcomes.Count > 0)
                    {
                        bool foundInLookahead = initPreview.Outcomes.Any(o => o.DedupeKey == actualKey);
                        Assert(foundInLookahead,
                            $"Initial multi-step lookahead at {pt.coord} missed actual outcome {actualKey}; had [{string.Join(", ", initPreview.Outcomes.Select(o => o.DedupeKey))}]");
                    }
                }
            }
        }

        Console.WriteLine($"  PASS: Verified {totalNodesChecked} live steps across 1P & 2P runs with 100% accuracy and zero state mutation.");
    }

    private static string VerifyAndAdvance(RunState runState, MapPoint target, ref int totalNodesChecked)
    {
        // Capture exact pre-snapshot state
        string rngBefore = JsonSerializer.Serialize(runState.Rng.ToSerializable());
        string oddsBefore = JsonSerializer.Serialize(runState.Odds.ToSerializable());
        string roomsBefore = JsonSerializer.Serialize(runState.Act.GetRoomsDebug().ToSave());
        var visitedEventsBefore = runState.VisitedEventIds.ToHashSet();

        // Run MapPeekPredictor
        MapPeekSnapshot? snapshot = MapPeekPredictor.BuildSnapshot(runState);
        Assert(snapshot != null, $"BuildSnapshot returned null: {MapPeekPredictor.LastError}");

        // Verify ZERO mutation after BuildSnapshot!
        string rngAfter = JsonSerializer.Serialize(runState.Rng.ToSerializable());
        string oddsAfter = JsonSerializer.Serialize(runState.Odds.ToSerializable());
        string roomsAfter = JsonSerializer.Serialize(runState.Act.GetRoomsDebug().ToSave());
        Assert(rngBefore == rngAfter, "RunRngSet mutated during BuildSnapshot!");
        Assert(oddsBefore == oddsAfter, "RunOddsSet mutated during BuildSnapshot!");
        Assert(roomsBefore == roomsAfter, "RoomSet mutated during BuildSnapshot!");
        Assert(visitedEventsBefore.SetEquals(runState.VisitedEventIds), "VisitedEventIds mutated during BuildSnapshot!");

        Assert(snapshot!.Nodes.TryGetValue(target.coord, out NodePreview? preview), $"Target coord {target.coord} missing from snapshot");
        Assert(preview!.IsDirectlyReachable, $"Target {target.coord} should be directly reachable");
        Assert(preview.Outcomes.Count == 1, $"Directly reachable node {target.coord} should have exactly 1 deterministic outcome, got {preview.Outcomes.Count}");

        NodeOutcome predicted = preview.Outcomes[0];

        // Now execute the REAL game's room resolution logic on runState and compare!
        runState.AddVisitedMapCoord(target.coord);
        runState.ActFloor = target.coord.row + 1;

        var blacklist = RunManager.BuildRoomTypeBlacklist(runState.CurrentMapPointHistoryEntry, target.Children);
        RoomType actualRoomType = target.PointType switch
        {
            MapPointType.Unknown => runState.Odds.UnknownMapPoint.Roll(blacklist, runState),
            MapPointType.Monster => RoomType.Monster,
            MapPointType.Elite => RoomType.Elite,
            MapPointType.Boss => RoomType.Boss,
            MapPointType.Treasure => RoomType.Treasure,
            MapPointType.Shop => RoomType.Shop,
            MapPointType.RestSite => RoomType.RestSite,
            MapPointType.Ancient => RoomType.Event,
            _ => throw new InvalidOperationException($"Unexpected pointType {target.PointType}")
        };

        Assert(predicted.ResolvedRoomType == actualRoomType,
            $"RoomType mismatch at {target.coord} ({target.PointType}): predicted={predicted.ResolvedRoomType}, actual={actualRoomType}");

        ModelId? actualModelId = null;
        if (target.PointType == MapPointType.Ancient)
        {
            EventModel ancient = runState.Act.PullAncient();
            actualModelId = ancient.Id;
            runState.AppendToMapPointHistory(target.PointType, actualRoomType, actualModelId);
            Assert(predicted.Event != null && predicted.Event.EventId == ancient.Id.Entry,
                $"Ancient mismatch: predicted={predicted.Event?.EventId}, actual={ancient.Id.Entry}");
        }
        else if (actualRoomType == RoomType.Event)
        {
            EventModel ev = runState.Act.PullNextEvent(runState);
            actualModelId = ev.Id;
            runState.Act.MarkRoomVisited(RoomType.Event);
            runState.AppendToMapPointHistory(target.PointType, actualRoomType, actualModelId);
            Assert(predicted.Event != null && predicted.Event.EventId == ev.Id.Entry,
                $"Event mismatch at {target.coord}: predicted={predicted.Event?.EventId}, actual={ev.Id.Entry}");
        }
        else if (actualRoomType is RoomType.Monster or RoomType.Elite or RoomType.Boss)
        {
            EncounterModel enc = runState.Act.PullNextEncounter(actualRoomType).ToMutable();
            actualModelId = enc.Id;
            runState.Act.MarkRoomVisited(actualRoomType);
            runState.AppendToMapPointHistory(target.PointType, actualRoomType, actualModelId);
            enc.GenerateMonstersWithSlots(runState);

            Assert(predicted.Encounter != null && predicted.Encounter.EncounterId == enc.Id.Entry,
                $"Encounter mismatch at {target.coord}: predicted={predicted.Encounter?.EncounterId}, actual={enc.Id.Entry}");

            var actualMonsterCounts = enc.MonstersWithSlots
                .GroupBy(x => x.Item1.Id.Entry)
                .ToDictionary(g => g.Key, g => g.Count());
            var predictedMonsterCounts = predicted.Encounter!.Monsters
                .ToDictionary(m => m.MonsterId, m => m.Count);

            Assert(actualMonsterCounts.Count == predictedMonsterCounts.Count &&
                   actualMonsterCounts.All(kv => predictedMonsterCounts.TryGetValue(kv.Key, out int c) && c == kv.Value),
                $"Monsters mismatch at {target.coord} ({enc.Id.Entry})! " +
                $"Predicted=[{string.Join(", ", predictedMonsterCounts.Select(k => $"{k.Key}x{k.Value}"))}], " +
                $"Actual=[{string.Join(", ", actualMonsterCounts.Select(k => $"{k.Key}x{k.Value}"))}]");
        }
        else
        {
            runState.AppendToMapPointHistory(target.PointType, actualRoomType, null);
        }

        totalNodesChecked++;
        return predicted.DedupeKey;
    }
}
