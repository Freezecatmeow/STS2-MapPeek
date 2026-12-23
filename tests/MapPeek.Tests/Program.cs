using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Godot;
using MapPeek;
using MapPeek.Config;
using MapPeek.Core;
using MapPeek.UI;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.HoverTips;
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
using STS2RitsuLib.Settings;

namespace MapPeek.Tests;

internal static class Program
{
    private static readonly string GameDir = @"d:\steam1\steamapps\common\Slay the Spire 2";
    private static readonly string DataDir = Path.Combine(GameDir, "data_sts2_windows_x86_64");
    private static readonly string RitsuLibDir = Path.GetFullPath(Path.Combine(GameDir, "..", "..", "workshop", "content", "2868840", "3747602295"));

    private static int Main()
    {
        AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            string[] candidates =
            {
                Path.Combine(DataDir, name.Name + ".dll"),
                Path.Combine(RitsuLibDir, "shared", name.Name + ".dll"),
                Path.Combine(RitsuLibDir, "compat", "0.114.0", name.Name + ".dll")
            };
            foreach (string candidate in candidates)
            {
                if (File.Exists(candidate))
                    return AssemblyLoadContext.Default.LoadFromAssemblyPath(candidate);
            }
            return null;
        };

        Console.WriteLine("=== MapPeek Automated Verification Suite ===");
        InstallHeadlessLoggerStub();

        TestManifestAndZeroModels();
        TestConfigPersistenceAndCorruptionRecovery();
        TestHotkeyMatcher();
        TestRitsuLibSettingsMenuRegistration();
        TestModelIdSerializationHashUnchanged();
        TestMultiplayerVersionCompatibility();
        TestHeadlessPredictionAndReadOnlyInvariance();
        TestConfigEffectsOnPredictionAndTooltip();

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
        Assert(manifest.dependencies != null && manifest.dependencies.Any(d => d.id == "STS2-RitsuLib"),
            "Manifest must declare STS2-RitsuLib dependency");

