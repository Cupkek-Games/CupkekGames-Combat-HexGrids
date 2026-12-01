using System;
using System.Collections.Generic;
using CupkekGames.HexGrids;
using UnityEngine;

namespace CupkekGames.Combat.HexGrids
{
    /// <summary>
    /// The rules of a fight on hexes, by integer id and without Unity objects: one unit per
    /// tile; a unit follows its target one tile at a time (it reserves the next tile, takes
    /// <see cref="StepTicks"/> ticks to glide there, then picks the next) until the target is
    /// within its reach; holding, rooted or without a target it stays. Hazard tiles (thorns)
    /// are walked around and never stopped on while a safe tile serves; a unit standing on
    /// one steps off. Areas are tile patterns. Everything walks pieces in id order and paths
    /// break ties the same way, so the same calls give the same fight. A big unit stands on a
    /// tile and the rings around it (its footprint): it never moves, and distances to it are
    /// measured to its nearest tile.
    /// </summary>
    public sealed class HexCombatBoard
    {
        // A tile centre this close past a circle's radius (in tiles) still counts.
        private const float RadiusSlack = 1e-3f;

        private sealed class Piece
        {
            public int Id;
            public HexCoord Tile;
            public HexCoord To;
            public bool Stepping;
            public int Progress;
            public int Target = NoTarget;
            public int Reach = 1;
            public bool Holding;
            public bool Rooted;
            // The rings of tiles it covers around its own (0: one tile).
            public int Rings;
        }

        public const int NoTarget = -1;

        /// <summary>What <see cref="StepsToReach"/> answers when no free way gets there.</summary>
        public const int Unreachable = int.MaxValue;

        private readonly HexField _field;
        private readonly HexLayout _layout;
        private readonly HexOccupancy _occupancy = new HexOccupancy();
        private readonly HexPathfinder _pathfinder = new HexPathfinder();
        private readonly List<Piece> _pieces = new List<Piece>();
        private readonly Dictionary<int, Piece> _byId = new Dictionary<int, Piece>();
        private readonly List<HexCoord> _hexes = new List<HexCoord>();
        private readonly List<HexCoord> _path = new List<HexCoord>();
        private readonly HashSet<HexCoord> _hazards = new HashSet<HexCoord>();
        private readonly HashSet<HexCoord> _tileSet = new HashSet<HexCoord>();

        public HexCombatBoard(HexField field, HexLayout layout, int stepTicks)
        {
            if (stepTicks < 1) throw new ArgumentOutOfRangeException(nameof(stepTicks), stepTicks, "A step takes at least one tick.");
            _field = field ?? throw new ArgumentNullException(nameof(field));
            _layout = layout;
            StepTicks = stepTicks;
        }

        public HexField Field => _field;
        public HexLayout Layout => _layout;

        /// <summary>Ticks one tile's glide takes.</summary>
        public int StepTicks { get; }

        public bool Contains(int id) => _byId.ContainsKey(id);

        /// <summary>The tile a unit stands on: the one it left until a step completes.</summary>
        public HexCoord TileOf(int id) => Get(id).Tile;

        /// <summary>Where a unit is: the tile it is stepping to, or the one it stands on.</summary>
        public HexCoord DestinationOf(int id) => Destination(Get(id));

        /// <summary>An open tile nobody stands on, steps to or has reserved.</summary>
        public bool IsFree(HexCoord tile) => _field.IsOpen(tile) && _occupancy.IsFree(tile, NoTarget);

        /// <summary>A hazard tile (thorns): walked around and never stopped on while a safe tile serves.</summary>
        public bool IsHazard(HexCoord tile) => _hazards.Contains(tile);

        /// <summary>Makes <paramref name="tiles"/> the hazard tiles, replacing the last ones.</summary>
        public void SetHazards(IEnumerable<HexCoord> tiles)
        {
            _hazards.Clear();
            foreach (HexCoord tile in tiles) _hazards.Add(tile);
        }

        /// <summary>The unit standing on a tile (the one it stands on until a step completes); false when nobody does.</summary>
        public bool TryGetUnitAt(HexCoord tile, out int id) => _occupancy.TryGetOccupant(tile, out id);

