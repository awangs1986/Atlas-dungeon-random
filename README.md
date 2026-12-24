# Atlas Dungeon Random — Procedural Dungeon Generator for Games

<p align="center"><strong>Diablo I-inspired dungeons, generated from a seed.</strong><br>一套面向游戏开发的暗黑破坏神 1 风格程序化地牢生成算法。</p>

[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)
[![C%23 12](https://img.shields.io/badge/C%23-12-512BD4)](AtlasDungeon.cs)
[![.NET 8](https://img.shields.io/badge/.NET-8-512BD4)](https://dotnet.microsoft.com/download/dotnet/8.0)
[![Dependencies: standard library](https://img.shields.io/badge/dependencies-standard%20library-blue)](AtlasDungeon.cs)

[English](#english) · [简体中文](#中文) · [Single-file C# source](AtlasDungeon.cs) · [English guide](Atlas-Random-Dungeon.md) · [中文指南](Atlas-Random-Dungeon.zh.md)

## English

**Atlas Dungeon Random** is a lightweight, open-source **procedural dungeon generation (PCG) algorithm** for action RPGs, roguelikes, roguelites, dungeon crawlers and tile-based games. It creates reproducible, room-based dungeon floors with actual floor geometry, doors, winding corridors, loops, side chambers, relative heights, canals and interior obstacles.

Inspired by the spatial design of **Diablo I**, it uses an independent generation algorithm and contains no original Diablo code or game assets. It is a standalone C# 12 / .NET 8 implementation with no third-party runtime dependencies. Reuse it as a single source file, or study its documented algorithm and port it to your own game engine.

**Design the dungeon, not just the room graph.**

Instead of connecting abstract room centers and leaving corridor placement to the game, Atlas selects door locations on real room boundaries, attempts valid corridor geometry and only then adds a connection to the room graph. It also checks traversability with interior structures in place. The game remains responsible for rendering, world-space collision, spawn placement and final in-game navigation validation.

### What you can build

| Use case | How Atlas helps |
| --- | --- |
| Diablo-inspired ARPG / dungeon crawler | Generate interconnected room layouts with distinct architectural styles and branching exploration. |
| Roguelike / roguelite | Use seeds and parameters to regenerate repeatable dungeon floors with configurable paths and loops. |
| 2D tilemap or pixel-art game | Paint the integer-grid room parts and corridor legs into your tilemap. |
| 3D dungeon / isometric game | Convert the layout, doorway positions, height data and obstacle footprints into game geometry and place your own assets. |
| Godot, Unity or a custom engine | Use the engine-independent algorithm as a reference or integrate the C# source where the target supports its language and runtime requirements. Engine-specific adapters are not included. |
| AI-assisted game development | Give a coding agent the single-file source, example, parameter constraints and algorithm guide instead of rebuilding a dungeon generator from scratch. |

### Key features

- **Deterministic seeded generation:** the same generator version, seed, parameters and module order reproduce the same layout.
- **Five dungeon layout families:** axial halls, dense chambers, cloisters, broken ruins and mirrored temples.
- **Configurable exploration:** control map size, room count, corridor width and independent graph loops.
- **Geometry-aware generation:** irregular room footprints, doors on real wall boundaries and collision-checked corridor placement.
- **Interior modules:** ten special room patterns, optional side chambers, structures and interior portals.
- **2D and 3D-ready layout data:** integer-grid geometry, room connectivity, door positions, relative height and obstacle footprints; you supply the renderer and assets.
- **One C# file:** no external package dependencies beyond .NET.
- **MIT licensed:** usable in commercial, closed-source and open-source games subject to the license notice requirements.

### How it works

```mermaid
flowchart TD
    A[Seed and floor parameters] --> B[Choose layout family]
    B --> C[Growth or partition and room footprints]
    C --> D[Select doors and validate corridor geometry]
    D --> E[Connect rooms and add graph loops]
    E --> F[Assign room modules and side chambers]
    F --> G[Grid traversability checks and optional portal]
    G --> H[Layout data for your 2D or 3D game]
```

See the [algorithm guide](Atlas-Random-Dungeon.md#algorithm) for SplitMix64 random streams, layout strategies, room carving, door selection, graph construction and fallback behavior. Compact fallback layouts may not preserve every visual characteristic of the requested style.

### Quick start

Install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). From the repository root, run the example in PowerShell (the environment variable changes apply to the current terminal and its child processes):

```powershell
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = "0"
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = "0"
dotnet run --project example/Example.csproj
```

The [console example](example/Program.cs) uses seed `42` to generate a 96×96 mirrored temple with 14 rooms, 15 connections and 2 independent graph loops. It prints an ASCII map and the list of special rooms.

| Symbol | Meaning |
| --- | --- |
| `.` | Room floor |
| `+` | Corridor |
| `~` | Water basin |
| `#` | Interior solid such as a pillar, platform or partition |
| `=` | Interior portal opening |
| Blank | Uncarved area |

### Integrate into your game

Copy [AtlasDungeon.cs](AtlasDungeon.cs) into a compatible C# project and retain its MIT license notice. Use the following example to generate and paint the floor footprint:

```csharp
using Atlas.Dungeons;

var request = new FloorRequest(
    Seed: 42, Size: 96, Rooms: 14, Loops: 2, CorridorWidth: 3);

var dungeon = SpatialModules.Plan(request, FloorLayout.Auto);
var plan = dungeon.Plan;
var carving = plan.Carving!;

foreach (var room in carving.Rooms)
    foreach (var rect in room.Parts)
        PaintFloor(rect.X, rect.Y, rect.Width, rect.Height);

foreach (var passage in carving.Passages)
    foreach (var rect in passage.Legs)
        PaintFloor(rect.X, rect.Y, rect.Width, rect.Height);
```

Implement `PaintFloor` in your game to fill the rectangle's cells. Use `Solids` in `dungeon.Modules` to distinguish basins, bookshelves, pillars and partitions. The console example also demonstrates the optional `WithPortal` step; invoke it before reading `Plan` if you need an interior portal.

**Paint only the actual `Parts` and `Legs`.** Filling the bounding rectangles would erase courtyards and irregular corners or create unintended shortcuts around corridor bends. After adding colliders for furniture and door pillars, validate reachability using the actual character radius.

### Choose the exploration style

| Desired experience | Layout | Suggested configuration |
| --- | --- | --- |
| Advance deeper along a main route | `Axis` | Use fewer loops to emphasize the main axis. |
| Dense exploration and short branches | `Warren` | Increase room count and keep some loops. |
| Explore around an open central area | `Cloister` | Connect wings with loops. |
| Irregular boundaries and side branches | `Ruins` | Compare seeds for dead ends and irregular rooms. |
| Symmetrical temple wings | `Mirror` | Try an even room count to observe the base symmetry. Later modules may be asymmetric. |

| Parameter | Supported range |
| --- | --- |
| Seed | Signed 32-bit integer |
| Map size | 96–256 cells per side |
| Rooms | 8–20 |
| Corridor width | 3–5 cells |
| Independent loops | 0 through `FloorPlanner.MaxLoops(request.Rooms)` |
| Layout selection | `Auto` (seed-driven) or an explicit layout family |

### Source and documentation

- [AtlasDungeon.cs](AtlasDungeon.cs) — complete single-file dungeon generation implementation.
- [example/Program.cs](example/Program.cs) — console generation and ASCII map example.
- [Atlas-Random-Dungeon.md](Atlas-Random-Dungeon.md) — complete English algorithm and integration guide, with parameter tables, door and corridor rules, ten special room patterns, entrance/exit suggestions, and cross-language random number rules. It also embeds the source and example.
- [Atlas-Random-Dungeon.zh.md](Atlas-Random-Dungeon.zh.md) — the complete guide in Simplified Chinese.

The project generates **layout data**, not a complete playable game or editor plugin. Validate any integration and navigation requirements on your chosen runtime. It is an independent project, not affiliated with the Diablo franchise.

### License

Source and documentation are released under the [MIT License](LICENSE). You may use, modify, distribute, sublicense and sell the software, including integration into proprietary or commercial games without releasing your own game source. Preserve the copyright and MIT license notice when distributing copies or substantial portions of this software.

---

## 中文

**Atlas Dungeon Random 是一个开源的、可复用的程序化地牢生成（Procedural Dungeon Generation）算法，适用于 ARPG、Roguelike、Roguelite、地牢探索游戏、二维瓦片地图及三维地牢。**

- **暗黑破坏神 1 风格：** 五种布局、复杂房间轮廓、真实门位、折廊、环路、侧厅和特殊房间。
- **种子可复现、参数可配置：** 控制房间数量、尺寸、通道宽度、独立环路和布局风格。
- **先验证几何，再连接房间：** 不只是抽象的房间图，还输出可以铺地的真实轮廓，并检查通行网格。
- **单文件、零第三方依赖：** C# 12 / .NET 8，适合直接集成或参考移植到 Godot、Unity 和自研引擎；不包含专用引擎适配器。
- **MIT 许可：** 可用于商业游戏和闭源游戏。

**Diablo 1 风格的随机地牢生成算法，采用 MIT 许可证。** 欢迎将它用于任意游戏，包括商业游戏、闭源游戏和开源游戏。

输入一个种子，就能生成一层由房间、拱门、折廊、侧厅和水渠组成的地牢。你可以让玩家沿主轴深入墓室，也可以让他们绕过中庭，从另一条路回到入口。固定参数与种子后，同一版生成器可以复现相同布局。

生成器使用 C# 12 和 .NET 8，只依赖标准库。输出是整数格上的房间轮廓、连接关系、门位、高度和阻挡物，可用来画二维瓦片地图或搭建三维场景。Diablo 1 是风格参考，项目使用独立的布局算法，不包含原作代码或游戏素材。

## 先看一张地牢

安装 .NET 8 SDK，在仓库根目录用 PowerShell 运行示例。下面的环境设置只在当前终端及其子进程中生效。

```powershell
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = "0"
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = "0"
dotnet run --project example/Example.csproj
```

[控制台示例](example/Program.cs)使用种子 `42` 生成一座 96×96 格的镜像神殿，包含 14 间房、15 条连接和 2 个独立环路。它会打印地图和特殊房间列表。

| 字符 | 含义 |
|---|---|
| `.` | 房间地面 |
| `+` | 走廊 |
| `~` | 水池 |
| `#` | 柱、台、隔墙等实体 |
| `=` | 内室通口 |
| 空白 | 未挖区域 |

## 接入自己的游戏

复制 [AtlasDungeon.cs](AtlasDungeon.cs) 到项目中，保留文件开头的 MIT 声明。用下面的代码生成布局。

```csharp
using Atlas.Dungeons;

var request = new FloorRequest(
    Seed: 42, Size: 96, Rooms: 14, Loops: 2, CorridorWidth: 3);

var dungeon = SpatialModules.Plan(request, FloorLayout.Auto);
var plan = dungeon.Plan;
var carving = plan.Carving!;

foreach (var room in carving.Rooms)
    foreach (var rect in room.Parts)
        PaintFloor(rect.X, rect.Y, rect.Width, rect.Height);

foreach (var passage in carving.Passages)
    foreach (var rect in passage.Legs)
        PaintFloor(rect.X, rect.Y, rect.Width, rect.Height);
```

这里的 `PaintFloor` 由你的游戏实现，将矩形内的格子标成地面。用 `dungeon.Modules` 中的 `Solids` 区分水池、书架、柱子和隔墙。示例中的 `WithPortal` 是可选步骤，如果要添加内室，请在读取 `Plan` 之前调用。

**铺地时只画 `Parts` 和 `Legs`。** `Bounds` 是外包矩形，直接填满它会封掉内院、补齐房间缺角，或在走廊转弯处打通一条意外的捷径。加上家具和门柱碰撞后，请按实际角色半径检查可达性。

## 如何调节探索节奏

| 想要的体验 | 布局 | 建议 |
|---|---|---|
| 沿一条主路逐步深入 | `Axis` 主轴长廊 | 用较少环路突出主路 |
| 更多近距离岔路 | `Warren` 密集墓室 | 增加房间数量，保留几条回路 |
| 围绕中心空区探索 | `Cloister` 中庭回廊 | 用回路连接不同侧翼 |
| 探索不规则边缘与支路 | `Ruins` 破碎遗迹 | 换种子比较枝端和缺角房 |
| 两翼呼应的神殿 | `Mirror` 镜像神殿 | 选偶数房间观察基础对称结构 |

用 `Auto` 可让种子选择布局。地图边长可设为 96–256 格，房间数为 8–20，通道宽度为 3–5 格。环路数从 0 开始，上限由 `FloorPlanner.MaxLoops(request.Rooms)` 给出。

[完整中文使用指南与单文件源码](Atlas-Random-Dungeon.zh.md)包含参数表、门洞和走廊的生成方法、十种特殊房间、入口与出口选取建议，以及跨语言移植时的随机数规则。只下载这份 Markdown 也能拿到生成器和示例。

## 许可证

本项目的源码与文档按 [MIT License](LICENSE) 授权。你可以免费使用、修改、合并、分发、再授权和销售，也可以将它集成到任意游戏中，无需公开自己的游戏源码。

分发本软件的副本或实质性部分时，请保留版权声明和 MIT 许可声明。可以将完整的 `LICENSE` 放入游戏随附的第三方许可文件中。