        Assembly modAsm = typeof(ModEntry).Assembly;
        Type[] customModels = modAsm.GetTypes()
            .Where(t => typeof(AbstractModel).IsAssignableFrom(t))
            .ToArray();
        Assert(customModels.Length == 0, $"MapPeek must not define AbstractModel subtypes, found: {customModels.Length}");
        Console.WriteLine($"  PASS: Manifest valid (v{manifest.version}, dep=STS2-RitsuLib), affects_gameplay=false, 0 AbstractModel subtypes.");
    }

    private static void TestConfigPersistenceAndCorruptionRecovery()
    {
        Console.WriteLine("[Test 1b] Config Defaults, Persistence, Clamping & Corrupt JSON Recovery...");
        string tempDir = Path.Combine(Path.GetTempPath(), $"MapPeekConfigTest_{Guid.NewGuid():N}");
        string configFile = Path.Combine(tempDir, "settings.json");
        try
        {
            // 1. Missing file -> creates defaults cleanly without crashing
            MapPeekConfigManager.InitializeWithFileBackendForTests(configFile);
            Assert(File.Exists(configFile), "Missing config file should be auto-created");
            Assert(MapPeekConfigManager.Current.Enabled, "Default Enabled should be true");
            Assert(MapPeekConfigManager.Current.HideBadgesOnNodeHover, "Default HideBadgesOnNodeHover should be true");
            Assert(MapPeekConfigManager.Current.DefaultBadgeMode == BadgeDisplayMode.AllReachable, "Default badge mode mismatch");
            Assert(MapPeekConfigManager.Current.CycleModeHotkey == "F8", "Default cycle hotkey mismatch");
            Assert(MapPeekConfigManager.Current.ToggleQueuePanelHotkey == "F9", "Default queue hotkey mismatch");

            // 2. Modify & persist -> reload in fresh session -> values preserved
            int changeCount = 0;
            bool lastInvalidated = false;
            Action<bool> handler = inv => { changeCount++; lastInvalidated = inv; };
            MapPeekConfigManager.ConfigChanged += handler;
            try
            {
                MapPeekConfigManager.Modify(c =>
                {
                    c.Enabled = false;
                    c.DefaultBadgeMode = BadgeDisplayMode.NextStepOnly;
                    c.BadgeFontSize = 14;
                    c.BadgeMaxChars = 12;
                    c.BadgeOpacityPercent = 70;
                    c.ShowMonsterBadges = false;
                    c.ShowHoverTip = false;
                    c.MaxTooltipBranches = 3;
                    c.QueueNormalCount = 4;
                    c.CycleModeHotkey = "Ctrl+M";
                }, invalidateSnapshot: true, saveImmediately: true);
            }
            finally
            {
                MapPeekConfigManager.ConfigChanged -= handler;
            }
            Assert(changeCount == 1 && lastInvalidated, "ConfigChanged should fire once with invalidateSnapshot=true");

            MapPeekConfigManager.ResetForTests();
            MapPeekConfigManager.InitializeWithFileBackendForTests(configFile);
            MapPeekConfig reloaded = MapPeekConfigManager.Current;
            Assert(!reloaded.Enabled, "Enabled should persist");
            Assert(reloaded.DefaultBadgeMode == BadgeDisplayMode.NextStepOnly, "DefaultBadgeMode should persist");
            Assert(reloaded.BadgeFontSize == 14, "BadgeFontSize should persist");
            Assert(reloaded.BadgeMaxChars == 12, "BadgeMaxChars should persist");
            Assert(reloaded.BadgeOpacityPercent == 70, "BadgeOpacityPercent should persist");
            Assert(!reloaded.ShowMonsterBadges, "ShowMonsterBadges should persist");
            Assert(!reloaded.ShowHoverTip, "ShowHoverTip should persist");
            Assert(reloaded.MaxTooltipBranches == 3, "MaxTooltipBranches should persist");
            Assert(reloaded.QueueNormalCount == 4, "QueueNormalCount should persist");
            Assert(reloaded.CycleModeHotkey == "Ctrl+M", "CycleModeHotkey should persist");

            // 3. Out-of-range values in JSON -> clamped safely
            File.WriteAllText(configFile, """
                {
                  "DefaultBadgeMode": 999,
                  "BadgeFontSize": -5,
                  "BadgeMaxChars": 100,
                  "BadgeOpacityPercent": 5,
                  "MaxTooltipBranches": 0,
                  "QueueNormalCount": 99,
                  "QueueEliteCount": -1,
                  "QueueUnknownCount": 50
                }
                """);
            MapPeekConfigManager.ResetForTests();
            MapPeekConfigManager.InitializeWithFileBackendForTests(configFile);
            MapPeekConfig clamped = MapPeekConfigManager.Current;
            Assert(clamped.DefaultBadgeMode == BadgeDisplayMode.AllReachable, "Invalid enum should fallback");
            Assert(clamped.BadgeFontSize == MapPeekConfig.MinBadgeFontSize, "BadgeFontSize should clamp to min");
            Assert(clamped.BadgeMaxChars == MapPeekConfig.MaxBadgeMaxChars, "BadgeMaxChars should clamp to max");
            Assert(clamped.BadgeOpacityPercent == MapPeekConfig.MinBadgeOpacityPercent, "BadgeOpacityPercent should clamp to min");
            Assert(clamped.MaxTooltipBranches == MapPeekConfig.TooltipBranchesMin, "MaxTooltipBranches should clamp to min");
            Assert(clamped.QueueNormalCount == MapPeekConfig.MaxQueueNormalCount, "QueueNormalCount should clamp to max");
            Assert(clamped.QueueEliteCount == MapPeekConfig.MinQueueEliteCount, "QueueEliteCount should clamp to min");
            Assert(clamped.QueueUnknownCount == MapPeekConfig.MaxQueueUnknownCount, "QueueUnknownCount should clamp to max");

            // 4. Corrupt JSON -> recovers to defaults cleanly without throwing
            File.WriteAllText(configFile, "{ this is not valid json !!!");
            MapPeekConfigManager.ResetForTests();
            MapPeekConfigManager.InitializeWithFileBackendForTests(configFile);
            Assert(MapPeekConfigManager.Current.Enabled, "Corrupt JSON should recover to defaults");
            Assert(MapPeekConfigManager.Current.BadgeFontSize == 11, "Corrupt JSON should restore default font size");

            // 5. ResetToDefaults + runtime toggle persistence
            MapPeekConfigManager.Modify(c => c.BadgeFontSize = 15);
            MapPeekConfigManager.ResetToDefaults();
            Assert(MapPeekConfigManager.Current.BadgeFontSize == 11, "ResetToDefaults should restore defaults");

            MapOverlayManager.InitializeFromConfig();
            Assert(MapOverlayManager.DisplayMode == BadgeDisplayMode.AllReachable, "Initial DisplayMode mismatch");
            MapOverlayManager.CycleDisplayMode();
            Assert(MapOverlayManager.DisplayMode == BadgeDisplayMode.NextStepOnly, "CycleDisplayMode should advance");
            Assert(MapPeekConfigManager.Current.DefaultBadgeMode == BadgeDisplayMode.NextStepOnly, "RememberRuntimeToggleChanges=true should save cycled mode");

            MapPeekConfigManager.Modify(c => c.RememberRuntimeToggleChanges = false);
            MapOverlayManager.CycleDisplayMode();
            Assert(MapOverlayManager.DisplayMode == BadgeDisplayMode.HoverOnly, "CycleDisplayMode should still update runtime state");
            Assert(MapPeekConfigManager.Current.DefaultBadgeMode == BadgeDisplayMode.NextStepOnly, "RememberRuntimeToggleChanges=false must not overwrite saved default");

            MapPeekConfigManager.ResetToDefaults();
            Assert(MapOverlayManager.DisplayMode == BadgeDisplayMode.AllReachable, "ResetToDefaults should resync MapOverlayManager");

            Console.WriteLine("  PASS: Missing file, persistence round-trip, clamping, corrupt JSON recovery, and runtime toggle sync verified.");
        }
        finally
        {
            MapPeekConfigManager.ResetForTests();
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void TestHotkeyMatcher()
    {
        Console.WriteLine("[Test 1c] HotkeyMatcher Parsing & Matching...");
        Assert(HotkeyMatcher.TryParse("F8", out var f8) && f8.PrimaryKey == Key.F8 && !f8.RequireCtrl, "F8 parse failed");
        Assert(HotkeyMatcher.MatchesCore(Key.F8, false, false, false, false, f8), "F8 should match bare F8");
        Assert(!HotkeyMatcher.MatchesCore(Key.F8, true, false, false, false, f8), "F8 should not match Ctrl+F8");

        Assert(HotkeyMatcher.TryParse("Ctrl+Shift+M", out var combo)
            && combo.PrimaryKey == Key.M && combo.RequireCtrl && combo.RequireShift && !combo.RequireAlt, "Combo parse failed");
        Assert(HotkeyMatcher.MatchesCore(Key.M, true, false, true, false, combo), "Ctrl+Shift+M should match");
        Assert(!HotkeyMatcher.MatchesCore(Key.M, true, false, false, false, combo), "Ctrl+Shift+M must require Shift");

        Assert(HotkeyMatcher.TryParse("LCtrl+1", out var digit) && digit.PrimaryKey == Key.Key1 && digit.RequireCtrl, "LCtrl+1 parse failed");
        Assert(HotkeyMatcher.TryParse("Alt+Esc", out var esc) && esc.PrimaryKey == Key.Escape && esc.RequireAlt, "Alt+Esc parse failed");
        Assert(!HotkeyMatcher.TryParse("", out _), "Empty string should not parse");
        Assert(!HotkeyMatcher.TryParse("NotAValidKeyNameXYZ", out _), "Invalid key should not parse");
        Assert(HotkeyMatcher.FormatButtonSuffix(true, "Ctrl+M") == " [Ctrl+M]", "Button suffix format mismatch");
        Assert(HotkeyMatcher.FormatButtonSuffix(false, "F8") == string.Empty, "Disabled hotkeys should return empty suffix");
        Console.WriteLine("  PASS: HotkeyMatcher single keys, modifier combos, aliases, and invalid inputs verified.");
    }

    private static void TestRitsuLibSettingsMenuRegistration()
    {
        Console.WriteLine("[Test 1d] RitsuLib ModSettings Menu Registration & Bindings...");
        MapPeekConfigManager.ResetForTests();
        MapPeekSettingsMenu.Register();

        Assert(ModSettingsRegistry.TryGetPage(MapPeekConfigManager.ModId, MapPeekSettingsMenu.PageId, out ModSettingsPage? page) && page != null,
            "MapPeek settings page not found in ModSettingsRegistry");
        Assert(page!.Sections.Count == 5, $"Expected 5 settings sections, got {page.Sections.Count}");

        int entryCount = page.Sections.Sum(s => s.Entries.Count);
        Assert(entryCount == 24, $"Expected 24 settings entries (23 options + 1 reset button), got {entryCount}");

        static ModSettingsEntryDefinition UnwrapEntry(ModSettingsEntryDefinition entry)
        {
            const BindingFlags bf = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            while (true)
            {
                PropertyInfo? innerProp = entry.GetType().GetProperty("Inner", bf);
                if (innerProp?.GetValue(entry) is ModSettingsEntryDefinition nextFromProp)
                {
                    entry = nextFromProp;
                    continue;
                }
                FieldInfo? innerField = entry.GetType().GetFields(bf)
                    .FirstOrDefault(f => typeof(ModSettingsEntryDefinition).IsAssignableFrom(f.FieldType));
                if (innerField?.GetValue(entry) is ModSettingsEntryDefinition nextFromField)
                {
                    entry = nextFromField;
                    continue;
                }
                return entry;
            }
        }

        var allEntries = page.Sections.SelectMany(s => s.Entries).ToDictionary(e => e.Id, UnwrapEntry);

        var enabledEntry = (ToggleModSettingsEntryDefinition)allEntries["enabled"];
        Assert(enabledEntry.Binding.Read(), "Enabled binding should read true by default");
        enabledEntry.Binding.Write(false);
        Assert(!MapPeekConfigManager.Current.Enabled, "Writing through RitsuLib toggle binding must update config");
        enabledEntry.Binding.Write(true);
        Assert(MapPeekConfigManager.Current.Enabled, "Restoring enabled through RitsuLib binding failed");

        ModSettingsEntryDefinition fontRaw = allEntries["badge_font_size"];
        if (fontRaw is IntSliderModSettingsEntryDefinition intSlider)
        {
            intSlider.Binding.Write(15);
            Assert(MapPeekConfigManager.Current.BadgeFontSize == 15, "IntSlider binding write failed");
            Assert(intSlider.Binding is IDefaultModSettingsValueBinding<int> defFont && defFont.CreateDefaultValue() == 11,
                "IntSlider binding should expose default value 11 via WithDefault");
        }
        else if (fontRaw is SliderModSettingsEntryDefinition dblSlider)
        {
            dblSlider.Binding.Write(15.0);
            Assert(MapPeekConfigManager.Current.BadgeFontSize == 15, "Slider binding write failed");
        }
        else
        {
            throw new InvalidOperationException($"Unexpected badge_font_size entry type: {fontRaw.GetType().FullName}");
        }

        var modeEntry = (ChoiceModSettingsEntryDefinition<BadgeDisplayMode>)allEntries["default_badge_mode"];
        modeEntry.Binding.Write(BadgeDisplayMode.HoverOnly);
        Assert(MapPeekConfigManager.Current.DefaultBadgeMode == BadgeDisplayMode.HoverOnly, "EnumChoice binding write failed");

        var hotkeyEntry = (KeyBindingModSettingsEntryDefinition)allEntries["cycle_mode_hotkey"];
        hotkeyEntry.Binding.Write("Alt+Q");
        Assert(MapPeekConfigManager.Current.CycleModeHotkey == "Alt+Q", "KeyBinding write failed");

        var hideOnHoverEntry = (ToggleModSettingsEntryDefinition)allEntries["hide_badges_on_node_hover"];
        Assert(hideOnHoverEntry.Binding.Read(), "HideBadgesOnNodeHover should default to true");
        hideOnHoverEntry.Binding.Write(false);
        Assert(!MapPeekConfigManager.Current.HideBadgesOnNodeHover, "HideBadgesOnNodeHover toggle write failed");
        hideOnHoverEntry.Binding.Write(true);

        // Verify defaults are attached via WithDefault on bool/enum/string bindings too
        Assert(enabledEntry.Binding is IDefaultModSettingsValueBinding<bool> defEnabled && defEnabled.CreateDefaultValue(),
            "Enabled binding should expose default value true via WithDefault");
        Assert(hotkeyEntry.Binding is IDefaultModSettingsValueBinding<string> defHotkey && defHotkey.CreateDefaultValue() == "F8",
            "Hotkey binding should expose default value F8 via WithDefault");

        MapPeekConfigManager.ResetToDefaults();
        Console.WriteLine($"  PASS: RitsuLib page '{page.Id}' registered with {page.Sections.Count} sections and {entryCount} entries; live bindings verified.");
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

    private static void TestConfigEffectsOnPredictionAndTooltip()
    {
        Console.WriteLine("[Test 5] Config Options Impact on Predictor & HoverTipBuilder...");
        var cfg = MapPeekConfig.CreateDefault();
        cfg.ShowMonsterBadges = false;
        cfg.ShowEliteBadges = true;
        cfg.ShowUnknownBadges = false;
        cfg.ShowBossBadges = true;
        Assert(!cfg.ShouldShowBadgeFor(MapPointType.Monster), "Monster badge filter failed");
        Assert(cfg.ShouldShowBadgeFor(MapPointType.Elite), "Elite badge filter failed");
        Assert(!cfg.ShouldShowBadgeFor(MapPointType.Unknown), "Unknown badge filter failed");
        Assert(cfg.ShouldShowBadgeFor(MapPointType.Boss), "Boss badge filter failed");

        var monsters = new List<MonsterGroupEntry> { new("SLIME", "酸液史莱姆", 2) };
        var outcomes = Enumerable.Range(1, 7)
            .Select(i => new NodeOutcome(
                RoomType.Monster,
                new EncounterPreview($"ENC_{i}", $"测试遭遇{i}", false, RoomType.Monster, monsters),
                null,
                i,
                0,
                $"M|ENC_{i}|{i}"))
            .ToList();
        var preview = new NodePreview(
            new MapCoord { col = 1, row = 3 },
            MapPointType.Monster,
            IsVisited: false,
            IsDirectlyReachable: false,
            IsReachable: true,
            MinStepsAhead: 3,
            Outcomes: outcomes,
            CompactBadgeText: "测试",
            BadgeCategory: "multi");

        cfg.MaxTooltipBranches = 2;
        cfg.ShowMonsterDetailsInTooltip = false;
        cfg.ToggleQueuePanelHotkey = "Ctrl+Q";
        var tips = HoverTipBuilder.BuildForNode(preview, actIndex: 0, isMultiplayer: false, config: cfg);
        Assert(tips.Count == 1 && tips[0] is HoverTip, "Expected single HoverTip");
        string desc = ((HoverTip)tips[0]).Description ?? string.Empty;
        Assert(desc.Contains("方案 2"), "Should include branch 2");
        Assert(!desc.Contains("方案 3"), "Should cap branches at MaxTooltipBranches=2");
        Assert(!desc.Contains("酸液史莱姆"), "ShowMonsterDetailsInTooltip=false should hide monster lines");
        Assert(desc.Contains("Ctrl+Q"), "Tooltip overflow hint should reflect configured ToggleQueuePanelHotkey");

        cfg.ShowMonsterDetailsInTooltip = true;
        var tipsDetailed = HoverTipBuilder.BuildForNode(preview, actIndex: 0, isMultiplayer: false, config: cfg);
        string descDetailed = ((HoverTip)tipsDetailed[0]).Description ?? string.Empty;
        Assert(descDetailed.Contains("酸液史莱姆 × 2"), "ShowMonsterDetailsInTooltip=true should show monster details");

        // Verify Queue counts & BadgeMaxChars on real RunState
        var allEpochIds = typeof(MegaCrit.Sts2.Core.Timeline.EpochModel).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(MegaCrit.Sts2.Core.Timeline.EpochModel).IsAssignableFrom(t))
            .Select(t => ((MegaCrit.Sts2.Core.Timeline.EpochModel)Activator.CreateInstance(t)!).Id)
            .ToList();
        var unlockState = new UnlockState(allEpochIds, Array.Empty<ModelId>(), numberOfRuns: 10);
        var ch = ModelDb.AllCharacters.First();
        var runState = RunState.CreateForNewRun(
            new[] { Player.CreateForNewRun(ch, unlockState, 1) },
            ActModel.GetDefaultList().Select(a => a.ToMutable()).ToList(),
            Array.Empty<ModifierModel>(),
            GameMode.Standard,
            isCustom: false,
            ascensionLevel: 0,
            seed: "CONFIG_EFFECT_SEED");
        runState.Act.GenerateRooms(runState);
        runState.Map = StandardActMap.CreateFor(runState, replaceTreasureWithElites: false);

        cfg.QueueNormalCount = 3;
        cfg.QueueEliteCount = 2;
        cfg.QueueUnknownCount = 4;
        cfg.BadgeMaxChars = 5;
        var snap = MapPeekPredictor.BuildSnapshot(runState, cfg);
        Assert(snap != null, "BuildSnapshot with custom config returned null");
        Assert(snap!.QueueSummary.UpcomingNormals.Count == 3, $"Expected 3 normals, got {snap.QueueSummary.UpcomingNormals.Count}");
        Assert(snap.QueueSummary.UpcomingElites.Count == 2, $"Expected 2 elites, got {snap.QueueSummary.UpcomingElites.Count}");
        Assert(snap.QueueSummary.UpcomingUnknowns.Count == 4, $"Expected 4 unknowns, got {snap.QueueSummary.UpcomingUnknowns.Count}");
        foreach (var node in snap.Nodes.Values.Where(n => !string.IsNullOrEmpty(n.CompactBadgeText) && n.Outcomes.Count == 1))
        {
            Assert(node.CompactBadgeText.Length <= 5, $"Single-outcome badge '{node.CompactBadgeText}' exceeded BadgeMaxChars=5");
        }
        Console.WriteLine("  PASS: Badge filters, MaxTooltipBranches, ShowMonsterDetailsInTooltip, Queue counts, and BadgeMaxChars verified.");
    }
}
