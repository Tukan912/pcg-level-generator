using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Shared predicates about graph nodes, so the generation stages agree on what they mean.
/// </summary>
public static class GraphRules
{
    /// <summary>Bridges are placed as a 3x3 prefab: the bridge cell plus this many cells on every side.</summary>
    public const int BridgeFootprintHalf = 1;

    /// <summary>Type of an editor crossing marker that has no intersection node assigned.</summary>
    public const string TempTypeName = "Temp";

    public static bool IsInBridgeFootprint(Vector2Int cell, Vector2Int bridgeCell, int extra = 0)
    {
        int reach = BridgeFootprintHalf + extra;
        return Mathf.Abs(cell.x - bridgeCell.x) <= reach && Mathf.Abs(cell.y - bridgeCell.y) <= reach;
    }

    /// <summary>
    /// Node types containing one of these words are bridges even when Settings defines no such
    /// intersection node, so graphs drawn before intersection nodes existed keep their bridges.
    /// The match is case-sensitive.
    /// </summary>
    private static readonly string[] BridgeNameHints = { "Bridge", "Crossing" };

    /// <summary>
    /// A bridge is a node placed as a 3x3 crossing prefab: any node whose type is an intersection
    /// node defined in Settings, or whose type name contains one of <see cref="BridgeNameHints"/>.
    /// The corners and stubs created around a bridge are not bridges themselves.
    /// </summary>
    public static bool IsBridgeNode(MapNode node)
    {
        if (node == null || node.isBridgeCorner || node.isBridgeStub) return false;
        if (!string.IsNullOrEmpty(node.typeName))
        {
            foreach (string hint in BridgeNameHints)
                if (node.typeName.Contains(hint)) return true;
        }

        if (SettingsService.Current == null || SettingsService.Current.intersectionNodes == null)
            return false;

        foreach (var def in SettingsService.Current.intersectionNodes)
        {
            if (def.name == node.typeName)
                return true;
        }
        return false;
    }

    /// <summary>Asymmetric types are never part of an intersection, with anything.</summary>
    public static bool IntersectionAllowed(string typeA, string typeB)
    {
        return !SettingsService.IsAsymmetric(typeA) && !SettingsService.IsAsymmetric(typeB);
    }

