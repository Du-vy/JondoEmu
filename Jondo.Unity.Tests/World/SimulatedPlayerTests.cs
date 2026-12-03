using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jondo.Unity.Launcher;
using Jondo.Unity.Server;
using Jondo.Unity.Server.Bots;
using Jondo.Unity.Server.Handlers;
using Jondo.Unity.Server.Managers;
using Jondo.Unity.World.Maps;
using Xunit;

namespace Jondo.Unity.Tests.World
{
    /// <summary>The simulated players' ways about the world, read off the same data the server moves players with.</summary>
    [Collection("MapManager")]
    public class SimulatedPlayerTests
    {
        private static void Maps()
        {
            if (MapManager.GetMapInfo(CharacterCreationHandler.StartingMap) == null) MapManager.Initialize();
            if (Interactives.AreaOfSubArea(MapManager.GetMapInfo(CharacterCreationHandler.StartingMap).SubAreaId) < 0)
                Interactives.Initialize();
        }

        [Fact]
        public void The_start_map_has_ways_out_into_the_bots_area()
        {
            // The walkable cells leave the borders out, so that no monster stands on one; a bot that
            // only walked those never reached a border and stayed on the zaap's map for good.
            Maps();
            var ways = SimulatedPlayer.WaysOut(CharacterCreationHandler.StartingMap);
            int home = SimulatedPlayer.HomeArea.Value;
            Assert.True(home >= 0);
            Assert.True(ways.Count(w => SimulatedPlayer.AreaOf(w.To) == home) >= 2,
                $"home area {home}; ways: " + string.Join(", ",
                    ways.Select(w => $"{w.To} (area {SimulatedPlayer.AreaOf(w.To)}, {w.Cells.Length} cells)")));
            Assert.All(ways, w => Assert.True(MapManager.IsNeighbour(CharacterCreationHandler.StartingMap, w.To)));
        }

        /// <summary>
        /// Every bot's name passes the character naming rule, and none is another's: JondoBot-001
        /// was refused at creation, and no bot entered the world (#203).
        /// </summary>
        [Fact]
        public void Every_bot_name_is_one_a_character_may_have_and_its_own()
        {
            var names = Enumerable.Range(1, SimulatedPlayers.Most).Select(SimulatedPlayers.NameOf).ToList();
            Assert.All(names, name => Assert.True(CharacterNames.IsValid(name), name));
            Assert.Equal(names.Count, names.Distinct().Count());
            Assert.Equal("Jondobot-Aa", SimulatedPlayers.NameOf(1));
            Assert.Equal("Jondobot-Hr", SimulatedPlayers.NameOf(200));
            // What an earlier version made them under, still theirs.
            Assert.Equal("JondoBot-001", SimulatedPlayers.LegacyNameOf(1));
        }

        /// <summary>
        /// Past the 676 two-letter names the classic system goes on with three letters; the
        /// random one draws names the client accepts and never says «Jondobot».
        /// </summary>
        [Fact]
        public void The_second_naming_system_draws_valid_names_and_the_classic_one_never_runs_out()
        {
            Assert.True(CharacterNames.IsValid(SimulatedPlayers.NameOf(677)));
            Assert.Equal("Jondobot-Aaa", SimulatedPlayers.NameOf(677));
            Assert.Equal(SimulatedPlayers.Most,
                         Enumerable.Range(1, SimulatedPlayers.Most).Select(SimulatedPlayers.NameOf).Distinct().Count());

            var dice = new Random(2026);
            var names = Enumerable.Range(0, 500).Select(_ => BotNameGenerator.Next(dice)).ToList();
            Assert.All(names, name =>
            {
                Assert.NotNull(name);
                Assert.True(CharacterNames.IsValid(name), name);
                Assert.False(name!.Contains("jondo", StringComparison.OrdinalIgnoreCase), name);
            });
            Assert.Equal(names.Count, names.Distinct().Count());
        }

        /// <summary>
        /// The zone catalogue is read off the real world: several connected outdoor maps per
        /// subarea, and a zone for every level band from one to two hundred.
        /// </summary>
        [Fact]
        public void Hunting_zones_have_several_maps_and_cover_every_level_band()
        {
            if (!File.Exists(Paths.WorldDb)) return;
            Maps();
            MobSpawnManager.InitializeAndSpawnAll();
            Interactives.Initialize();

            var zones = HuntingZones.All;
            Assert.True(zones.Count > 50, $"{zones.Count} zone(s)");
            Assert.All(zones, zone =>
            {
                Assert.True(zone.Maps.Count >= 4, $"zone {zone.SubAreaId}: {zone.Maps.Count} map(s)");
                Assert.InRange(zone.Level, 1, 200);
            });
            foreach (int level in new[] { 1, 20, 50, 100, 150, 200 })
            {
                var zone = HuntingZones.Pick(level, new Random(level));
                Assert.NotNull(zone);
                Assert.True(Math.Abs(zone!.Level - level) <= 60, $"level {level}: zone {zone.Level}");
            }
        }

        [Fact]
        public void Three_bots_of_five_swear_to_a_city_and_both_cities_get_some()
        {
            var sides = Enumerable.Range(0, 20).Select(SimulatedPlayer.SideOf).ToList();
            Assert.Equal(12, sides.Count(s => s != Alignments.Neutral));
            Assert.Equal(6, sides.Count(s => s == Alignments.Bonta));
            Assert.Equal(6, sides.Count(s => s == Alignments.Brakmar));
        }

        [Fact]
        public void The_war_ground_is_the_next_area_where_aggressions_are_allowed()
        {
            // Astrub allows none: the bots at war go next door, where most maps do.
            Maps();
            int home = SimulatedPlayer.HomeArea.Value;
            int war = SimulatedPlayer.WarGround.Value;
            Assert.NotEqual(home, war);
            var maps = MapManager.Maps.Values.Where(m => Interactives.AreaOfSubArea(m.SubAreaId) == war).ToList();
            Assert.True(maps.Count(m => Alignments.MapAllowsAggression(m.MapId)) * 2 > maps.Count);
            Assert.False(Alignments.MapAllowsAggression(CharacterCreationHandler.StartingMap));
        }

        [Fact]
        public void A_path_travels_as_its_corners_each_facing_its_way()
        {
            // Five steps one way and three another: the start, the turn and the end, as the client
            // sends a walk, with the facing above the cell's twelve bits.
            int start = 300;
            var path = new List<int> { start };
            int Step(int from, int dx, int dy)
            {
                var (x, y) = MapGeometry.CellToPoint(from);
                return MapGeometry.PointToCell(x + dx, y + dy);
            }
            for (int i = 0; i < 5; i++) path.Add(Step(path[^1], 1, 0));
            int bend = path[^1];
            for (int i = 0; i < 3; i++) path.Add(Step(path[^1], 0, 1));
            Assert.All(path, c => Assert.True(c >= 0));
            for (int i = 1; i < path.Count; i++) Assert.Contains(path[i], MapGeometry.GetNeighbors(path[i - 1]));

            var corners = SimulatedPlayer.Corners(path);
            Assert.Equal(new[] { start, bend, path[^1] }, corners.Select(c => (int)(c & 0xFFF)));
            Assert.All(corners, c => Assert.True((c >> 12) % 2 == 1, "a step is a diagonal of the screen: an odd facing"));
            Assert.NotEqual(corners[1] >> 12, corners[2] >> 12);
        }
    }
}
