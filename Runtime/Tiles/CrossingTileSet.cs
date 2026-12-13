using UnityEngine;

[System.Serializable]
public class CrossingTileSet
{
    [Tooltip("Name of the crossing / bridge type from PCG settings")]
    public string typeName;

    [Tooltip("Edge type 1")]
    public string edgeType1;

    [Tooltip("Edge type 2")]
    public string edgeType2;

    [Tooltip("Bridge prefab covering 3x3 tiles, centred on the crossing. Author it with edgeType1 running North-South")]
    public Object bridge;

    [Tooltip("Additional rotation offset for the bridge tile")]
    public float bridgeRotationOffset = 0f;

    // From before the 3x3 prefab: the corners are part of the prefab now. Hidden, so assets keep their assignments.
    [HideInInspector] public Object bridgeCorner;
    [HideInInspector] public float bridgeCornerRotationOffset = 0f;
    [HideInInspector] public bool bridgeCornerMirrored = false;

    [Tooltip("Tile/Sprite placed directly under the bridge")]
    public Object bridgeUnderlay;

    [Tooltip("Additional rotation offset for the tile under the bridge")]
    public float bridgeUnderlayRotationOffset = 0f;

    public CrossingTileSet(string typeName, string edgeType1 = "", string edgeType2 = "")
    {
        this.typeName = typeName;
        this.edgeType1 = edgeType1;
        this.edgeType2 = edgeType2;
    }
}
