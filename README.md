# Atlas Dungeon Random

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

[完整使用指南与单文件源码](Atlas-Random-Dungeon.md)包含参数表、门洞和走廊的生成方法、十种特殊房间、入口与出口选取建议，以及跨语言移植时的随机数规则。只下载这份 Markdown 也能拿到生成器和示例。

## 许可证

本项目的源码与文档按 [MIT License](LICENSE) 授权。你可以免费使用、修改、合并、分发、再授权和销售，也可以将它集成到任意游戏中，无需公开自己的游戏源码。

分发本软件的副本或实质性部分时，请保留版权声明和 MIT 许可声明。可以将完整的 `LICENSE` 放入游戏随附的第三方许可文件中。
