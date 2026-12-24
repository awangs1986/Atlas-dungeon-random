// SPDX-License-Identifier: MIT
using System;
using System.Linq;
using Atlas.Dungeons;

var request = new FloorRequest(Seed: 42, Size: 96, Rooms: 14, Loops: 2, CorridorWidth: 3);
var result = SpatialModules.Plan(request, FloorLayout.Auto);
result = SpatialModules.WithPortal(result, new IndoorRequest(IndoorVariant.Canal), tileSize: 128);

var plan = result.Plan;
var cuts = plan.Carving!;
Console.WriteLine($"{cuts.Layout} / {result.Distribution}  rooms={plan.Rooms.Count}  " +
                  $"links={plan.Links.Count}  loops={plan.Loops}  modules={result.Modules.Count}");
var map = new char[plan.Size, plan.Size]; // [x,y]
void Paint(TileRect rect, char mark)
{
    for (int y = rect.Y; y < rect.Bottom; y++)
        for (int x = rect.X; x < rect.Right; x++)
            map[x,y] = mark;
}
foreach (var cut in cuts.Rooms)
    foreach (var part in cut.Parts) Paint(part, '.');
foreach (var passage in cuts.Passages)
    foreach (var leg in passage.Legs) Paint(leg, '+');
foreach (var module in result.Modules)
{
    foreach (var s in module.Solids)
        Paint(s.Bounds, s.Kind == Structure.Basin ? '~' : '#');
    if (module.Portal is { } gate) Paint(gate.Opening, '=');
}
for (int y = 0; y < plan.Size; y++)
{
    for (int x = 0; x < plan.Size; x++)
        Console.Write(map[x,y] == '\0' ? ' ' : map[x,y]);
    Console.WriteLine();
}
foreach (var m in result.Modules.OrderBy(m => m.Room))
    Console.WriteLine($"room {m.Room:D2}  {m.Pattern}  portal={m.Portal?.Id ?? "-"}");
