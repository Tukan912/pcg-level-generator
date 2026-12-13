using UnityEngine;

[System.Serializable]
public class MapNode
{
    public int id;
    public Vector2 position;
    // A node type, an intersection node type or, for waypoints added by the generator, the type of
    // the edge they lie on. Node and edge types share one set of names.
    public string typeName;

    // Editor crossing markers: the two crossing edges, and the type used when no intersection node is set
    public bool isTempNode;
    public int edge1From, edge1To;
    public int edge2From, edge2To;
    public string priorityTypeName;
    public BankSide bankSide = BankSide.None;
    // The node on the other bank split from the same centre node, so fills can pair the banks
    public int bankPartnerId = -1;
    // A corner of a bridge's 3x3 footprint, or the middle-of-side tile an unsplit edge ends in.
    // Both are fixed to the prefab's tiles and are treated the same everywhere.
    public bool isBridgeCorner;
    // Bank corner of a junction of one splitting type (rivers merging, paths crossing): the id of
    // the junction's centre node, so the tile builder can fill the junction between its corners.
    public int junctionId = -1;

    // 3x3 bridge routing: a stub sits one tile outside the footprint so each bank enters it straight.
    public bool isBridgeStub;
    public int bridgePartnerId = -1;
    public string bridgeHorizontalType;
}
