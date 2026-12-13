using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Tilemaps;

/// <summary>
/// Builds and cleans up the 3x3 crossing prefabs spawned by SimpleTileGenerator: a root Grid
/// with one child Tilemap per layer, every layer offset by half a cell so the 3x3 is centred
/// on the prefab origin.
/// </summary>
public static class CrossingPrefabBuilder
{
    public static readonly Vector3 LayerOffset = new Vector3(-0.5f, -0.5f, 0f);
    public static readonly Vector3 CellSize    = new Vector3(1f, 1f, 0f);

    /// <summary>Creates a new prefab asset with a Grid root and default layers, returns the saved asset.</summary>
    public static GameObject CreateTemplate(string assetPath, IntersectionNodeDef crossing)
    {
        string rootName = System.IO.Path.GetFileNameWithoutExtension(assetPath);
        var root = new GameObject(rootName);
        try
        {
            var grid = root.AddComponent<Grid>();
            grid.cellSize = CellSize;

            CreateLayerObject(root, "Ground", 0);
            if (crossing != null)
            {
                if (!string.IsNullOrEmpty(crossing.edgeType1)) CreateLayerObject(root, crossing.edgeType1, 1);
                if (!string.IsNullOrEmpty(crossing.edgeType2)) CreateLayerObject(root, crossing.edgeType2, 2);
            }

            return PrefabUtility.SaveAsPrefabAsset(root, assetPath);
        }
        finally
        {
            Object.DestroyImmediate(root);
        }
    }

    /// <summary>Adds a layer under the root with undo support (used while editing in Prefab Mode).</summary>
    public static Tilemap AddLayer(GameObject root, string name, int sortingOrder)
    {
        Tilemap tilemap = CreateLayerObject(root, name, sortingOrder);
        Undo.RegisterCreatedObjectUndo(tilemap.gameObject, "Add Prefab Layer");
        return tilemap;
    }

    public static void NormalizeLayer(Tilemap tilemap)
    {
        Transform t = tilemap.transform;
        if (t.localPosition == LayerOffset && t.localRotation == Quaternion.identity && t.localScale == Vector3.one) return;

        Undo.RecordObject(t, "Normalize Prefab Layer");
        t.localPosition = LayerOffset;
        t.localRotation = Quaternion.identity;
        t.localScale    = Vector3.one;
    }

    /// <summary>Removes every tile outside the bridge footprint, returns how many were removed.</summary>
    public static int TrimOutsideFootprint(Tilemap tilemap)
    {
        int half = GraphRules.BridgeFootprintHalf;
        var outside = new List<Vector3Int>();

        foreach (Vector3Int pos in tilemap.cellBounds.allPositionsWithin)
        {
            if (!tilemap.HasTile(pos)) continue;
            if (Mathf.Abs(pos.x) > half || Mathf.Abs(pos.y) > half || pos.z != 0) outside.Add(pos);
        }

        if (outside.Count > 0)
        {
            Undo.RegisterCompleteObjectUndo(tilemap, "Trim Prefab Layer");
            foreach (var pos in outside) tilemap.SetTile(pos, null);
        }

        tilemap.CompressBounds();
        return outside.Count;
    }

    /// <summary>Applies the prefab contract to every layer, returns how many tiles were trimmed.</summary>
    public static int Sanitize(GameObject root)
    {
        var grid = root.GetComponent<Grid>();
        if (grid == null) grid = Undo.AddComponent<Grid>(root);
        if (grid.cellSize != CellSize)
        {
            Undo.RecordObject(grid, "Fix Grid Cell Size");
            grid.cellSize = CellSize;
        }

        int trimmed = 0;
        foreach (var tilemap in GetLayers(root))
        {
            NormalizeLayer(tilemap);
            trimmed += TrimOutsideFootprint(tilemap);
        }
        return trimmed;
    }

    /// <summary>Direct child Tilemaps of the root, in hierarchy order.</summary>
    public static List<Tilemap> GetLayers(GameObject root)
    {
        var layers = new List<Tilemap>();
        if (root == null) return layers;

        foreach (Transform child in root.transform)
        {
            var tilemap = child.GetComponent<Tilemap>();
            if (tilemap != null) layers.Add(tilemap);
        }
        return layers;
    }

    public static void AssignToTileSet(SimpleTileSetSO tileSet, string crossingName, GameObject prefab)
    {
        if (tileSet == null || prefab == null || string.IsNullOrEmpty(crossingName)) return;

        Undo.RecordObject(tileSet, "Assign Crossing Prefab");
        tileSet.SyncWithSettings();

        CrossingTileSet crossingSet = tileSet.GetCrossingTiles(crossingName);
        if (crossingSet == null)
        {
            PcgLog.Warning(PcgLog.PrefabGenerator, $"Tile set '{tileSet.name}' has no crossing '{crossingName}'.");
            return;
        }

        crossingSet.bridge = prefab;
        EditorUtility.SetDirty(tileSet);
        AssetDatabase.SaveAssets();
    }

    private static Tilemap CreateLayerObject(GameObject root, string name, int sortingOrder)
    {
        var go = new GameObject(name, typeof(Tilemap), typeof(TilemapRenderer));
        go.transform.SetParent(root.transform, false);
        go.transform.localPosition = LayerOffset;

        go.GetComponent<TilemapRenderer>().sortingOrder = sortingOrder;
        return go.GetComponent<Tilemap>();
    }
}
