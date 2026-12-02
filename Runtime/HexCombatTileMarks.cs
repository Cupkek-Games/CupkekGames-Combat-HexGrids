using System.Collections.Generic;
using CupkekGames.HexGrids;
using UnityEngine;

namespace CupkekGames.Combat.HexGrids
{
    /// <summary>
    /// Marks each fighting unit's tile (the one it is stepping to while it walks; every tile of
    /// a big unit's footprint) with a ring in its team's colour, so the grid's rules read in play. One mesh, rebuilt every frame
    /// after the units move. <see cref="Opacity"/> fades every ring at once (a game can hide them
    /// while other paint reads on the field). Give it a transparent, vertex-coloured material;
    /// keep the object unrotated and unscaled.
    /// </summary>
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public class HexCombatTileMarks : MonoBehaviour
    {
        [SerializeField] private HexCombatSpace _space;

        [Tooltip("A ring's colour by team id (0 the allies, 1 the enemies); a team past the list uses the last.")]
        [SerializeField] private Color[] _teamColors = { new Color(0.35f, 0.75f, 1f, 0.9f), new Color(1f, 0.4f, 0.35f, 0.9f) };

        [Tooltip("Where the ring sits, as a share of the way from a tile's centre to its corner.")]
        [SerializeField, Range(0.5f, 1f)] private float _inset = 0.84f;

        [Tooltip("The ring's width in metres.")]
        [SerializeField, Min(0.001f)] private float _width = 0.06f;

        [Tooltip("Metres above the field's plane (above any paint on the field).")]
        [SerializeField] private float _lift = 0.03f;

        [Tooltip("A soft fill inside the ring: its alpha at the ring, as a share of the ring colour's (0: no fill). It fades to nothing at the tile's centre.")]
        [SerializeField, Range(0f, 1f)] private float _fillAlpha = 0f;

        /// <summary>Every ring's and fill's share of its colour, 0 to 1 (1 by default); at 0 nothing is drawn.</summary>
        public float Opacity
        {
            get => _opacity;
            set => _opacity = Mathf.Clamp01(value);
        }

        private float _opacity = 1f;
        private Mesh _mesh;
        private readonly List<HexTileStyle> _tiles = new List<HexTileStyle>();
        private readonly List<HexCoord> _footprint = new List<HexCoord>();
        private readonly List<Vector3> _vertices = new List<Vector3>();
        private readonly List<Color> _vertexColors = new List<Color>();
        private readonly List<int> _triangles = new List<int>();

        private void Awake()
        {
            if (_space == null)
            {
                throw new System.InvalidOperationException($"[HexCombatTileMarks] '{name}' has no HexCombatSpace to mark.");
            }

            if (_teamColors == null || _teamColors.Length == 0)
            {
                throw new System.InvalidOperationException($"[HexCombatTileMarks] '{name}' has no team colours.");
            }

            _mesh = new Mesh { name = "Hex Combat Tile Marks" };
            _mesh.MarkDynamic();
            GetComponent<MeshFilter>().sharedMesh = _mesh;
        }

        private void LateUpdate()
        {
            _tiles.Clear();
            // At no opacity the mesh is built empty: nothing drawn.
            if (_opacity > 0f) foreach (HexCombatMover mover in _space.Movers)
            {
                CombatUnit unit = mover.View.CombatUnit;
                if (!mover.Placed || unit == null) continue;
                Color ring = _teamColors[Mathf.Clamp(unit.TeamId, 0, _teamColors.Length - 1)];
                ring.a *= _opacity;
                Color fill = ring;
                fill.a *= _fillAlpha;
                Color centre = fill;
                centre.a = 0f;
                if (mover.Rings == 0)
                {
                    _tiles.Add(new HexTileStyle(mover.Tile, fill, ring, centre));
                    continue;
                }

                _space.Board.TilesOf(mover.Id, _footprint);
                foreach (HexCoord tile in _footprint) _tiles.Add(new HexTileStyle(tile, fill, ring, centre));
            }

            HexLayout layout = _space.Board.Layout;
            // The fill reaches the ring's inner edge.
            float fillInset = _fillAlpha > 0f ? Mathf.Max(0f, _inset - _width * 0.5f / layout.Size) : 0f;
            HexTileMesh.Build(_mesh, layout.WithOrigin(layout.Origin - transform.position), _tiles,
                _inset, _width, fillInset, _lift, 1f, _vertices, _vertexColors, _triangles);
        }

        private void OnDestroy()
        {
            if (_mesh != null) Destroy(_mesh);
        }
    }
}
