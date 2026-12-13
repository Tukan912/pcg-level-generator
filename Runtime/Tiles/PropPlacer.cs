using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Scatters the tile set's prop groups over empty ground. Works on the flat tile layout the tile
/// builder uses (cell x, y at x * spacing, 0, y * spacing, with north along +Z), before the map is
/// stood up.
/// </summary>
public static class PropPlacer
{
    // A prop may stick out of its cells by this share of a tile before it needs another cell
    private const float Overhang = 0.1f;

    /// <summary>
    /// Places props on the cells marked free (bare ground). <paramref name="free"/> is indexed
    /// [x, y]. Returns, per cell, whether a prop that blocks movement stands there.
    /// </summary>
    public static bool[,] Place(Transform parent, bool[,] free, IList<PropGroup> groups, float spacing)
    {
        int sizeX = free.GetLength(0);
        int sizeY = free.GetLength(1);
        bool[,] blocked = new bool[sizeX, sizeY];

        List<PropGroup> active = new List<PropGroup>();
        float total = 0f;
        if (groups != null)
        {
            foreach (var g in groups)
            {
                if (g == null || !g.enabled || g.density <= 0f || !g.HasVariants) continue;
                active.Add(g);
                total += g.density;
            }
        }
        if (active.Count == 0) return blocked;

        // More than one in total would mean more than one prop per cell: scale the groups down instead
        float scale = (total > 1f) ? 1f / total : 1f;

        int[,] distance = DistanceToEdges(free);
        bool[,] taken = new bool[sizeX, sizeY];

        Dictionary<PropGroup, List<Object>> variants = new Dictionary<PropGroup, List<Object>>();
        foreach (var g in active) variants[g] = g.variants.FindAll(v => v != null);

        Transform holder = new GameObject("Props").transform;
        holder.SetParent(parent, false);

        int placed = 0;
        int noRoom = 0;
        for (int x = 0; x < sizeX; x++)
        {
            for (int y = 0; y < sizeY; y++)
            {
                if (!free[x, y] || taken[x, y]) continue;

                PropGroup group = PickGroup(active, scale, Random.value);
                if (group == null) continue;
                // Too close to a path or river: the cell stays empty rather than going to another
                // group, so every group's density keeps its meaning
                if (distance[x, y] <= group.minDistanceFromEdges) continue;

                GameObject obj = Spawn(holder, group, variants[group], x, y, spacing, out Vector2Int size);
                if (obj == null) continue;

                if (!Fits(x, y, size, free, taken, distance, group.minDistanceFromEdges))
                {
                    // Bigger than the room here: leave the cell empty rather than overlap
                    Object.DestroyImmediate(obj);
                    noRoom++;
                    continue;
                }

                PlaceInCells(obj, x, y, size, group, spacing, sizeY);
                for (int dx = 0; dx < size.x; dx++)
                {
                    for (int dy = 0; dy < size.y; dy++) taken[x + dx, y + dy] = true;
                    // Only the bottom row (the trunk, the foot of a well) blocks: the player can walk behind the rest
                    if (group.blocksMovement) blocked[x + dx, y] = true;
                }
                placed++;
            }
        }

        string skipped = noRoom > 0 ? $" {noRoom} did not fit where they were picked." : "";
        PcgLog.Info(PcgLog.Props, $"Placed {placed} prop(s) from {active.Count} group(s).{skipped}");
        return blocked;
    }

    /// <summary>The group whose share of [0, 1) contains <paramref name="roll"/>, or null for an empty cell.</summary>
    private static PropGroup PickGroup(List<PropGroup> groups, float scale, float roll)
    {
        float cumulative = 0f;
        foreach (var g in groups)
        {
            cumulative += g.density * scale;
            if (roll < cumulative) return g;
        }
        return null;
    }

    /// <summary>
    /// Spawns a random variant of the group, mirrored and scaled, and works out how many cells it
    /// covers (<paramref name="size"/>, width x height). It is put in place by PlaceInCells.
    /// </summary>
    private static GameObject Spawn(Transform holder, PropGroup group, List<Object> variants, int x, int y, float spacing, out Vector2Int size)
    {
        size = Vector2Int.one;
        Object asset = variants[Random.Range(0, variants.Count)];

        // Mirrored, never turned: a turned tree or barrel lies on its side in a top-down view
        bool flipX = group.randomFlipX && Random.value < 0.5f;
        bool flipY = group.randomFlipY && Random.value < 0.5f;

        // Zero scales come from groups added before the field had a default: treat them as 1
        float lo = group.minScale > 0f ? group.minScale : 1f;
        float hi = group.maxScale > 0f ? group.maxScale : 1f;
        float scale = Random.Range(Mathf.Min(lo, hi), Mathf.Max(lo, hi));

        string name = $"Prop_{group.name}_{x}_{y}";
        GameObject obj = SimpleTileGenerator.SpawnAsset(asset, Vector3.zero, 0f, name, 0);
        if (obj == null) return null;

        obj.name = name;
        // The object's own X and Y are the map's left-right and up-down once the map is stood up,
        // so a negative scale mirrors the whole prop (a prefab with child sprites included)
        Vector3 mirror = new Vector3(flipX ? -scale : scale, flipY ? -scale : scale, scale);
        obj.transform.localScale = Vector3.Scale(obj.transform.localScale, mirror);
        obj.transform.SetParent(holder, true);

        if (group.footprint.x > 0 && group.footprint.y > 0)
        {
            size = group.footprint;
        }
        else if (TryGetBounds(obj, out Bounds bounds))
        {
            // Flat layout: width along X, height (north) along Z
            size = new Vector2Int(CellsFor(bounds.size.x, spacing), CellsFor(bounds.size.z, spacing));
        }
        return obj;
    }

