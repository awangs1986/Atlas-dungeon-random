// SPDX-License-Identifier: MIT
// Standalone design sketch: no dependency on Atlas runtime or Shattered Pixel Dungeon.
// Illustrates intent, graph validation and transactional floor content, NOT tile placement.
using System;
using System.Collections.Generic;
using System.Linq;

namespace Atlas.DesignSketch;

public enum CoreTopology { Ring, FigureEight }
public enum RoomRole { Combat, Entrance, Exit, Landmark, Shop, Special, Secret }
public enum Feature { Shrine, UpperShaft, LowerLanding }

public sealed record RoomIntent(int Id, RoomRole Role, int MaxDegree, Feature? Feature = null);
public readonly record struct LinkIntent(int A, int B, bool Hidden = false);
public sealed record TopologyRequest(int Seed, CoreTopology Topology, int CoreRooms, int TotalRooms);
public sealed record ContentState(int Depth, bool NeedsLanding, Feature? LastOptional)
{
    public static ContentState Start => new(1, false, null);
}
public sealed record ContentIntent(int Depth, Feature? Required, Feature? Optional);
public sealed record DungeonIntent(
    CoreTopology Topology, IReadOnlyList<RoomIntent> Rooms, IReadOnlyList<LinkIntent> Links,
    int Entrance, int Exit, int? Landmark, ContentIntent Content)
{
    public int CycleRank => Links.Count - Rooms.Count + 1; // valid for a connected graph
}

