using System.Collections.Generic;
using UnityEngine;

public static class BezierSmoothing
{
    public static void SmoothEdges(GraphData graphData)
    {
        if (graphData == null || graphData.nodes.Count == 0 || graphData.edges.Count == 0) return;

        // Build adjacency map: nodeId -> List of connected edges
        Dictionary<int, List<MapEdge>> nodeEdges = new Dictionary<int, List<MapEdge>>();
        foreach (var node in graphData.nodes)
        {
            nodeEdges[node.id] = new List<MapEdge>();
        }

        foreach (var edge in graphData.edges)
        {
            if (nodeEdges.ContainsKey(edge.fromNodeId)) nodeEdges[edge.fromNodeId].Add(edge);
            if (nodeEdges.ContainsKey(edge.toNodeId)) nodeEdges[edge.toNodeId].Add(edge);
        }

        List<MapEdge> originalEdges = new List<MapEdge>(graphData.edges);
        graphData.edges.Clear();

        // Only the original nodes are ever looked up, so the index is built once
        Dictionary<int, MapNode> nodeById = graphData.NodesById();
        int nextId = graphData.GetNextAvailableId();

        // Process each macro-edge: keep existing node positions FIXED and sample Cubic Bezier sub-nodes between them
        foreach (var baseEdge in originalEdges)
        {
            if (!nodeById.TryGetValue(baseEdge.fromNodeId, out MapNode fromNode) ||
                !nodeById.TryGetValue(baseEdge.toNodeId, out MapNode toNode)) continue;

            Vector2 p0 = fromNode.position; // Fixed start node
            Vector2 p3 = toNode.position;   // Fixed end node

            Vector2 prevPos = GetNeighborPosition(fromNode, toNode, nodeEdges, nodeById);
            Vector2 nextPos = GetNeighborPosition(toNode, fromNode, nodeEdges, nodeById);

            float segLength = Vector2.Distance(p0, p3);

            // Compute Cubic Bezier control points P1 and P2 based on smooth neighbor tangents
            Vector2 tangentStart = (p3 - prevPos).normalized;
            Vector2 tangentEnd = (nextPos - p0).normalized;

            Vector2 p1 = p0 + tangentStart * (segLength * 0.25f);
            Vector2 p2 = p3 - tangentEnd * (segLength * 0.25f);

            // One new node at the curve's midpoint; p0 and p3 stay where they are.
            // Cubic Bezier: B(t) = (1-t)^3 * P0 + 3(1-t)^2 * t * P1 + 3(1-t) * t^2 * P2 + t^3 * P3
            const float t = 0.5f;
            const float u = 1.0f - t;
            Vector2 bezierPoint = (u * u * u * p0) + (3.0f * u * u * t * p1) + (3.0f * u * t * t * p2) + (t * t * t * p3);

            MapNode subNode = new MapNode
            {
                id = nextId++,
                position = bezierPoint,
                typeName = baseEdge.edgeType,
                isTempNode = false,
                bankSide = baseEdge.bankSide
            };
            graphData.nodes.Add(subNode);

            graphData.edges.Add(new MapEdge
            {
                fromNodeId = fromNode.id,
                toNodeId = subNode.id,
                edgeType = baseEdge.edgeType,
                bankSide = baseEdge.bankSide
            });

            graphData.edges.Add(new MapEdge
            {
                fromNodeId = subNode.id,
                toNodeId = toNode.id,
                edgeType = baseEdge.edgeType,
                bankSide = baseEdge.bankSide
            });
        }
    }

    private static Vector2 GetNeighborPosition(MapNode targetNode, MapNode otherNode, Dictionary<int, List<MapEdge>> nodeEdges, Dictionary<int, MapNode> nodeById)
    {
        if (!nodeEdges.ContainsKey(targetNode.id)) return targetNode.position;

        List<MapEdge> connected = nodeEdges[targetNode.id];
        foreach (var edge in connected)
        {
            int neighborId = (edge.fromNodeId == targetNode.id) ? edge.toNodeId : edge.fromNodeId;
            if (neighborId != otherNode.id)
            {
                if (nodeById.TryGetValue(neighborId, out MapNode neighbor)) return neighbor.position;
            }
        }

        // Fallback: reflect otherNode across targetNode
        return targetNode.position + (targetNode.position - otherNode.position);
    }
}