        /// <summary>
        /// Puts a unit on the free open tile nearest <paramref name="near"/> (rings outward,
        /// each ring in its fixed order). Returns the tile.
        /// </summary>
        public HexCoord Place(int id, HexCoord near) => Place(id, near, 0);

        /// <summary>
        /// Puts a unit on the free open tile nearest <paramref name="near"/> whose
        /// <paramref name="rings"/> rings around it are all open and free too (rings outward,
        /// each ring in its fixed order). A unit with rings is big: it covers them, is rooted
        /// for good and never moves. Returns the tile it stands on.
        /// </summary>
        public HexCoord Place(int id, HexCoord near, int rings)
        {
            if (_byId.ContainsKey(id)) throw new InvalidOperationException($"Unit {id} is already on the board at {_byId[id].Tile}.");
            if (rings < 0) throw new ArgumentOutOfRangeException(nameof(rings), rings, "A footprint has 0 rings or more.");

            var footprint = new List<HexCoord>();
            int widest = HexCoord.Distance(near, _field.Center) + _field.Columns + _field.Rows;
            for (int radius = 0; radius <= widest; radius++)
            {
                HexShapes.Ring(near, radius, _hexes);
                foreach (HexCoord hex in _hexes)
                {
                    if (!Fits(id, hex, rings, footprint)) continue;

                    _occupancy.Place(id, hex, rings > 0 ? footprint : null);
                    var piece = new Piece { Id = id, Tile = hex, To = hex, Rings = rings, Rooted = rings > 0 };
                    int index = 0;
                    while (index < _pieces.Count && _pieces[index].Id < id) index++;
                    _pieces.Insert(index, piece);
                    _byId[id] = piece;
                    return hex;
                }
            }

            throw new InvalidOperationException($"The board has no free place left for unit {id} ({rings} rings).");
        }

        // Whether a unit of rings fits standing on hex: every tile of its footprint open and free.
        private bool Fits(int id, HexCoord hex, int rings, List<HexCoord> footprint)
        {
            footprint.Clear();
            HexShapes.Range(hex, rings, footprint);
            foreach (HexCoord tile in footprint)
            {
                if (!_field.IsOpen(tile) || !_occupancy.IsFree(tile, id)) return false;
            }

            return true;
        }

        /// <summary>The rings of tiles a unit covers around its own (0: one tile).</summary>
        public int RingsOf(int id) => Get(id).Rings;

        /// <summary>Every tile a unit takes: its own, then its footprint's.</summary>
        public void TilesOf(int id, List<HexCoord> results)
        {
            Get(id);
            _occupancy.TilesOf(id, results);
        }

        /// <summary>
        /// Puts a unit on <paramref name="tile"/> at once (a leap): any step under way completes
        /// first. Throws for a big unit (it never moves) and for a tile that is off the field,
        /// blocked or taken.
        /// </summary>
        public void Jump(int id, HexCoord tile)
        {
            Finish(id);
            Piece piece = Get(id);
            if (piece.Rings > 0) throw new InvalidOperationException($"Unit {id} is big ({piece.Rings} rings); it never moves.");
            if (tile == piece.Tile) return;
            if (!IsFree(tile)) throw new InvalidOperationException($"Unit {id} cannot land on {tile}: off the field, blocked or taken.");

            _occupancy.TryReserve(id, tile);
            _occupancy.CompleteMove(id);
            piece.Tile = tile;
            piece.To = tile;
        }

        /// <summary>
        /// Hex steps between two tiles less the rings each covers (big units are measured to
        /// their nearest tile), never below 0.
        /// </summary>
        public static int Distance(HexCoord a, int ringsA, HexCoord b, int ringsB) =>
            Math.Max(0, HexCoord.Distance(a, b) - ringsA - ringsB);

        /// <summary>Takes a unit off the board (it fell), freeing its tile and any tile it reserved.</summary>
        public void Remove(int id)
        {
            Piece piece = Get(id);
            _occupancy.Remove(id);
            _pieces.Remove(piece);
            _byId.Remove(id);
            foreach (Piece other in _pieces)
            {
                if (other.Target == id) other.Target = NoTarget;
            }
        }

