using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The level graph. Graphs are saved and loaded as JSON; the ScriptableObject is only an in-memory
/// container the editor can mark dirty.
/// </summary>
public class GraphData : ScriptableObject
{
    public string defaultTypeName = "Path";

    public int gridSizeX = GenerationDefaults.GridSize;
    public int gridSizeY = GenerationDefaults.GridSize;

    public List<MapNode> nodes = new List<MapNode>();
    public List<MapEdge> edges = new List<MapEdge>();

    // Spawn and exit points (at most one of each)
    public List<GraphMarker> markers = new List<GraphMarker>();

    /// <summary>The marker of the given role, or null.</summary>
    public GraphMarker GetMarker(GraphMarkerRole role)
    {
        if (markers == null) return null;
        return markers.Find(m => m != null && m.role == role);
    }

    /// <summary>Places the marker of the given role, replacing the previous one. <paramref name="nodeId"/> -1 = not attached to a node.</summary>
    public GraphMarker SetMarker(GraphMarkerRole role, Vector2 position, int nodeId)
    {
        if (markers == null) markers = new List<GraphMarker>();
        markers.RemoveAll(m => m == null || m.role == role);
        GraphMarker marker = new GraphMarker { role = role, position = position, nodeId = nodeId };
        markers.Add(marker);
        return marker;
    }

    public void RemoveMarker(GraphMarkerRole role)
    {
        if (markers != null) markers.RemoveAll(m => m == null || m.role == role);
    }

    /// <summary>
    /// Moves every marker attached to a node to that node. A marker whose node is gone (e.g. a path
    /// node replaced by its two banks during generation) keeps its last position.
    /// </summary>
    public void SyncMarkers()
    {
        if (markers == null || markers.Count == 0) return;
        foreach (var marker in markers)
        {
            if (marker == null || marker.nodeId < 0) continue;
            MapNode node = nodes.Find(n => n != null && n.id == marker.nodeId);
            if (node != null) marker.position = node.position;
        }
    }

    /// <summary>Nodes by id. Built on demand; when ids repeat, the first node wins (as List.Find would).</summary>
    public Dictionary<int, MapNode> NodesById()
    {
        Dictionary<int, MapNode> byId = new Dictionary<int, MapNode>();
        foreach (var node in nodes)
        {
            if (node != null && !byId.ContainsKey(node.id)) byId[node.id] = node;
        }
        return byId;
    }

    public int GetNextAvailableId()
    {
        int maxId = 0;
        foreach (var node in nodes)
        {
            if (node.id > maxId) maxId = node.id;
        }
        return maxId + 1;
    }
}
