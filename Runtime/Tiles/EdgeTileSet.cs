using UnityEngine;

/// <summary>
/// Tiles for one edge type (Path, River, Cliff, ...). The name matches an entry in
/// pcg_settings.json, so every defined type gets its own set of tiles.
/// </summary>
[System.Serializable]
public class EdgeTileSet
{
    [Tooltip("Name of the edge type from PCG settings")]
    public string typeName;

    [Tooltip("Straight section tile")]
    public Object straight;

    [Tooltip("L-Corner section tile")]
    public Object corner;

    [Tooltip("Dot corner tile - mirrored corner variant used for split bank edges")]
    public Object dot;

    [Tooltip("Fill / T-crossing / X-crossing tile")]
    public Object fill;

    [Tooltip("Inverts corner variants (L-corner <-> dot corner) if bank edges reverse orientation")]
    public bool invertBankCorners = false;

    [Tooltip("Suggested width in tiles (bank to bank) for splitting types. 0 = default. The generator may go narrower near junctions/bridges or vary it slightly")]
    public int width = 0;

    [Tooltip("Additional rotation offset for straight sections")]
    public float straightRotationOffset = 0f;

    [Tooltip("Additional rotation offset for L-corners")]
    public float cornerRotationOffset = 0f;

    [Tooltip("Additional rotation offset for dot corners")]
    public float dotRotationOffset = 0f;

    public EdgeTileSet(string typeName)
    {
        this.typeName = typeName;
    }
}