        /// <summary>Hex steps between two units, to the nearest tile of a big one.</summary>
        public int Distance(int a, int b)
        {
            Piece pa = Get(a);
            Piece pb = Get(b);
            return Distance(pa.Tile, pa.Rings, pb.Tile, pb.Rings);
        }

        /// <summary>
        /// The steps a unit still has to take before <paramref name="target"/> is within
        /// <paramref name="reach"/> tiles: measured from the tile it stands on or is stepping
        /// to, to the one the target stands on or is stepping to, around everyone in the way.
        /// 0 when it is within reach already; <see cref="Unreachable"/> when no free way gets
        /// there now.
        /// </summary>
        public int StepsToReach(int id, int target, int reach)
        {
            if (reach < 1) throw new ArgumentOutOfRangeException(nameof(reach), reach, "A reach is at least the next tile.");
            return TryFindWalk(Get(id), Get(target), reach) ? _path.Count : Unreachable;
        }

        public bool IsStepping(int id) => Get(id).Stepping;

        /// <summary>
        /// Whether a unit standing still sets off on its next tick: its target is out of its
        /// reach, or it stands on a hazard with a safe tile in reach (never while holding or
        /// rooted). Such a unit is not where it belongs yet.
        /// </summary>
        public bool WouldStep(int id)
        {
            Piece piece = Get(id);
            if (piece.Stepping || piece.Holding || piece.Rooted || piece.Target == NoTarget) return false;
            if (!_byId.TryGetValue(piece.Target, out Piece target)) return false;
            return TryFindWalk(piece, target, piece.Reach) && _path.Count > 0;
        }

        /// <summary>The step under way: from its tile to the one it reserved, ticks into it.</summary>
        public bool TryGetStep(int id, out HexCoord from, out HexCoord to, out int progress)
        {
            Piece piece = Get(id);
            from = piece.Tile;
            to = piece.To;
            progress = piece.Progress;
            return piece.Stepping;
        }

        public void Follow(int id, int target)
        {
            Piece piece = Get(id);
            if (target != NoTarget) Get(target);
            piece.Target = target;
            piece.Holding = false;
        }

        public void Hold(int id) => Get(id).Holding = true;

        public void SetReach(int id, int tiles)
        {
            if (tiles < 1) throw new ArgumentOutOfRangeException(nameof(tiles), tiles, "A reach is at least the next tile.");
            Get(id).Reach = tiles;
        }

        /// <summary>A rooted unit cannot move; a big one stays rooted whatever is asked.</summary>
        public void SetRooted(int id, bool rooted)
        {
            Piece piece = Get(id);
            piece.Rooted = rooted || piece.Rings > 0;
        }

        /// <summary>Completes a step under way at once (the unit stops or is pushed).</summary>
        public void Finish(int id)
        {
            Piece piece = Get(id);
            if (!piece.Stepping) return;

            _occupancy.CompleteMove(id);
            piece.Tile = piece.To;
            piece.Stepping = false;
            piece.Progress = 0;
        }

        /// <summary>
        /// One tick for one unit: a step under way moves on (and completes on its last tick,
        /// when the unit picks its next step at once, so a walk never pauses between tiles);
        /// otherwise the unit starts a step towards its target if it may. True while it moves.
        /// </summary>
        public bool Tick(int id)
        {
            Piece piece = Get(id);
            if (piece.Stepping)
            {
                piece.Progress++;
                if (piece.Progress < StepTicks) return true;
                Finish(id);
            }

            return TryStartStep(piece);
        }

