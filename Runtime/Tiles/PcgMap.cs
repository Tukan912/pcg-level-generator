using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Added by the tile builder to the root of every built map ("Generated_Map"), and saved with it
/// when the map is exported as a prefab. Records what each cell holds, so gameplay code can ask
/// where the paths are, which cells a player may walk on and how cells map to world positions,
/// without knowing anything about the graph the map came from.
/// </summary>
[DisallowMultipleComponent]
public class PcgMap : MonoBehaviour
{
    /// <summary>Suffix of the cell type of cells covered by an asymmetric type's fill, e.g. "Cliff Fill".</summary>
    public const string FillSuffix = " Fill";

    [SerializeField] private int sizeX;
    [SerializeField] private int sizeY;
    [SerializeField] private float tileSpacing = 1f;

    // Per cell (index x + y * sizeX): the type drawn there ("" = ground), and props that block movement
    [SerializeField] private string[] cellTypes = new string[0];
    [SerializeField] private bool[] propBlocked = new bool[0];

    // Spawn / exit placed in the Graph Editor, as cells
    [SerializeField] private bool hasSpawn;
    [SerializeField] private Vector2Int spawnCell;
    [SerializeField] private bool hasExit;
    [SerializeField] private Vector2Int exitCell;

    private static readonly Vector2Int[] Neighbours4 =
    {
        Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left
    };

    public int SizeX => sizeX;
    public int SizeY => sizeY;
    public float TileSpacing => tileSpacing;

    // --- Drawing order of things standing on the map (props, the player, the exit) ---
    // Whatever stands lower on the screen is drawn in front, so a tree's crown covers the player
    // walking behind it but not one walking past its trunk. Each row of cells (seen from the
    // camera: a diagonal in the isometric view) gets its own band of sorting orders, above the
    // tiles (ground 0, edge tiles 1).

    /// <summary>Sorting order of the top row; everything standing on the map is drawn above the tiles.</summary>
    public const int SortingBase = 10;

    /// <summary>Sorting orders per row: an object's order within its row is 0 to SortingRowStride - 1.</summary>
    public const int SortingRowStride = 10;

    /// <summary>
    /// Sorting order of an object standing in <paramref name="row"/> of a map <paramref name="rows"/>
    /// rows high. <paramref name="orderInRow"/> (0-9) only matters against objects in the same row.
    /// </summary>
    public static int SortingOrderForRow(int row, int rows, int orderInRow)
    {
        int fromTop = Mathf.Clamp(rows - 1 - row, 0, Mathf.Max(0, rows - 1));
        return SortingBase + fromTop * SortingRowStride + Mathf.Clamp(orderInRow, 0, SortingRowStride - 1);
    }

    /// <summary>Sorting order of an object standing at <paramref name="worldPosition"/>.</summary>
    public int SortingOrderAt(Vector3 worldPosition, int orderInRow)
    {
        Vector3 local = transform.InverseTransformPoint(worldPosition);
        return SortingOrderForCell(new Vector2(local.x / tileSpacing, local.z / tileSpacing), orderInRow);
    }

    /// <summary>
    /// Sorting order of an object whose foot stands at <paramref name="cellPosition"/> (in cells,
    /// fractions allowed), for the current view: the farther down the screen, the higher.
    /// </summary>
    public int SortingOrderForCell(Vector2 cellPosition, int orderInRow)
    {
        float step = BandStep;
        float maxKey = float.MinValue;
        foreach (var corner in new[] { Vector2.zero, new Vector2(sizeX - 1, 0), new Vector2(0, sizeY - 1), new Vector2(sizeX - 1, sizeY - 1) })
            maxKey = Mathf.Max(maxKey, ScreenUpKey(corner));

        int band = Mathf.Max(0, Mathf.RoundToInt((maxKey - ScreenUpKey(cellPosition)) / step));
        return SortingBase + band * SortingRowStride + Mathf.Clamp(orderInRow, 0, SortingRowStride - 1);
    }

