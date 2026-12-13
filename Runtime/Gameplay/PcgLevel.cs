using UnityEngine;

/// <summary>
/// One entry of <see cref="PcgLevelManager"/>'s level list: a graph from the Graph Editor, which is
/// simulated and built every time the level starts (so it looks different each time unless a
/// seed is set), or a map exported from the Debug tab, which always looks the same.
/// </summary>
[System.Serializable]
public class PcgLevel
{
    [Tooltip("Shown in the HUD and the console. Empty = the graph's or prefab's name")]
    public string name;

    [Tooltip("Graph JSON saved by the Graph Editor. Generated when the level starts")]
    public TextAsset graph;

    [Tooltip("Or: a map exported with Export Map in the Debug tab. Used as it is; the graph is then ignored")]
    public GameObject mapPrefab;

    [Tooltip("Tile set for this level. Empty = the level manager's tile set")]
    public SimpleTileSetSO tileSet;

    [Tooltip("0 = a different layout every time. Any other value gives the same layout every time")]
    public int seed;

    public string DisplayName
    {
        get
        {
            if (!string.IsNullOrEmpty(name)) return name;
            if (mapPrefab != null) return mapPrefab.name;
            if (graph != null) return graph.name;
            return "(empty level)";
        }
    }
}