        /// <summary>
        /// Dashes a unit towards <paramref name="worldEnd"/> along the line of tiles there: it
        /// stops before the first tile it cannot take, or with <paramref name="passOver"/> goes
        /// over taken tiles to the furthest free one (the edge of the field still stops it).
        /// Returns where it ends.
        /// </summary>
        public HexCoord Dash(int id, Vector3 worldEnd, bool passOver = false)
        {
            Finish(id);
            Piece piece = Get(id);
            if (piece.Rings > 0) return piece.Tile;
            HexShapes.Line(piece.Tile, _layout.ToHex(worldEnd), _hexes);
            HexCoord end = piece.Tile;
            for (int i = 1; i < _hexes.Count; i++)
            {
                HexCoord hex = _hexes[i];
                if (!_field.IsOpen(hex)) break;
                if (_occupancy.IsFree(hex, id)) end = hex;
                else if (!passOver) break;
            }

            if (end != piece.Tile)
            {
                _occupancy.TryReserve(id, end);
                _occupancy.CompleteMove(id);
                piece.Tile = end;
                piece.To = end;
            }

            return end;
        }

        /// <summary>
        /// Pushes a unit straight away from <paramref name="from"/> by up to
        /// <paramref name="tiles"/> tiles, along the line from there through its tile: it stops
        /// before the first tile it cannot take (off the field, blocked, taken or reserved). A
        /// step under way completes first. Returns the tiles it moved; 0 when it stands on
        /// <paramref name="from"/> (no way to push).
        /// </summary>
        public int Push(int id, HexCoord from, int tiles)
        {
            if (tiles < 1) return 0;

            Finish(id);
            Piece piece = Get(id);
            if (piece.Rings > 0) return 0;
            int distance = HexCoord.Distance(from, piece.Tile);
            if (distance == 0) return 0;

            // The way from the pusher through the unit, scaled to the push's length.
            double scale = (double)tiles / distance;
            HexCoord far = HexCoord.Round(piece.Tile.Q + (piece.Tile.Q - from.Q) * scale, piece.Tile.R + (piece.Tile.R - from.R) * scale);
            HexShapes.Line(piece.Tile, far, _hexes);

            HexCoord end = piece.Tile;
            int moved = 0;
            for (int i = 1; i < _hexes.Count && moved < tiles; i++)
            {
                HexCoord hex = _hexes[i];
                if (!_field.IsOpen(hex) || !_occupancy.IsFree(hex, id)) break;
                end = hex;
                moved++;
            }

            if (moved > 0)
            {
                _occupancy.TryReserve(id, end);
                _occupancy.CompleteMove(id);
                piece.Tile = end;
                piece.To = end;
            }

            return moved;
        }

        /// <summary>
        /// The field's tiles within <paramref name="rings"/> steps of <paramref name="origin"/>:
        /// the origin and the rings around it.
        /// </summary>
        public void AroundTiles(HexCoord origin, int rings, List<HexCoord> results)
        {
            results.Clear();
            if (rings < 0) return;

            HexShapes.Range(origin, rings, _hexes);
            foreach (HexCoord hex in _hexes)
            {
                if (_field.Contains(hex)) results.Add(hex);
            }
        }

        /// <summary>
        /// The field's tiles whose centre lies within <paramref name="radius"/> tiles of
        /// <paramref name="origin"/>'s centre (a radius of 1.6 is the tile and its six
        /// neighbours).
        /// </summary>
        public void CircleTiles(HexCoord origin, float radius, List<HexCoord> results)
        {
            results.Clear();
            if (radius < 0f) return;

            HexShapes.Range(origin, Mathf.CeilToInt(radius), _hexes);
            float limit = (radius + RadiusSlack) * (radius + RadiusSlack);
            foreach (HexCoord hex in _hexes)
            {
                if (_field.Contains(hex) && HexCoord.StraightDistanceSquared(origin, hex) <= limit) results.Add(hex);
            }
        }

        /// <summary>
        /// The field's tiles of a circle (as <see cref="CircleTiles"/>) whose direction from
        /// <paramref name="origin"/> lies within half of <paramref name="angle"/> degrees of the
        /// way to <paramref name="towards"/>; the origin is left out. Nothing when the two meet.
        /// </summary>
        public void ArcTiles(HexCoord origin, HexCoord towards, float radius, float angle, List<HexCoord> results)
        {
            results.Clear();
            if (towards == origin || radius < 0f) return;

            HexShapes.Cone(origin, towards, Mathf.CeilToInt(radius), angle * 0.5f, _hexes);
            float limit = (radius + RadiusSlack) * (radius + RadiusSlack);
            foreach (HexCoord hex in _hexes)
            {
                if (_field.Contains(hex) && HexCoord.StraightDistanceSquared(origin, hex) <= limit) results.Add(hex);
            }
        }