    // How far up the screen a point of the map is: along the camera's up direction laid on the map
    private float ScreenUpKey(Vector2 cellPosition)
    {
        float yaw = viewYaw * Mathf.Deg2Rad;
        return -Mathf.Sin(yaw) * cellPosition.x + Mathf.Cos(yaw) * cellPosition.y;
    }

    // Rows are a cell apart; turned diagonals only half as much, so half a cell keeps them apart
    private float BandStep => Mathf.Abs(Mathf.DeltaAngle(viewYaw, Mathf.Round(viewYaw / 90f) * 90f)) < 0.01f ? 1f : 0.5f;

    // --- The view (set by PcgCameraFollow) ---

    [SerializeField] private float viewYaw;
    [SerializeField] private Quaternion viewRotation = Quaternion.identity;
    [SerializeField] private bool standUp;

    /// <summary>The camera's turn about the map, in degrees (0 = north is up on the screen).</summary>
    public float ViewYaw => viewYaw;

    /// <summary>The camera's rotation; standing props and the player face it.</summary>
    public Quaternion ViewRotation => viewRotation;

    /// <summary>True when props and the player stand up facing the camera (isometric view).</summary>
    public bool StandUp => standUp;

    /// <summary>
    /// Sets the view the map is seen from: the camera's rotation, its turn about the map
    /// (<paramref name="yaw"/>) and whether props stand up facing it. Re-sorts and turns every prop.
    /// </summary>
    public void SetView(Quaternion cameraRotation, float yaw, bool propsStandUp)
    {
        viewRotation = cameraRotation;
        viewYaw = yaw;
        standUp = propsStandUp;
        foreach (var prop in GetComponentsInChildren<PcgProp>(true)) prop.Apply(this);
    }

    /// <summary>Called by the tile builder.</summary>
    public void Initialise(int width, int height, float spacing, string[] types, bool[] blockedByProps)
    {
        sizeX = width;
        sizeY = height;
        tileSpacing = spacing > 0f ? spacing : 1f;
        cellTypes = types ?? new string[width * height];
        propBlocked = blockedByProps ?? new bool[width * height];
    }

    /// <summary>Called by the tile builder with the cells of the graph's spawn / exit markers.</summary>
    public void SetMarker(GraphMarkerRole role, Vector2Int cell)
    {
        if (role == GraphMarkerRole.Spawn) { hasSpawn = true; spawnCell = cell; }
        else { hasExit = true; exitCell = cell; }
    }

    /// <summary>
    /// The cell of the Spawn or Exit marker placed in the Graph Editor. False when the graph had
    /// none. The cell may be one the player cannot stand on (e.g. a marker on a river node).
    /// </summary>
    public bool TryGetMarker(GraphMarkerRole role, out Vector2Int cell)
    {
        cell = (role == GraphMarkerRole.Spawn) ? spawnCell : exitCell;
        return role == GraphMarkerRole.Spawn ? hasSpawn : hasExit;
    }

    public bool InBounds(Vector2Int cell) => cell.x >= 0 && cell.y >= 0 && cell.x < sizeX && cell.y < sizeY;

    private int Index(Vector2Int cell) => cell.x + cell.y * sizeX;

    /// <summary>
    /// The type drawn in the cell: an edge type ("Path", "River"), a crossing type on a bridge's
    /// walkway ("Bridge"), an asymmetric type's fill ("Cliff Fill"), or "" for ground. Null outside the map.
    /// </summary>
    public string GetCellType(Vector2Int cell)
    {
        if (!InBounds(cell)) return null;
        int i = Index(cell);
        return (i < cellTypes.Length && cellTypes[i] != null) ? cellTypes[i] : "";
    }

    /// <summary>True when a prop that blocks movement stands in the cell.</summary>
    public bool HasBlockingProp(Vector2Int cell)
    {
        if (!InBounds(cell)) return false;
        int i = Index(cell);
        return i < propBlocked.Length && propBlocked[i];
    }

    /// <summary>
    /// Can a player stand in the cell? Not outside the map, not on a blocking prop and not on a
    /// cell whose type is in <paramref name="blockedTypes"/> (null = no type blocks).
    /// </summary>
    public bool IsWalkable(Vector2Int cell, ICollection<string> blockedTypes)
    {
        if (!InBounds(cell) || HasBlockingProp(cell)) return false;
        if (blockedTypes == null || blockedTypes.Count == 0) return true;
        return !blockedTypes.Contains(GetCellType(cell));
    }