    /// <summary>
    /// Would an edge of <paramref name="type"/> from <paramref name="a"/> to <paramref name="b"/>
    /// cross an existing edge where an asymmetric type is involved? Edges touching the new
    /// edge's own nodes (<paramref name="idA"/>, <paramref name="idB"/>, -1 for none) are a
    /// junction, not a crossing. <paramref name="ignore"/> lists edges to leave out, e.g. the
    /// edges of a node being moved.
    /// </summary>
    public static bool CrossesAsymmetric(GraphData graph, Vector2 a, Vector2 b, string type, int idA, int idB,
                                         ICollection<MapEdge> ignore, out MapEdge crossed)
    {
        crossed = null;
        if (graph == null || graph.edges == null) return false;

        Dictionary<int, MapNode> nodeById = null;

        foreach (var e in graph.edges)
        {
            if (e == null || (ignore != null && ignore.Contains(e))) continue;
            if (IntersectionAllowed(type, e.edgeType)) continue;
            if (e.fromNodeId == idA || e.toNodeId == idA || e.fromNodeId == idB || e.toNodeId == idB) continue;

            if (nodeById == null) nodeById = graph.NodesById();
            if (!nodeById.TryGetValue(e.fromNodeId, out MapNode from) || !nodeById.TryGetValue(e.toNodeId, out MapNode to)) continue;
            if (from.isTempNode || to.isTempNode) continue;

            if (GeometryUtil.SegmentsIntersect(a, b, from.position, to.position))
            {
                crossed = e;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Every intersection an asymmetric type takes part in: edges crossing such an edge,
    /// crossing nodes between such types, and intersection nodes defined with such a type.
    /// Returned as readable lines for an error message; empty when the graph is clean.
    /// </summary>
    public static List<string> FindAsymmetricCrossings(GraphData graph)
    {
        List<string> found = new List<string>();
        if (graph == null || graph.nodes == null || graph.edges == null) return found;

        Dictionary<int, MapNode> nodes = new Dictionary<int, MapNode>();
        foreach (var n in graph.nodes) if (n != null) nodes[n.id] = n;

        foreach (var node in graph.nodes)
        {
            if (node == null) continue;

            if (node.isTempNode)
            {
                string t1 = EdgeTypeBetween(graph, node.edge1From, node.edge1To);
                string t2 = EdgeTypeBetween(graph, node.edge2From, node.edge2To);
                if (t1 != null && t2 != null && !IntersectionAllowed(t1, t2))
                    found.Add($"crossing of {t1} and {t2} at ({node.position.x:0}, {node.position.y:0})");
                continue;
            }

            if (SettingsService.Current == null || SettingsService.Current.intersectionNodes == null) continue;
            IntersectionNodeDef def = SettingsService.Current.intersectionNodes.Find(d => d.name == node.typeName);
            if (def != null && !IntersectionAllowed(def.edgeType1, def.edgeType2))
                found.Add($"intersection node \"{def.name}\" ({def.edgeType1} x {def.edgeType2}) at ({node.position.x:0}, {node.position.y:0})");
        }

        // Crossings with no crossing node, e.g. in a hand-edited file
        for (int i = 0; i < graph.edges.Count; i++)
        {
            MapEdge a = graph.edges[i];
            if (a == null || !nodes.ContainsKey(a.fromNodeId) || !nodes.ContainsKey(a.toNodeId)) continue;

            for (int j = i + 1; j < graph.edges.Count; j++)
            {
                MapEdge b = graph.edges[j];
                if (b == null || !nodes.ContainsKey(b.fromNodeId) || !nodes.ContainsKey(b.toNodeId)) continue;
                if (IntersectionAllowed(a.edgeType, b.edgeType)) continue;
                if (a.fromNodeId == b.fromNodeId || a.fromNodeId == b.toNodeId ||
                    a.toNodeId == b.fromNodeId || a.toNodeId == b.toNodeId) continue;

                if (GeometryUtil.SegmentsIntersect(nodes[a.fromNodeId].position, nodes[a.toNodeId].position,
                                  nodes[b.fromNodeId].position, nodes[b.toNodeId].position))
                {
                    string line = $"{a.edgeType} edge crosses {b.edgeType} edge";
                    if (!found.Contains(line)) found.Add(line);
                }
            }
        }

        return found;
    }

    /// <summary>
    /// Does <paramref name="type"/> take part in any intersection in this graph - a crossing node,
    /// an intersection node defined with it, or an edge of it crossing another edge? Used before
    /// a type may be made asymmetric, when the asymmetric flag cannot be relied on yet.
    /// </summary>
    public static bool HasIntersectionsOfType(GraphData graph, string type)
    {
        if (graph == null || graph.nodes == null || graph.edges == null || string.IsNullOrEmpty(type)) return false;

        Dictionary<int, MapNode> nodes = new Dictionary<int, MapNode>();
        foreach (var n in graph.nodes) if (n != null) nodes[n.id] = n;

        foreach (var node in graph.nodes)
        {
            if (node == null) continue;
            if (node.isTempNode && (EdgeTypeBetween(graph, node.edge1From, node.edge1To) == type || EdgeTypeBetween(graph, node.edge2From, node.edge2To) == type))
                return true;

            if (SettingsService.Current == null || SettingsService.Current.intersectionNodes == null) continue;
            IntersectionNodeDef def = SettingsService.Current.intersectionNodes.Find(d => d.name == node.typeName);
            if (def != null && (def.edgeType1 == type || def.edgeType2 == type)) return true;
        }

        foreach (var a in graph.edges)
        {
            if (a == null || a.edgeType != type || !nodes.ContainsKey(a.fromNodeId) || !nodes.ContainsKey(a.toNodeId)) continue;
            foreach (var b in graph.edges)
            {
                if (b == null || b == a || !nodes.ContainsKey(b.fromNodeId) || !nodes.ContainsKey(b.toNodeId)) continue;
                if (a.fromNodeId == b.fromNodeId || a.fromNodeId == b.toNodeId ||
                    a.toNodeId == b.fromNodeId || a.toNodeId == b.toNodeId) continue;

                if (GeometryUtil.SegmentsIntersect(nodes[a.fromNodeId].position, nodes[a.toNodeId].position,
                                  nodes[b.fromNodeId].position, nodes[b.toNodeId].position)) return true;
            }
        }
        return false;
    }

    /// <summary>Type of the edge between nodes <paramref name="a"/> and <paramref name="b"/> in either direction, or null.</summary>
    public static string EdgeTypeBetween(GraphData graph, int a, int b)
    {
        if (graph == null || graph.edges == null) return null;
        MapEdge edge = graph.edges.Find(e => e != null &&
            ((e.fromNodeId == a && e.toNodeId == b) || (e.fromNodeId == b && e.toNodeId == a)));
        return (edge != null) ? edge.edgeType : null;
    }

    /// <summary>
    /// Anchors are placed by the author and must never be moved by the generator: bridges (which
    /// include every node whose type is a defined intersection node) and the corners and stubs
    /// around them. Everything else routes around them, not the other way round.
    /// </summary>
    public static bool IsAnchorNode(MapNode node)
    {
        if (node == null) return false;
        if (node.isBridgeCorner || node.isBridgeStub) return true;
        // Every defined intersection node type also counts as a bridge, so this covers both
        return IsBridgeNode(node);
    }

    /// <summary>
    /// Removes nodes and edges whose type is not defined in the settings, edges left without one
    /// of their nodes, and crossing markers whose edges are gone. Returns the undefined type names
    /// that were found; empty when the graph only uses defined types.
    /// </summary>
    public static HashSet<string> StripUndefinedTypes(GraphData graph)
    {
        HashSet<string> undefinedTypes = new HashSet<string>();
        if (graph == null || graph.nodes == null || graph.edges == null) return undefinedTypes;

        HashSet<string> validNames = new HashSet<string>();
        if (SettingsService.Current != null)
        {
            foreach (var def in SettingsService.Current.edgeTypes)
                validNames.Add(def.name);
            foreach (var def in SettingsService.Current.intersectionNodes)
                validNames.Add(def.name);
        }
        validNames.Add(TempTypeName);

        HashSet<int> nodeIdsToRemove = new HashSet<int>();

        foreach (var node in graph.nodes)
        {
            if (node != null && !node.isTempNode && !validNames.Contains(node.typeName))
            {
                undefinedTypes.Add(node.typeName);
                nodeIdsToRemove.Add(node.id);
            }
        }

        graph.edges.RemoveAll(e =>
        {
            if (e == null) return true;
            if (nodeIdsToRemove.Contains(e.fromNodeId) || nodeIdsToRemove.Contains(e.toNodeId))
                return true;
            if (!validNames.Contains(e.edgeType))
            {
                undefinedTypes.Add(e.edgeType);
                return true;
            }
            return false;
        });

        graph.nodes.RemoveAll(n => n == null || nodeIdsToRemove.Contains(n.id));

        HashSet<int> remainingIds = new HashSet<int>();
        foreach (var n in graph.nodes)
            remainingIds.Add(n.id);

        graph.nodes.RemoveAll(n =>
            n.isTempNode &&
            (!remainingIds.Contains(n.edge1From) ||
             !remainingIds.Contains(n.edge1To)   ||
             !remainingIds.Contains(n.edge2From) ||
             !remainingIds.Contains(n.edge2To)));

        return undefinedTypes;
    }
}