        /// <summary>
        /// The field's tiles of a line one tile wide from <paramref name="origin"/> the way to
        /// <paramref name="towards"/> and on past it, <paramref name="length"/> tiles long; the
        /// origin is left out. Nothing when the two meet.
        /// </summary>
        public void LineTiles(HexCoord origin, HexCoord towards, int length, List<HexCoord> results)
        {
            results.Clear();
            int distance = HexCoord.Distance(origin, towards);
            if (distance == 0 || length < 1) return;

            // Hex distance scales along a straight line, so the far end is the way scaled to the length.
            double scale = (double)length / distance;
            HexCoord far = HexCoord.Round(origin.Q + (towards.Q - origin.Q) * scale, origin.R + (towards.R - origin.R) * scale);
            HexShapes.Line(origin, far, _hexes);
            for (int i = 1; i < _hexes.Count; i++)
            {
                if (_field.Contains(_hexes[i])) results.Add(_hexes[i]);
            }
        }

        /// <summary>The units standing on <paramref name="tiles"/> (the tile each stands on until a step completes), in id order.</summary>
        public void CollectOn(List<HexCoord> tiles, List<int> results)
        {
            results.Clear();
            _tileSet.Clear();
            foreach (HexCoord tile in tiles) _tileSet.Add(tile);
            foreach (Piece piece in _pieces)
            {
                if (piece.Rings == 0)
                {
                    if (_tileSet.Contains(piece.Tile)) results.Add(piece.Id);
                    continue;
                }

                // A big unit once, by any of its tiles.
                _occupancy.TilesOf(piece.Id, _hexes);
                foreach (HexCoord tile in _hexes)
                {
                    if (!_tileSet.Contains(tile)) continue;
                    results.Add(piece.Id);
                    break;
                }
            }
        }

        private bool TryStartStep(Piece piece)
        {
            if (piece.Holding || piece.Rooted || piece.Target == NoTarget) return false;
            if (!_byId.TryGetValue(piece.Target, out Piece target)) return false;

            // Chase where the target is going: two units walking at each other meet in the
            // middle instead of side-stepping around the tiles they are leaving.
            if (!TryFindWalk(piece, target, piece.Reach) || _path.Count == 0 || !_occupancy.TryReserve(piece.Id, _path[0])) return false;

            piece.To = _path[0];
            piece.Stepping = true;
            piece.Progress = 0;
            return true;
        }

        // The shortest walk for a piece, from where it stands or is stepping to, until the
        // tile its target stands on or is stepping to is within reach; into _path. It keeps
        // off hazards and ends on a safe tile while one serves; when none does, it walks as
        // if there were none (a field all thorns is fought on where it stands).
        private bool TryFindWalk(Piece piece, Piece target, int reach)
        {
            int id = piece.Id;
            HexCoord from = Destination(piece);
            HexCoord goal = Destination(target);
            // A big unit is reached at its nearest tile: its rings add to the reach.
            reach += target.Rings + piece.Rings;
            if (_hazards.Count > 0 && _pathfinder.TryFindPath(_field, from, goal, reach,
                    hex => _occupancy.IsFree(hex, id) && !_hazards.Contains(hex),
                    hex => !_hazards.Contains(hex),
                    _path))
            {
                return true;
            }

            return _pathfinder.TryFindPath(_field, from, goal, reach, hex => _occupancy.IsFree(hex, id), _path);
        }

        private static HexCoord Destination(Piece piece) => piece.Stepping ? piece.To : piece.Tile;

        private Piece Get(int id)
        {
            if (!_byId.TryGetValue(id, out Piece piece)) throw new KeyNotFoundException($"Unit {id} is not on the board.");
            return piece;
        }

    }
}
