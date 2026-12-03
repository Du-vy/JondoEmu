using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jondo.Unity.Server.Handlers;
using Jondo.Unity.Server.Managers;
using Jondo.Unity.Server.Network;

namespace Jondo.Unity.Server.Bots
{
    /// <summary>
    /// Where a bot hunts: every ten levels or so it leaves its zone for another one of its
    /// level, and it walks the maps of that zone rather than a single map.
    /// </summary>
    /// <remarks>
    /// The zone is a subarea (the client's «zone»), not an area: Astrub is an area of levels 1
    /// to 40, Amakna an area of levels 10 to 200. A level 150 bot must not stay in Astrub
    /// because the area is the one it was born in.
    /// </remarks>
    internal sealed partial class SimulatedPlayer
    {
        /// <summary>The subarea it hunts in; -1 while it has none (at war, or the catalogue empty).</summary>
        private int _huntingSubArea = -1;

        /// <summary>The level at which it looks for the next zone.</summary>
        private int _nextZoneLevel;

        /// <summary>The subarea a map belongs to, 0 when unknown.</summary>
        internal static int SubAreaOf(long map) => MapManager.GetMapInfo(map)?.SubAreaId ?? 0;

        /// <summary>Whether a map is in the zone the bot chose.</summary>
        private bool InHuntingZone(long map) => _huntingSubArea > 0 && SubAreaOf(map) == _huntingSubArea;

        /// <summary>
        /// Before entering the world: if the map it was left on is not a hunting zone of its
        /// level, it is put on one; the tutorial's closed room and Astrub at level 150 are the
        /// two cases that matter. A bot at war keeps the front it was given.
        /// </summary>
        private void PlaceInHuntingZone(int level, bool born)
        {
            if (_atWar)
            {
                // It keeps the front for now, but carries the zone it will go to when its level
                // asks for another one: a bot at war must not stop progressing for good.
                _huntingSubArea = HuntingZones.Pick(level, _dice)?.SubAreaId ?? -1;
                _nextZoneLevel = level + _dice.Next(8, 13);
                return;
            }

            long current = _characterId == 0 ? 0 : DatabaseManager.MapOfOffline(_characterId);
            var zone = HuntingZones.Of(current);
            bool fits = zone != null && Math.Abs(zone.Level - level) <= 10
                        && !ZaapTravelHandler.ClosedToLevel(zone.SubAreaId, level);
            if (!fits)
            {
                zone = HuntingZones.Pick(level, _dice);
                if (zone == null) return;
                long map = zone.Maps[_dice.Next(zone.Maps.Count)];
                var cells = MobSpawnManager.GetInnerWalkableCells(map);
                int cell = cells.Count > 0 ? cells[_dice.Next(cells.Count)] : TeleportHandler.MapCentre;
                DatabaseManager.SetPlaceOffline(_characterId, map, cell);
                SimulatedPlayers.Journal($"{_name} goes to hunting zone {zone.SubAreaId} (level {zone.Level}) " +
                                         $"for its level {level}{(born ? ", newly born" : "")}.");
            }

            _huntingSubArea = zone!.SubAreaId;
            _nextZoneLevel = level + _dice.Next(8, 13);
        }

        /// <summary>
        /// Every ten levels or so: another zone of its level, and the way to it. When no other
        /// zone is on offer it keeps the one it has and asks again ten levels later.
        /// </summary>
        private async Task<bool> RotateZoneAsync(GameSession session, CancellationToken stop)
        {
            // A bot at the front comes back to hunt when its level asks for a new zone: the war
            // is one of the things it does, not the only one it will ever do.
            if (_atWar)
            {
                _atWar = false;
                _range = HomeArea.Value;
            }

            int level = session.State.CharacterLevel;
            int old = _huntingSubArea;
            var zone = HuntingZones.Pick(level, _dice, old);
            _nextZoneLevel = level + _dice.Next(8, 13);
            if (zone == null || (zone.SubAreaId == old && HuntingZones.All.Count > 1)) return false;
            if (zone.SubAreaId == old) return true;

            _huntingSubArea = zone.SubAreaId;
            SimulatedPlayers.Journal($"{_name} changes hunting zone from {old} to {zone.SubAreaId} " +
                                     $"(level {zone.Level}) at level {level}.");
            if (await GoToAsync(session, map => SubAreaOf(map) == zone.SubAreaId, stop)) return true;

            // A route through the borders may not exist; a zaap into the zone usually does.
            long destination = zone.Maps[_dice.Next(zone.Maps.Count)];
            return await GoToAsync(session, map => map == destination, stop);
        }

        /// <summary>The way back to the zone after an errand in Astrub or a lost fight.</summary>
        private Task<bool> BackToHuntingZoneAsync(GameSession session, CancellationToken stop)
            => _huntingSubArea <= 0
                ? Task.FromResult(false)
                : GoToAsync(session, map => SubAreaOf(map) == _huntingSubArea, stop);
    }
}
