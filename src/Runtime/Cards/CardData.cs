using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace RevealStarMap.Runtime.Cards;

internal enum CardFinish { Plain, Etched, Holo, Gilded, Frost, Molten, Tidal, Aurora, Golden, Shadow, Misprint }

internal sealed class CardGeyser
{
    internal string Prefab = string.Empty;
    internal string Name = string.Empty;
    internal int X, Y, Count = 1;
    internal float? GramsPerSecond;
}

// Everything a card states about one asteroid, read from the game. Tiers and hidden variants
// depend only on the seed and the world, so the same seed always prints the same card.
internal sealed class CardData
{
    private static readonly HashSet<string> Metals = new HashSet<string>
        { "molten_copper", "molten_iron", "molten_gold", "molten_aluminum", "molten_cobalt", "molten_tungsten", "molten_niobium" };

    internal int WorldId;
    internal Vector2I Size, Offset;
    internal bool Classified;
    internal string Kind = string.Empty, More = string.Empty;
    internal string Name = string.Empty, Description = string.Empty, Seed = string.Empty, SetCode = string.Empty, Colony = string.Empty;
    internal List<CardGeyser> Geysers = new List<CardGeyser>();
    private string tier = "Common";
    internal List<(ProcGen.SubWorld.ZoneType Zone, float Share)> Biomes = new List<(ProcGen.SubWorld.ZoneType, float)>();
    internal int Cycle, Index, SetSize, HiddenRank = 1;
    internal bool Start, Revealed;
    internal uint Hash;

    internal IEnumerable<string> Kinds => Geysers.Select(g => g.Prefab.Replace("GeyserGeneric_", ""));