    /// <summary>World position of the centre of a cell.</summary>
    public Vector3 CellToWorld(Vector2Int cell)
    {
        // Tiles are laid out flat (x, 0, y) under the map root, which stands them up in the scene
        return transform.TransformPoint(new Vector3(cell.x * tileSpacing, 0f, cell.y * tileSpacing));
    }

    /// <summary>The cell containing a world position (it may lie outside the map; check <see cref="InBounds"/>).</summary>
    public Vector2Int WorldToCell(Vector3 world)
    {
        Vector3 local = transform.InverseTransformPoint(world);
        return new Vector2Int(Mathf.RoundToInt(local.x / tileSpacing), Mathf.RoundToInt(local.z / tileSpacing));
    }

    /// <summary>All cells of the given type.</summary>
    public List<Vector2Int> CellsOfType(string type)
    {
        List<Vector2Int> cells = new List<Vector2Int>();
        for (int y = 0; y < sizeY; y++)
            for (int x = 0; x < sizeX; x++)
            {
                Vector2Int c = new Vector2Int(x, y);
                if (GetCellType(c) == type) cells.Add(c);
            }
        return cells;
    }

    /// <summary>
    /// Steps (4-connected, over walkable cells) from <paramref name="from"/> to every cell; -1 for
    /// cells that cannot be reached.
    /// </summary>
    public int[,] WalkDistances(Vector2Int from, ICollection<string> blockedTypes)
    {
        int[,] distance = new int[sizeX, sizeY];
        for (int x = 0; x < sizeX; x++)
            for (int y = 0; y < sizeY; y++)
                distance[x, y] = -1;

        if (!IsWalkable(from, blockedTypes)) return distance;

        Queue<Vector2Int> queue = new Queue<Vector2Int>();
        distance[from.x, from.y] = 0;
        queue.Enqueue(from);
        while (queue.Count > 0)
        {
            Vector2Int c = queue.Dequeue();
            foreach (var step in Neighbours4)
            {
                Vector2Int n = c + step;
                if (!InBounds(n) || distance[n.x, n.y] >= 0 || !IsWalkable(n, blockedTypes)) continue;
                distance[n.x, n.y] = distance[c.x, c.y] + 1;
                queue.Enqueue(n);
            }
        }
        return distance;
    }

    /// <summary>
    /// A start and an exit as far apart as walking allows: cells of <paramref name="routeType"/>
    /// when the map has walkable ones (e.g. the two ends of the path network), otherwise any
    /// walkable cells. Both lie in one walkable area, so the exit can always be reached. False
    /// when the map has no walkable cell.
    /// </summary>
    public bool FindStartAndExit(string routeType, ICollection<string> blockedTypes, out Vector2Int start, out Vector2Int exit)
    {
        start = exit = Vector2Int.zero;

        List<Vector2Int> candidates = new List<Vector2Int>();
        if (!string.IsNullOrEmpty(routeType))
        {
            candidates = CellsOfType(routeType).FindAll(c => IsWalkable(c, blockedTypes));
            // A wide route's outer cells are its banks, mostly drawn as ground: prefer its middle
            List<Vector2Int> inner = candidates.FindAll(c => IsInsideOfType(c, routeType));
            if (inner.Count > 0) candidates = inner;
        }

        if (candidates.Count == 0)
        {
            for (int y = 0; y < sizeY; y++)
                for (int x = 0; x < sizeX; x++)
                    if (IsWalkable(new Vector2Int(x, y), blockedTypes)) candidates.Add(new Vector2Int(x, y));
        }
        if (candidates.Count == 0) return false;

        // The candidate cells may lie in several areas cut apart by blocked cells: take the one
        // with the most candidates, then the two candidates farthest apart in it (a double sweep)
        HashSet<Vector2Int> remaining = new HashSet<Vector2Int>(candidates);
        List<Vector2Int> bestArea = null;
        while (remaining.Count > 0)
        {
            Vector2Int seed = default;
            foreach (var c in remaining) { seed = c; break; }

            int[,] reach = WalkDistances(seed, blockedTypes);
            List<Vector2Int> area = new List<Vector2Int>();
            foreach (var c in candidates)
            {
                if (reach[c.x, c.y] < 0) continue;
                area.Add(c);
                remaining.Remove(c);
            }
            remaining.Remove(seed);
            if (bestArea == null || area.Count > bestArea.Count) bestArea = area;
        }

        start = Farthest(bestArea[0], bestArea, blockedTypes);
        exit = Farthest(start, bestArea, blockedTypes);
        return true;
    }

