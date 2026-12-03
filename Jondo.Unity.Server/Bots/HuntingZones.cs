using System;
using System.Collections.Generic;
using System.Linq;
using Jondo.Unity.Server.Handlers;
using Jondo.Unity.Server.Managers;

namespace Jondo.Unity.Server.Bots
{
    /// <summary>A zone a bot hunts in: a subarea with several connected outdoor maps and monsters.</summary>
    internal sealed class HuntingZone
    {
        internal int SubAreaId { get; init; }
        internal int Level { get; init; }
        internal IReadOnlyList<long> Maps { get; init; } = Array.Empty<long>();
        internal int Groups { get; init; }
    }

    /// <summary>
    /// The world read as hunting zones, one per subarea: the maps outdoors, with monsters and
    /// floor to stand on, that are not a dungeon room and not an arena. A zone needs at least
    /// four maps so that a bot walks through it instead of circling one spot.
    /// </summary>
    /// <remarks>
    /// The level is the subarea's own (the one the client shows in the zaap list), which is the
    /// game's «zone level»; when the data leaves it at zero it is the median of the strongest
    /// monster of its groups. The catalogue is lazy because it reads the whole map table and the
    /// spawner, and nothing needs it until the first bot comes in.
    /// </remarks>
    internal static class HuntingZones
    {
        private static readonly Lazy<List<HuntingZone>> Catalogue = new(Build);

        internal static IReadOnlyList<HuntingZone> All => Catalogue.Value;

        /// <summary>The zone a map belongs to, or null when that subarea is not a hunting zone.</summary>
        internal static HuntingZone? Of(long mapId)
        {
            int subArea = MapManager.GetMapInfo(mapId)?.SubAreaId ?? 0;
            return subArea <= 0 ? null : All.FirstOrDefault(zone => zone.SubAreaId == subArea);
        }

        internal static HuntingZone? OfSubArea(int subAreaId)
            => subAreaId <= 0 ? null : All.FirstOrDefault(zone => zone.SubAreaId == subAreaId);

        /// <summary>
        /// A zone for a level, drawn among the ones within ten levels of it; if the world has
        /// none there, the window opens by ten until one appears. The current zone is avoided
        /// when another one is on offer.
        /// </summary>
        internal static HuntingZone? Pick(int level, Random dice, int avoidSubArea = -1)
        {
            var all = All;
            if (all.Count == 0) return null;
            for (int window = 10; window <= 60; window += 10)
            {
                var candidates = all.Where(zone => Math.Abs(zone.Level - level) <= window
                                                   && zone.SubAreaId != avoidSubArea
                                                   && !ZaapTravelHandler.ClosedToLevel(zone.SubAreaId, level)).ToList();
                if (candidates.Count == 0)
                    candidates = all.Where(zone => Math.Abs(zone.Level - level) <= window
                                                   && !ZaapTravelHandler.ClosedToLevel(zone.SubAreaId, level)).ToList();
                if (candidates.Count > 0)
                {
                    // The closest levels first: a level 1 bot belongs in a level 1 or 5 zone,
                    // not in the level 10 one that also falls inside the ten-level window.
                    int closest = candidates.Min(zone => Math.Abs(zone.Level - level));
                    var near = candidates.Where(zone => Math.Abs(zone.Level - level) <= closest + 5).ToList();
                    return near[dice.Next(near.Count)];
                }
            }
            var open = all.Where(zone => !ZaapTravelHandler.ClosedToLevel(zone.SubAreaId, level)).ToList();
            return open.Count > 0 ? open[dice.Next(open.Count)] : all[dice.Next(all.Count)];
        }

        private static List<HuntingZone> Build()
        {
            var maps = new Dictionary<int, List<long>>();
            var groups = new Dictionary<int, List<MobSpawnManager.PlacedGroupLevel>>();

            foreach (var map in MapManager.Maps.Values)
            {
                if (!map.Outdoor || map.SubAreaId <= 0) continue;
                if (MapManager.IsArena(map.MapId) || DungeonManager.IsRoom(map.MapId)) continue;
                if (MobSpawnManager.IsVetoed(map.MapId)) continue;

                var standing = MobSpawnManager.PlacedGroupLevels(map.MapId);
                if (standing.Count == 0) continue;

                if (!maps.TryGetValue(map.SubAreaId, out var list))
                {
                    list = new List<long>();
                    maps[map.SubAreaId] = list;
                    groups[map.SubAreaId] = new List<MobSpawnManager.PlacedGroupLevel>();
                }
                list.Add(map.MapId);
                groups[map.SubAreaId].AddRange(standing);
            }

            var zones = new List<HuntingZone>();
            foreach (var (subArea, mapIds) in maps)
            {
                // A single map is not a zone: the bot must be able to walk from one to another.
                if (mapIds.Count < 4) continue;
                var set = mapIds.ToHashSet();
                bool linked = mapIds.Any(map => SimulatedPlayer.WaysOut(map).Any(way => set.Contains(way.To)));
                if (!linked) continue;
                var standing = groups[subArea];
                if (standing.Count == 0) continue;

                int level = Interactives.LevelOfSubArea(subArea);
                if (level <= 0)
                {
                    var strongest = standing.Select(group => group.MaxLevel).OrderBy(level => level).ToList();
                    level = strongest[strongest.Count / 2];
                }
                if (level <= 0) continue;

                zones.Add(new HuntingZone
                {
                    SubAreaId = subArea,
                    Level = Math.Clamp(level, 1, 200),
                    Maps = mapIds,
                    Groups = standing.Count,
                });
            }

            Console.WriteLine($"[Bots] {zones.Count} hunting zone(s) read across {maps.Count} subarea(s).");
            return zones.OrderBy(zone => zone.Level).ThenBy(zone => zone.SubAreaId).ToList();
        }
    }
}