    internal static uint HashOf(string seed, string world)
    {
        using var sha = SHA256.Create();
        byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(seed + "|" + world));
        return (uint)(h[0] << 24 | h[1] << 16 | h[2] << 8 | h[3]);
    }

    internal static string SetCodeOf(string seed)
    {
        Match m = Regex.Match(seed, "^[A-Z]+-([A-Z0-9]+-[A-Z])");
        return m.Success ? m.Groups[1].Value : seed.Split('-').FirstOrDefault() ?? seed;
    }

    internal string Tier => tier;

    private string FullTier()
    {
        var kinds = new HashSet<string>(Kinds);
        int metal = kinds.Count(Metals.Contains);
        if (Start || metal >= 3) return "Ultra";
        if (metal > 0 || kinds.Count >= 5) return "Rare";
        if (kinds.Count >= 2 || Geysers.Sum(g => g.Count) >= 3) return "Uncommon";
        return "Common";
    }

    internal CardFinish Finish => FinishOf(Hash, Tier, Biomes.Count > 0 ? Biomes[0] : default);

    internal static CardFinish FinishOf(uint h, string tier, (ProcGen.SubWorld.ZoneType Zone, float Share) lead)
    {
        if (h % 100 == 2) return CardFinish.Misprint;
        if (h % 64 == 3) return CardFinish.Golden;
        if (h % 48 == 5) return CardFinish.Shadow;
        if (h % 16 == 0) return CardFinish.Aurora;
        if (tier == "Ultra") return CardFinish.Gilded;
        if (tier == "Rare") return CardFinish.Holo;
        if (lead.Share >= 0.6f)
        {
            if (lead.Zone == ProcGen.SubWorld.ZoneType.FrozenWastes || lead.Zone == ProcGen.SubWorld.ZoneType.IceCaves) return CardFinish.Frost;
            if (lead.Zone == ProcGen.SubWorld.ZoneType.MagmaCore) return CardFinish.Molten;
            if (lead.Zone == ProcGen.SubWorld.ZoneType.Ocean) return CardFinish.Tidal;
        }
        return tier == "Uncommon" ? CardFinish.Etched : CardFinish.Plain;
    }

    internal static bool IsHidden(CardFinish f) => f >= CardFinish.Aurora;

    internal int Serial => (int)(Hash % 9999) + 1;

    // A single card needs the cluster order and hidden ranks, not every world's terrain.
    internal static List<CardData> ReadCluster(bool revealed, int? selectedId)
    {
        var worlds = GridRevealRuntime.Asteroids();
        string seed = CustomGameSettings.Instance?.GetSettingsCoordinate() ?? string.Empty;
        var cards = new List<CardData>();
        int rank = 0;
        for (int i = 0; i < worlds.Count; i++)
        {
            var world = worlds[i];
            // The game serializes the generated asteroid name separately from
            // the editable proper name. Keep existing prints for ordinary worlds.
            string? generated = world.GetComponent<AsteroidGridEntity>()?.Name;
            uint hash = Identity(seed, generated, world.id);
            // Secret finishes take precedence over tier and biome.
            if (IsHidden(FinishOf(hash, "Common", default))) rank++;
            if (selectedId.HasValue && world.id != selectedId.Value) continue;
            cards.Add(Read(world, world.GetProperName(), hash, i + 1, rank));
            if (selectedId.HasValue) break;
        }
        if (selectedId.HasValue && cards.Count == 0)
        {
            var interior = ClusterManager.Instance.GetWorld(selectedId.Value);
            if (interior != null && interior.IsModuleInterior)
            {
                string name = interior.GetProperName();
                cards.Add(Read(interior, name, Identity(seed, null, interior.id), 0, 0));
            }
        }
        ReadGeysers(cards, revealed);
        return cards;

        CardData Read(WorldContainer world, string name, uint hash, int index, int hiddenRank)
        {
            var traits = world.WorldTraitIds;
            return new CardData
            {
                WorldId = world.id, Size = world.WorldSize, Offset = world.WorldOffset,
                Name = name, Seed = seed, Hash = hash, SetCode = SetCodeOf(seed),
                Colony = SaveGame.Instance?.BaseName ?? string.Empty, Cycle = GameClock.Instance.GetCycle() + 1,
                Index = index, HiddenRank = hiddenRank, SetSize = worlds.Count, Start = world.IsStartWorld, Revealed = revealed,
                Description = string.IsNullOrWhiteSpace(world.worldDescription) ? string.Empty :
                    Regex.Replace(Strings.Get(world.worldDescription).String.Split(new[] { "\n\n" }, StringSplitOptions.None)[0], "<[^>]+>", "").Trim(),
                Kind = world.IsStartWorld ? RevealText.Get("card.start") : traits == null || traits.Count == 0
                    ? RevealText.Get("card.asteroid")
                    : string.Join(", ", traits.Take(2).Select(t => Strings.Get(ProcGen.SettingsCache.GetCachedWorldTrait(t, false)?.name ?? t).String)),
                Classified = traits?.Any(t => t.IndexOf("Satellite", StringComparison.OrdinalIgnoreCase) >= 0) == true,
                Biomes = ReadBiomes(world)
            };
        }
    }

    internal static uint Identity(string seed, string? generated, int id) =>
        HashOf(seed, string.IsNullOrWhiteSpace(generated)
            ? "world:" + id.ToString(System.Globalization.CultureInfo.InvariantCulture) : generated!);

    private static void ReadGeysers(List<CardData> cards, bool revealed)
    {
        var byWorld = cards.ToDictionary(c => c.WorldId);
        var seen = new HashSet<int>();
        foreach (Geyser g in UnityEngine.Object.FindObjectsByType<Geyser>(FindObjectsSortMode.None))
        {
            int cell = Grid.PosToCell(g);
            if (!Grid.IsValidCell(cell) || !byWorld.TryGetValue(Grid.WorldIdx[cell], out var card) || !seen.Add(cell)) continue;
            Vector2I xy = Grid.CellToXY(cell);
            var prefab = g.GetComponent<KPrefabID>();
            if (prefab == null) continue;
            card.Geysers.Add(new CardGeyser { Prefab = prefab.PrefabTag.Name, Name = g.GetProperName(), X = xy.x, Y = xy.y,
                GramsPerSecond = g.GetComponent<Studyable>()?.Studied == true ? g.configuration?.GetAverageEmission() * 1000f : null });
        }
        var spawner = UnityEngine.Object.FindAnyObjectByType<WorldGenSpawner>();
        if (spawner != null)
            foreach (var spawn in spawner.GetSpawnables())
            {
                if (spawn.isSpawned || spawn.spawnInfo?.id == null || !spawn.spawnInfo.id.StartsWith("Geyser", StringComparison.Ordinal)) continue;
                int cell = spawn.cell;
                if (!Grid.IsValidCell(cell) || !byWorld.TryGetValue(Grid.WorldIdx[cell], out var card) || !seen.Add(cell)) continue;
                Vector2I xy = Grid.CellToXY(cell);
                string id = spawn.spawnInfo.id;
                card.Geysers.Add(new CardGeyser { Prefab = id, Name = id, X = xy.x, Y = xy.y });
            }
        foreach (CardData card in cards)
        {
            // Rarity belongs to the full card. Hidden pins and tiles stay behind real terrain fog.
            card.tier = card.FullTier();
            if (!revealed) card.Geysers.RemoveAll(g => Grid.Visible[Grid.XYToCell(g.X, g.Y)] == 0);
            card.Geysers = card.Geysers.OrderBy(g => g.GramsPerSecond == null)
                .ThenBy(g => g.Prefab == "GeyserGeneric").ThenBy(g => g.Name, StringComparer.Ordinal)
                .ThenBy(g => g.Y).ThenBy(g => g.X).ToList();
            int extra = card.Geysers.Select(g => g.Prefab).Distinct().Count() - 6;
            if (extra > 0) card.More = RevealText.Format("card.more", extra);
        }
    }

    private static List<(ProcGen.SubWorld.ZoneType, float)> ReadBiomes(WorldContainer world)
    {
        var counts = new Dictionary<ProcGen.SubWorld.ZoneType, int>();
        var zones = global::World.Instance.zoneRenderData;
        int total = 0;
        Vector2I o = world.WorldOffset, s = world.WorldSize;
        for (int y = o.y; y < o.y + s.y; y += 2)
            for (int x = o.x; x < o.x + s.x; x += 2)
            {
                var z = zones.GetSubWorldZoneType(Grid.XYToCell(x, y));
                if (z == ProcGen.SubWorld.ZoneType.Space) continue;
                counts[z] = counts.TryGetValue(z, out int c) ? c + 1 : 1;
                total++;
            }
        return counts.OrderByDescending(kv => kv.Value).Select(kv => (kv.Key, kv.Value / (float)Math.Max(1, total))).ToList();
    }

    // One tile per kind with its count, as the card's moves.
    internal List<CardGeyser> Tiles()
    {
        var tiles = new List<CardGeyser>();
        foreach (CardGeyser g in Geysers)
        {
            CardGeyser? same = tiles.FirstOrDefault(t => t.Prefab == g.Prefab);
            if (same != null)
            {
                same.Count++;
                // An aggregate rate is meaningful only when every geyser in the tile is studied.
                same.GramsPerSecond += g.GramsPerSecond;
                continue;
            }
            tiles.Add(new CardGeyser { Prefab = g.Prefab, Name = g.Name, X = g.X, Y = g.Y, GramsPerSecond = g.GramsPerSecond });
        }
        return tiles;
    }
}
