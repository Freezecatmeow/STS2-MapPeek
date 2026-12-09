# MapPeek ——《Slay the Spire 2》只读地图透视 Mod

- **当前版本**：`v1.0.0`（适配游戏 `v0.114.0`）
- **Steam 创意工坊**：[https://steamcommunity.com/sharedfiles/filedetails/?id=3853334275](https://steamcommunity.com/sharedfiles/filedetails/?id=3853334275)（`PublishedFileId: 3853334275`）
- **开源协议**：MIT License（详见 [LICENSE](LICENSE)）

`MapPeek` 是专为《Slay the Spire 2》（实测版本 `v0.114.0`）设计的**纯本地只读**地图透视 Mod。  
在尚未探索前方节点时，直接调用游戏自身的地图、事件队列与遭遇生成逻辑，实时推演并展示每个节点的**真实怪物组**与**问号节点的实际房间/事件内容**，同时严格保证**与未安装本 Mod 的原版玩家正常联机、零同步偏差**。

---

## 一、游戏 Mod 框架、加载方式与联机同步机制调研

基于 `data_sts2_windows_x86_64/sts2.dll`（`v0.114.0`）与 `release_info.json` 的实际分析结果如下：

1. **引擎与运行时**
   - 游戏基于 **MegaDot v4.5.1 (Godot 4.5.1 + .NET 9.0)** 构建，核心游戏逻辑位于 `data_sts2_windows_x86_64/sts2.dll`，内置 Harmony 2（`0Harmony.dll`）。
   - 游戏**原生自带官方 Mod 加载器** `MegaCrit.Sts2.Core.Modding.ModManager`，**不需要**额外安装 BepInEx、MelonLoader 等第三方注入框架，也不依赖 `BaseLib` 或 `RitsuLib`。

2. **Mod 发现与加载流程**
   - `ModManager.Initialize` 会自动扫描以下两个位置：
     - 游戏目录下的 `<游戏根目录>/mods/<Mod文件夹>/<ModId>.json`（或 `mod_manifest.json`）
     - Steam 创意工坊目录 `<SteamLibrary>/steamapps/workshop/content/2868840/<WorkshopId>/`
   - 清单文件（`ModManifest`）关键字段：`id`、`name`、`author`、`description`、`version`、`min_game_version`、`has_dll`、`has_pck`、`dependencies`、`affects_gameplay`。
   - 加载 DLL 后，`ModManager.CallModInitializer` 会查找带 `[ModInitializer("Initialize")]` 特性的类并调用其静态 `Initialize()` 方法。

3. **联机传输架构与同步机制**
   - **网络传输层**：同时内置 **Steamworks P2P**（`SteamHost` / `SteamClient`，通过 Steam 大厅配对与收发包）和 **ENet**（`ENetHost` / `ENetClient`）。
   - **握手校验机制**：连接建立时，`HandshakeManager` 交换双方 `PeerVersionInfo`：
     - `version`（游戏版本号）
     - `branch`（平台分支）
     - `idDatabaseHash`（`ModelIdSerializationCache.Hash`）
     - `gameplayAffectingMods`（`affects_gameplay == true` 的 Mod 列表）
     - `otherMods`（`affects_gameplay == false` 的 Mod 列表）
   - 在 `HandshakeManager.TryReadHandshakeMessage` 中，游戏**明确允许仅 `otherMods` 不一致的玩家相互联机**（仅在本地日志打印一条非玩法 Mod 差异提示），而 `gameplayAffectingMods` 或 `idDatabaseHash` 不一致才会被拒绝连接。
   - **对局内同步与校验**：
     - 开局同步统一的 `RunState` 随机种子（`RunRngSet`）和初始状态；
     - 选路与事件/战斗动作通过 `MapSelectionSynchronizer`、`ActionQueueSynchronizer`、`EventSynchronizer` 等同步；
     - 运行期 `ChecksumTracker` 会持续对战斗完整状态 `NetFullCombatState` 计算 `XxHash32` 校验和并互发 `ChecksumDataMessage`，一旦任何一方 RNG 次数、状态或模型发生偏差即会触发状态分歧（`StateDiverged`）。

---

## 二、核心实现：如何调用真实逻辑并保证只读、不干扰联机同步

### 1. 节点真实内容是如何读取的（非猜测、非写死表）
* **普通战斗 / 精英战斗 / Boss**：
  - 游戏在进入每幕时，已按种子将本幕遭遇队列生成在 `ActModel.GetRoomsDebug()` 返回的 `RoomSet`（`normalEncounters`、`eliteEncounters`、`Boss`、`SecondBoss`、`Ancient`）与已访问计数（`normalEncountersVisited` 等）中。
  - 进入战斗时，`EncounterModel.ToMutable().GenerateMonstersWithSlots(IRunState)` 会用确定性种子 `runState.Rng.Seed + (ulong)runState.TotalFloor + StringHelper.GetDeterministicHashCode(Id.Entry)` 生成该场战斗的具体怪物列表（不消耗 `RunRngSet`）。
  - 本 Mod 通过克隆的只读代理计算到达该节点时的精确 `TotalFloor`（`AppendToMapPointHistory` 在 `CombatRoom.StartCombat` 之前已使 `TotalFloor` 递增，即 `当前TotalFloor + 步数`），再在**临时克隆的可变遭遇实例** `canonical.CanonicalInstance.ToMutable()` 上调用 `GenerateMonstersWithSlots(proxy)` 获取真实怪物组成与数量。
* **问号节点（`MapPointType.Unknown`）**：
  - 房间类型判定调用游戏原生逻辑：
    1. `RunManager.BuildRoomTypeBlacklist(prevEntry, point.Children)`（例如上一层是商店，或所有后续子节点都是商店时屏蔽商店）；
    2. 在克隆后的 `UnknownMapPointOdds` 上调用游戏原生的 `Roll(blacklist, proxy)`（含首局教程保底规则、遗物/事件对概率的 `Hook.ModifyUnknownMapPointRoomTypes` 与 `Hook.ModifyOddsIncreaseForUnrolledRoomType`）；
    3. 若掷出 `RoomType.Event`：按 `RoomSet.EnsureNextEventIsValid` 完全一致的规则遍历 `events` 队列检查 `candidate.IsAllowed(proxy) && !visitedEvents.Contains(candidate.Id)`，并通过 `Hook.ModifyNextEvent(proxy, picked)` 得到最终事件，提取事件名称、事件类型（普通事件 / 战斗事件 / 特殊事件 / 先祖事件，联机模式附带共享或独立标记），若事件附带战斗（`CanonicalEncounter != null`）一并解析怪物组；
    4. 若掷出 `RoomType.Monster` / `RoomType.Elite`：从克隆队列指针消耗下一场普通战或精英战并解析怪物组；
    5. 若掷出 `RoomType.Shop` / `RoomType.Treasure`：直接标识为商店或宝箱。
* **多路径分支推演（全图 DAG 有界 DP）**：
  - 按层序从当前位置（或未选首节点时从 `StartingMapPoint`）向下游所有可达分支推演。
  - 由于不同路线消耗的战斗/`?` 次数不同，同一后续节点可能存在多条前置路径；`MapPeekPredictor` 会在每个节点去重保存不同入站状态（每节点上限 `24` 个去重状态）并汇总所有去重结果。

### 2. 如何严格保证只读、绝不干扰联机同步
1. **清单与模型零侵入**：
   - `MapPeek.json` 声明 `"affects_gameplay": false`，联机握手时归入 `otherMods`。
   - 程序集内**不定义任何 `AbstractModel` 子类**，因此 `ModelIdSerializationCache.Hash` 与纯原版客户端逐比特一致。
2. **RNG / Odds / RoomSet 全部深度克隆后再推演**：
   - 使用 `new Rng(runState.Rng.UnknownMapPoint.ToSerializable())` 克隆随机数发生器；
   - 使用 `RunOddsSet.FromSerializable(runState.Odds.ToSerializable(), clonedRng)` 克隆问号房概率状态；
   - 仅读取 `act.GetRoomsDebug().events / normalEncounters / eliteEncounters / Boss / SecondBoss / Ancient` 与游标值，在局部值类型 `SimState` 中推进索引，**绝不修改真实 `RoomSet`、真实 `RunRngSet` 或真实 `RunOddsSet`**。
3. **只读代理 `PreviewRunStateProxy`**：
   - 实现 `IRunState` 仅覆写推演所需的 `TotalFloor`、`ActFloor`、`VisitedEventIds`（以及首局时的只读 `MapPointHistory` 扩展），`AddCard`、`RemoveCard`、`AppendToMapPointHistory` 等写接口全部实现为空操作，防止任何外部 Hook 误改真实 `RunState`。
4. **零网络/动作钩子**：
   - Harmony 补丁仅挂载在纯本地 UI 类 `NMapPoint.OnFocus` 与 `NMapScreen`（`SetMap`、`Open`、`RecalculateTravelability`、`Close`、`CleanUp`、`_Input`），所有补丁均为 Postfix 且带异常捕获兜底，不拦截、不修改任何 `GameAction`、`INetGameService` 消息或战斗状态。

---

## 三、目录结构与交付文件说明

```text
Slay the Spire 2/
├── mods/MapPeek/                        # 游戏直接加载的运行目录（已自动部署）
│   ├── MapPeek.dll
│   └── MapPeek.json
└── MapPeekMod/
    ├── README.md                        # 本说明文档
    ├── src/MapPeek/
    │   ├── MapPeek.csproj               # .NET 9 项目文件（构建时自动部署到 mods/MapPeek/）
    │   ├── MapPeek.json                 # Mod 清单（affects_gameplay: false）
    │   ├── ModEntry.cs                  # [ModInitializer] 入口与 Harmony 初始化
    │   ├── Core/
    │   │   ├── MapPeekModels.cs         # 预览结果数据结构
    │   │   ├── PreviewRunStateProxy.cs  # 只读 IRunState 代理
    │   │   └── MapPeekPredictor.cs      # 核心推演引擎（DAG DP + 队列预览）
    │   ├── UI/
    │   │   ├── HoverTipBuilder.cs       # 原生样式 HoverTip 构建器
    │   │   └── MapOverlayManager.cs     # 节点胶囊标签 + 左上角 HUD + 本幕队列面板
    │   └── Patches/
    │       └── MapScreenPatches.cs      # NMapPoint / NMapScreen 纯 UI Postfix 补丁
    └── tests/MapPeek.Tests/
        ├── MapPeek.Tests.csproj         # 自动化验证测试工程
        └── Program.cs                   # 清单、哈希、联机握手、真实 RunState 预测与只读不变性测试
```

---

## 四、安装说明

### 依赖说明
* **Mod 加载框架**：无需安装任何第三方 Mod 加载器（游戏本体已内置官方 `ModManager`）。
* **运行环境**：与《Slay the Spire 2》游戏本体一致（Windows x64 + .NET 9 运行时，游戏目录已随附）。
* **源码编译环境**（仅自行修改/重新编译时需要）：[.NET 9.0 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)。

### 安装步骤
1. **Steam 创意工坊一键订阅（推荐）**：
   - 打开工坊页面 [MapPeek (3853334275)](https://steamcommunity.com/sharedfiles/filedetails/?id=3853334275) 点击 **订阅**，等待 Steam 下载完成后启动游戏即可。
2. **手动部署预编译版**：
   - 将发布包或编译生成的 `MapPeek/` 文件夹（内含 `MapPeek.dll` 与 `MapPeek.json`）复制到《Slay the Spire 2》安装目录的 `mods/` 文件夹下。
3. **从源码编译并部署**：
   ```powershell
   dotnet build src/MapPeek/MapPeek.csproj -c Release -p:Sts2GameDir="<你的游戏安装目录>"
   ```
   （若游戏安装在默认路径 `d:\steam1\steamapps\common\Slay the Spire 2`，可省略 `-p:Sts2GameDir`。构建成功后 `DeployToMods` 目标会自动将 `MapPeek.dll` 与 `MapPeek.json` 复制到 `<Sts2GameDir>/mods/MapPeek/`。）
4. **游戏内启用**：
   - 启动《Slay the Spire 2》，在主菜单打开 **Mods（模组）** 界面，确认 **MapPeek 地图透视** 处于启用状态（若首次新增本地 Mod，按游戏提示确认启用即可）。

---

## 五、功能与使用说明

打开地图界面（`NMapScreen`）后，提供三种互不遮挡原有操作的查看方式：

### 1. 节点悬停详细悬浮窗（核心功能）
将鼠标悬停在地图上**任意未访问节点**（包括普通战、精英战、问号 `?`、Boss、先祖，无论当前步是否可直接到达，鼠标悬停均有效）：
* **普通战斗 / 精英战斗 / Boss 节点**：
  - 显示可达状态（`可直接前往（结果 100% 确定）` 或 `前方 N 步可达`）。
  - 显示**遭遇名称**（是否属于前期弱怪池）及**完整怪物组成与数量**（例如 `酸液史莱姆 × 2`）。
* **问号节点（`?`）**：
  - 直接给出该 `?` 节点实际将触发的**房间类型**（`事件` / `普通战斗` / `精英战斗` / `商店` / `宝箱`）。
  - 若实际是**事件**：显示**事件名称**、**事件类型**（`普通事件`、`战斗事件`、`特殊事件`、`先祖事件`；多人对局下同时标明 `共享` 或 `独立`）；若为战斗事件，同步列出附带战斗的怪物组成。
  - 若实际是**战斗**：直接显示遭遇名称与具体怪物组成。
* **多路径后续节点**：
  - 若距离当前位置 2 步以上且不同前置路线会导致结果变化，悬浮窗会按方案列出各去重结果及其触发条件（如“方案 1（第 2 个问号）” / “方案 2（本幕第 3 场普通战）”）。

### 2. 地图节点下方精简标签（不遮挡点击）
* 每个未探索且可达的战斗 / 精英 / `?` / Boss 节点下方会显示一个半透明小型胶囊标签（已设置 `MouseFilter = Ignore`，**绝不会遮挡地图节点的点击、拖拽与连线预览**）。
* 边框按类型自动着色：
  - **淡灰白**：普通战斗
  - **金红**：精英战斗
  - **玫红**：Boss
  - **天蓝**：`?` → 事件
  - **橙红 / 深红**：`?` → 触发普通战斗 / 精英战斗 / 战斗事件
  - **翠绿 / 明黄**：`?` → 商店 / 宝箱
  - **紫灰**：多路径存在多种可能（如 `2种可能` / `3种事件`）

### 3. 左上角控制栏与可折叠“本幕队列”面板（快捷键 `F8` / `F9`）
地图界面左上角（避开顶部状态栏与右侧图例）提供两个紧凑按钮：
* **`透视: 全图 [F8]`**：点击或按 **`F8`** 可在以下三种显示模式间切换：
  1. **全图**：显示所有未探索且可达节点的精简标签；
  2. **下一步**：仅显示当前可直接前往的下一层节点标签；
  3. **仅悬停**：关闭地图上的文字标签，仅在鼠标悬停节点时显示悬浮窗。
* **`本幕队列 [F9]`**：点击或按 **`F9`** 展开/收起可滚动面板，按顺序集中查看本幕的：
  - 本幕 Boss（含双 Boss 时的第二 Boss）与先祖；
  - 连续 6 个未知节点（`?`）的推演序列（房间类型 + 事件名/类型或遭遇怪物）；
  - 后续普通战斗队列（前 8 场）与精英战斗队列（前 5 场）的完整怪物组。

---

## 六、自测结果与联机兼容性验证说明

### 1. 自动化验证测试（`MapPeek.Tests`）
执行命令：
```powershell
dotnet run --project "d:\steam1\steamapps\common\Slay the Spire 2\MapPeekMod\tests\MapPeek.Tests\MapPeek.Tests.csproj" -c Release
```
真实运行结果（4/4 全部通过）：
* **`[Test 1]` 清单与零模型检查**：`MapPeek.json` 通过游戏 `ModManifest.ReadFromStream` 解析，`affects_gameplay == false`，`MapPeek.dll` 中 `AbstractModel` 子类数量为 `0`。
* **`[Test 2]` 序列化哈希一致性**：加载 `MapPeek` 前后，`ModelIdSerializationCache.Hash` 均严格等于原版值 `3397020519`。
* **`[Test 3]` 联机握手模拟验证**：构造启用 `MapPeek` 的本地端（`gameplayAffectingMods=[]`, `otherMods=["MapPeek"]`）与纯原版对端（`gameplayAffectingMods=[]`, `otherMods=[]`）的 `PeerVersionInfo`，`ConnectionFailureExtraInfo.GetMissingModsOnLocal(false)` 与 `GetMissingModsOnRemote(false)` 均为 `0`，握手放行。
* **`[Test 4]` 真实 `RunState` 预测准确性与严格只读验证**：
  - 使用游戏真实 `RunState.CreateForNewRun`、`ActModel.GenerateRooms` 与 `StandardActMap.CreateFor`，在单人与双人模式、多组随机种子下共推进并校验 **99 个真实地图步骤**（涵盖 `Ancient`、`Monster`、`Elite`、`Unknown`、`Boss`、`Shop`、`Treasure`、`RestSite`）。
  - 下一步直达节点及前 4 层近程多步前瞻的房间类型、事件 ID、遭遇 ID 与怪物组数量 **100% 匹配真实运行结果**。
  - 每次调用 `MapPeekPredictor.BuildSnapshot` 前后，对 `RunRngSet`（含 `counter` 与 `state0..state3`）、`RunOddsSet`、`RoomSet` 及 `VisitedEventIds` 做 JSON 序列化逐字比对，结果**零变更**。

### 2. 实机启动加载验证（`SlayTheSpire2.exe`）
在启用 Steam 运行环境（`SteamAppId=2868840`）后启动 `SlayTheSpire2.exe`，检查 `C:\Users\11913\AppData\Roaming\SlayTheSpire2\logs\godot.log`：
* 游戏正常识别 `mods\MapPeek\MapPeek.json` 并加载 `mods\MapPeek\MapPeek.dll`；
* 输出 `[INFO] [MapPeek] Initialized successfully (read-only UI mode, affects_gameplay=false).` 与 `[INFO] Finished mod initialization for 'MapPeek 地图透视' (MapPeek).`；
* `ModelIdSerializationCache initialized. Categories: 21 Entries: 1864 Epochs: 66 Properties: 53 Hash: 3397020519`；
* 全程无任何 `[ERROR]` 或异常堆栈。

### 3. 实机单机与双机联机复测建议
* **单机界面交互自测**（进入实际对局后验证）：
  1. 新建一局或载入对局，按 `M` 或点击顶部地图图标打开地图；
  2. 确认未探索的普通战、精英战与 `?` 节点下方出现对应颜色胶囊标签，且点击节点进入房间不被标签遮挡；
  3. 鼠标悬停未访问的普通战、精英战与 `?` 节点，核对悬浮窗中的怪物组 / 事件名称与实际进入房间后完全一致；
  4. 按 `F8` 验证标签模式切换，按 `F9` 验证本幕队列面板展开与滚动。
* **联机兼容性复测方法**（验证“一方装 Mod、另一方纯原版”场景）：
  1. **房主装 MapPeek + 客机纯原版**（及反向：**房主纯原版 + 客机装 MapPeek**）：通过 Steam 好友邀请建立多人房间；
  2. 确认双方可正常进入选人界面并开启同一局游戏（不会被握手拒绝）；
  3. 任选相同固定种子（或对比地图中每个节点的遭遇/事件），由双方共同推进数个战斗与 `?` 节点，观察战斗中 `ChecksumTracker` 无任何不同步报错或掉线重连提示，且客机/房主原版玩家的地图、怪物、事件选项与战利品体验与未安装任何 Mod 时完全一致。