    private static int CellsFor(float length, float spacing)
    {
        return Mathf.Max(1, Mathf.CeilToInt(length / spacing - Overhang));
    }

    /// <summary>
    /// Whether a prop of <paramref name="size"/> cells with its bottom-left cell at (x, y) fits:
    /// every cell on the map, bare ground, not taken by another prop and far enough from the edges.
    /// </summary>
    private static bool Fits(int x, int y, Vector2Int size, bool[,] free, bool[,] taken, int[,] distance, int minDistance)
    {
        int sizeX = free.GetLength(0);
        int sizeY = free.GetLength(1);
        if (x + size.x > sizeX || y + size.y > sizeY) return false;

        for (int dx = 0; dx < size.x; dx++)
        {
            for (int dy = 0; dy < size.y; dy++)
            {
                int cx = x + dx;
                int cy = y + dy;
                if (!free[cx, cy] || taken[cx, cy] || distance[cx, cy] <= minDistance) return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Centres the prop on its cells (so a prop as big as its cells fills them exactly, standing on
    /// the bottom row; a taller one stands on the bottom row and sticks out upwards), shifts it by
    /// the group's jitter as far as the spare room allows, and sorts it by its bottom row.
    /// </summary>
    private static void PlaceInCells(GameObject obj, int x, int y, Vector2Int size, PropGroup group, float spacing, int rows)
    {
        Vector3 centre = new Vector3((x + (size.x - 1) * 0.5f) * spacing, 0f, (y + (size.y - 1) * 0.5f) * spacing);

        Vector3 offset = Vector3.zero;
        Vector3 extent = Vector3.zero;
        if (TryGetBounds(obj, out Bounds bounds))
        {
            // The pivot need not be the middle of the sprite
            offset = obj.transform.position - bounds.center;
            extent = bounds.size;
        }

        // Taller than its cells (a footprint set smaller than the sprite): it stands on the bottom
        // row and the top sticks out upwards, over whatever is behind it
        float spareZ = size.y * spacing - extent.z;
        if (spareZ < 0f) centre.z -= spareZ * 0.5f;

        float jitter = group.positionJitter * spacing;
        float roomX = Mathf.Max(0f, (size.x * spacing - extent.x) * 0.5f);
        float roomZ = Mathf.Max(0f, spareZ * 0.5f);
        float jx = Mathf.Min(jitter, roomX);
        float jz = Mathf.Min(jitter, roomZ);
        Vector3 shift = new Vector3(Random.Range(-jx, jx), 0f, Random.Range(-jz, jz));

        obj.transform.position = obj.transform.parent.TransformPoint(centre + shift) + offset;

        // The foot: the middle of the bottom edge of what is drawn (flat layout: north is +Z)
        Vector3 footWorld = obj.transform.parent.TransformPoint(centre + shift + new Vector3(0f, 0f, -extent.z * 0.5f));
        Vector2 footCell = new Vector2(x + (size.x - 1) * 0.5f, y);

        PcgProp prop = obj.AddComponent<PcgProp>();
        prop.Initialise(footCell, group.sortingOrder, group.standUpInIsometric, footWorld);
        // The map does not exist yet: sort for the top-down view, which is what SetView(top down) gives too
        prop.SetSortingOrder(PcgMap.SortingOrderForRow(y, rows, group.sortingOrder));
    }

    /// <summary>The combined bounds of the object's renderers, in world space.</summary>
    private static bool TryGetBounds(GameObject obj, out Bounds bounds)
    {
        bounds = default;
        bool any = false;
        foreach (var r in obj.GetComponentsInChildren<Renderer>())
        {
            if (!any) { bounds = r.bounds; any = true; }
            else bounds.Encapsulate(r.bounds);
        }
        return any;
    }

    /// <summary>
    /// For every cell, the number of steps (8-connected) to the nearest cell that is not free.
    /// The map border does not count as an edge.
    /// </summary>
    private static int[,] DistanceToEdges(bool[,] free)
    {
        int sizeX = free.GetLength(0);
        int sizeY = free.GetLength(1);
        int[,] distance = new int[sizeX, sizeY];
        Queue<Vector2Int> queue = new Queue<Vector2Int>();

        for (int x = 0; x < sizeX; x++)
        {
            for (int y = 0; y < sizeY; y++)
            {
                if (free[x, y])
                {
                    distance[x, y] = int.MaxValue;
                }
                else
                {
                    distance[x, y] = 0;
                    queue.Enqueue(new Vector2Int(x, y));
                }
            }
        }

        while (queue.Count > 0)
        {
            Vector2Int c = queue.Dequeue();
            int next = distance[c.x, c.y] + 1;
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    int nx = c.x + dx;
                    int ny = c.y + dy;
                    if (nx < 0 || ny < 0 || nx >= sizeX || ny >= sizeY) continue;
                    if (distance[nx, ny] <= next) continue;
                    distance[nx, ny] = next;
                    queue.Enqueue(new Vector2Int(nx, ny));
                }
            }
        }
        return distance;
    }
}