    /// <summary>
    /// The cell farthest (by walking) from <paramref name="from"/>: a cell of
    /// <paramref name="routeType"/> when one can be reached, otherwise any reachable cell. False
    /// when nothing else can be reached.
    /// </summary>
    public bool FindFarthestFrom(Vector2Int from, string routeType, ICollection<string> blockedTypes, out Vector2Int farthest)
    {
        farthest = from;
        int[,] distance = WalkDistances(from, blockedTypes);

        List<Vector2Int> candidates = new List<Vector2Int>();
        if (!string.IsNullOrEmpty(routeType))
        {
            candidates = CellsOfType(routeType).FindAll(c => distance[c.x, c.y] > 0);
            List<Vector2Int> inner = candidates.FindAll(c => IsInsideOfType(c, routeType));
            if (inner.Count > 0) candidates = inner;
        }
        if (candidates.Count == 0)
        {
            for (int y = 0; y < sizeY; y++)
                for (int x = 0; x < sizeX; x++)
                    if (distance[x, y] > 0) candidates.Add(new Vector2Int(x, y));
        }
        if (candidates.Count == 0) return false;

        int best = -1;
        foreach (var c in candidates)
        {
            if (distance[c.x, c.y] > best) { best = distance[c.x, c.y]; farthest = c; }
        }
        return true;
    }

    /// <summary>True when the four neighbours of the cell are of the same type too (outside the map counts as the same).</summary>
    private bool IsInsideOfType(Vector2Int cell, string type)
    {
        foreach (var step in Neighbours4)
        {
            Vector2Int n = cell + step;
            if (InBounds(n) && GetCellType(n) != type) return false;
        }
        return true;
    }

    private Vector2Int Farthest(Vector2Int from, List<Vector2Int> cells, ICollection<string> blockedTypes)
    {
        int[,] distance = WalkDistances(from, blockedTypes);
        Vector2Int best = from;
        int bestDistance = -1;
        foreach (var c in cells)
        {
            if (distance[c.x, c.y] > bestDistance)
            {
                bestDistance = distance[c.x, c.y];
                best = c;
            }
        }
        return best;
    }

    /// <summary>The walkable cell nearest to <paramref name="cell"/> (itself when it is walkable).</summary>
    public bool FindNearestWalkable(Vector2Int cell, ICollection<string> blockedTypes, out Vector2Int found)
    {
        found = cell;
        int maxRadius = Mathf.Max(sizeX, sizeY);
        for (int r = 0; r <= maxRadius; r++)
        {
            for (int dx = -r; dx <= r; dx++)
            {
                for (int dy = -r; dy <= r; dy++)
                {
                    if (Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy)) != r) continue;
                    Vector2Int c = new Vector2Int(cell.x + dx, cell.y + dy);
                    if (IsWalkable(c, blockedTypes))
                    {
                        found = c;
                        return true;
                    }
                }
            }
        }
        return false;
    }

    /// <summary>World-space corners (min, max) of the map, from the centres of its edge tiles out by half a tile.</summary>
    public Bounds WorldBounds()
    {
        Vector3 a = CellToWorld(new Vector2Int(0, 0));
        Vector3 b = CellToWorld(new Vector2Int(sizeX - 1, sizeY - 1));
        Bounds bounds = new Bounds(a, Vector3.zero);
        bounds.Encapsulate(b);
        bounds.Expand(tileSpacing);
        return bounds;
    }
}
