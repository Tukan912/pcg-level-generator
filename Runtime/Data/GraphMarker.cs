using UnityEngine;

/// <summary>What a marker on the graph stands for.</summary>
public enum GraphMarkerRole
{
    /// <summary>Where the player starts.</summary>
    Spawn,
    /// <summary>Where the level's exit is.</summary>
    Exit
}

/// <summary>
/// A spawn or exit point placed in the Graph Editor. It is either attached to a node (it follows
/// the node while the generator moves it) or free at a position of its own. A graph has at most
/// one marker of each role.
/// </summary>
[System.Serializable]
public class GraphMarker
{
    public GraphMarkerRole role;
    // In graph units, like node positions
    public Vector2 position;
    // The node it is attached to, or -1
    public int nodeId = -1;
}