public static class Sketch
{
    // Example deterministic choice keyed by seed and purpose.
    // Production should reuse Atlas LayoutRandom with separate versioned streams.
    private static int Pick(int seed, int purpose, int count)
    {
        if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));
        unchecked
        {
            uint x = (uint)seed ^ ((uint)purpose * 0x9e3779b9u);
            x ^= x >> 16; x *= 0x7feb352du;
            x ^= x >> 15; x *= 0x846ca68bu;
            x ^= x >> 16;
            return (int)(x % (uint)count);
        }
    }

    // 3. Decide requested content from previous committed floors, before geometry.
    // UpperShaft/LowerLanding are abstract example tags; the game implements their mechanics.
    public static ContentIntent ProposeContent(ContentState state, int seed)
    {
        if (state.Depth < 1) throw new ArgumentOutOfRangeException(nameof(state));
        if (state.NeedsLanding) return new(state.Depth, Feature.LowerLanding, null);
        Feature[] candidates = [Feature.Shrine, Feature.UpperShaft];
        var eligible = candidates.Where(f => f != state.LastOptional).ToArray();
        return new(state.Depth, null, eligible[Pick(seed, state.Depth, eligible.Length)]);
    }

    // 1 & 2. Shape the critical route and assign roles BEFORE solving physical rooms.
    // Every returned edge is mandatory. Hidden is access metadata, not an optional edge.
    public static DungeonIntent Build(TopologyRequest request, ContentIntent content)
    {
        if (!Enum.IsDefined(request.Topology) || request.CoreRooms < 7 ||
            request.TotalRooms < request.CoreRooms + 3 || request.TotalRooms > 20)
            throw new ArgumentException("Need >=7 core rooms and >=3 branch rooms, total <=20.");
        if (content.Depth < 1 || (content.Required != null && content.Optional != null))
            throw new ArgumentException("Sketch has one special-room slot.");
        var rooms = Enumerable.Range(0, request.TotalRooms)
            .Select(i => new RoomIntent(i, RoomRole.Combat, 4)).ToArray();
        var links = new List<LinkIntent>();
        int entrance, exit;
        int? landmark = null;

        void Add(int a, int b, bool hidden = false) =>
            links.Add(new(Math.Min(a, b), Math.Max(a, b), hidden));
        void Cycle(IReadOnlyList<int> ids)
        {
            for (int i = 0; i < ids.Count; i++) Add(ids[i], ids[(i + 1) % ids.Count]);
        }
        void Role(int id, RoomRole role, int maxDegree, Feature? feature = null) =>
            rooms[id] = new(id, role, maxDegree, feature);

        if (request.Topology == CoreTopology.Ring)
        {
            Cycle(Enumerable.Range(0, request.CoreRooms).ToArray());
            entrance = 0;
            exit = request.CoreRooms / 2; // separated along both directions of the loop
        }
        else
        {
            // Two cycles share exactly one landmark. No extra edge bypasses it.
            int leftCount = (request.CoreRooms - 1) / 2;
            int rightCount = request.CoreRooms - 1 - leftCount;
            Cycle(new[] {0}.Concat(Enumerable.Range(1, leftCount)).ToArray());
            Cycle(new[] {0}.Concat(Enumerable.Range(leftCount + 1, rightCount)).ToArray());
            landmark = 0;
            entrance = (leftCount + 1) / 2;
            exit = leftCount + 1 + (rightCount - 1) / 2;
            Role(0, RoomRole.Landmark, 4);
        }
        Role(entrance, RoomRole.Entrance, 4);
        Role(exit, RoomRole.Exit, 2);

        // Reserve leaf roles. Shop is near the entrance; the secret is never a required path.
        int shop = request.CoreRooms, special = shop + 1, secret = shop + 2;
        Role(shop, RoomRole.Shop, 1);
        Role(special, RoomRole.Special, 1, content.Required ?? content.Optional);
        Role(secret, RoomRole.Secret, 1);
        Add(entrance, shop);
        for (int id = special; id < rooms.Length; id++)
        {
            var parents = Enumerable.Range(0, request.CoreRooms)
                .Where(i => i != exit && i != landmark &&
                    links.Count(e => e.A == i || e.B == i) < rooms[i].MaxDegree)
                .ToArray();
            if (parents.Length == 0) throw new InvalidOperationException("Branch capacity exhausted.");
            Add(parents[Pick(request.Seed, id, parents.Length)], id, id == secret);
        }
        var intent = new DungeonIntent(request.Topology, Array.AsReadOnly(rooms),
            links.AsReadOnly(), entrance, exit, landmark, content);
        ValidateGraph(intent);
        return intent;
    }

    private static HashSet<int> Reach(DungeonIntent intent, bool includeHidden, int? blocked = null)
    {
        var seen = new HashSet<int> { intent.Entrance };
        var work = new Queue<int>();
        work.Enqueue(intent.Entrance);
        while (work.TryDequeue(out int at))
        {
            foreach (var edge in intent.Links)
            {
                if (edge.Hidden && !includeHidden) continue;
                int other = edge.A == at ? edge.B : edge.B == at ? edge.A : -1;
                if (other >= 0 && other != blocked && seen.Add(other)) work.Enqueue(other);
            }
        }
        return seen;
    }

    // Logical validity only. Real doorway/obstacle/navigation checks are a later gate.
    public static void ValidateGraph(DungeonIntent intent)
    {
        var ids = intent.Rooms.Select(r => r.Id).ToHashSet();
        if (ids.Count != intent.Rooms.Count || !ids.Contains(intent.Entrance) ||
            !ids.Contains(intent.Exit) || intent.Entrance == intent.Exit)
            throw new InvalidOperationException("Invalid room identities.");
        if (intent.Links.Any(e => !ids.Contains(e.A) || !ids.Contains(e.B) || e.A == e.B) ||
            intent.Links.Select(e => (Math.Min(e.A,e.B),Math.Max(e.A,e.B))).Distinct().Count() != intent.Links.Count)
            throw new InvalidOperationException("Invalid or duplicate link.");
        if (intent.Links.Any(e => (e.A == intent.Entrance && e.B == intent.Exit) ||
            (e.B == intent.Entrance && e.A == intent.Exit)))
            throw new InvalidOperationException("Entrance cannot link directly to exit.");
        if (Reach(intent, true).Count != ids.Count)
            throw new InvalidOperationException("Disconnected graph.");
        if (intent.CycleRank != (intent.Topology == CoreTopology.Ring ? 1 : 2))
            throw new InvalidOperationException("Unexpected cycle count.");
        var visible = Reach(intent, false);
        foreach (var r in intent.Rooms)
        {
            int degree = intent.Links.Count(e => e.A == r.Id || e.B == r.Id);
            if (degree == 0 || degree > r.MaxDegree ||
                ((r.Role is RoomRole.Shop or RoomRole.Special or RoomRole.Secret) && degree != 1))
                throw new InvalidOperationException($"Room {r.Id} violates connection constraints.");
            if ((r.Role == RoomRole.Secret) == visible.Contains(r.Id))
                throw new InvalidOperationException($"Room {r.Id} violates public access rules.");
        }
        if (intent.Topology == CoreTopology.FigureEight &&
            (intent.Landmark is not int hub || !ids.Contains(hub) ||
             hub == intent.Entrance || hub == intent.Exit || Reach(intent, false, hub).Contains(intent.Exit)))
            throw new InvalidOperationException("The landmark must be on every public entry-to-exit route.");
    }

    // 3. Only the accepted floor advances campaign state.
    // For production replace bool with a validated geometry/content receipt linked to a plan hash.
    public static ContentState CommitContent(ContentState state, ContentIntent proposed,
        IReadOnlyCollection<Feature> placed, bool physicalValidationPassed)
    {
        if (!physicalValidationPassed || proposed.Depth != state.Depth ||
            proposed.Required != (state.NeedsLanding ? Feature.LowerLanding : (Feature?)null))
            throw new InvalidOperationException("Cannot advance unaccepted or stale content.");
        var expected = new[] { proposed.Required, proposed.Optional }
            .OfType<Feature>().ToHashSet();
        if (expected.Count != placed.Count || !expected.SetEquals(placed))
            throw new InvalidOperationException("Placed content does not match the plan.");
        return new(state.Depth + 1, proposed.Optional == Feature.UpperShaft,
            proposed.Optional ?? state.LastOptional);
    }
}

public static class Program
{
    public static void Main()
    {
        var state = ContentState.Start;
        var content = Sketch.ProposeContent(state, 42);
        var intent = Sketch.Build(new(42, CoreTopology.FigureEight, 9, 14), content);
        Console.WriteLine($"Rooms={intent.Rooms.Count}, links={intent.Links.Count}, cycles={intent.CycleRank}");
        foreach (var room in intent.Rooms)
            Console.WriteLine($"{room.Id}: {room.Role} {room.Feature}");
        foreach (var link in intent.Links)
            Console.WriteLine($"{link.A}-{link.B}{(link.Hidden ? " (hidden)" : "")}");

        // This is a negative control, not a pretend successful geometry validation.
        try
        {
            _ = Sketch.CommitContent(state, content, Array.Empty<Feature>(), false);
            throw new Exception("Unvalidated floor was incorrectly committed.");
        }
        catch (InvalidOperationException) { Console.WriteLine("Rejected unvalidated floor as expected."); }
        // Actual Atlas placement and grid verifier are deliberately not implemented in this sketch.
    }
}
