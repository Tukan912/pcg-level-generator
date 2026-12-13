using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Stage 0 builds a Voronoi cell around every node (<see cref="Build"/>). Stage 1 jitters the nodes
/// inside their cells and turns the editor's crossing markers into real graph nodes
/// (<see cref="RandomizeNodesAndResolveCrossings"/>).
/// </summary>
public class Voronoi
{
    /// <summary>A convex polygon, clipped from the whole map, around one node.</summary>
    public class Cell
    {
        public readonly int nodeId;
        public List<Vector2> points;

        public Cell(int nodeId, float maxX, float maxY)
        {
            this.nodeId = nodeId;
            points = new List<Vector2>
            {
                new Vector2(0, 0),
                new Vector2(maxX, 0),
                new Vector2(maxX, maxY),
                new Vector2(0, maxY)
            };
        }

        /// <summary>Keeps the half of the cell on <paramref name="site"/>'s side of the bisector between it and <paramref name="other"/>.</summary>
        public void CutByBisector(Vector2 site, Vector2 other)
        {
            if (points.Count == 0) return;

            Vector2 midPoint = (site + other) / 2;
            Vector2 normal = site - other;

            float Side(Vector2 pt) => Vector2.Dot(pt - midPoint, normal);

            Vector2 Intersect(Vector2 a, Vector2 b)
            {
                float da = Side(a);
                float db = Side(b);
                if (Mathf.Approximately(da, db)) return a;

                float t = da / (da - db);
                return a + t * (b - a);
            }

            List<Vector2> newPoints = new List<Vector2>();
            int n = points.Count;

            for (int i = 0; i < n; i++)
            {
                Vector2 curr = points[i];
                Vector2 next = points[(i + 1) % n];

                bool currInside = Side(curr) >= 0;
                bool nextInside = Side(next) >= 0;

                if (currInside && nextInside)
                {
                    newPoints.Add(curr);
                }
                else if (currInside)
                {
                    newPoints.Add(curr);
                    newPoints.Add(Intersect(curr, next));
                }
                else if (nextInside)
                {
                    newPoints.Add(Intersect(curr, next));
                }
            }

            points = newPoints;
        }

        /// <summary>Returns <paramref name="desiredPos"/>, or the nearest point on the cell's border when it lies outside.</summary>
        public Vector2 ConstrainPoint(Vector2 desiredPos)
        {
            if (points == null || points.Count == 0) return desiredPos;

            bool isOutside = false;
            Vector2 closestPointOnPerimeter = Vector2.zero;
            float minDistanceSq = float.MaxValue;

            int n = points.Count;
            for (int i = 0; i < n; i++)
            {
                Vector2 curr = points[i];
                Vector2 next = points[(i + 1) % n];

                Vector2 edge = next - curr;
                Vector2 toPoint = desiredPos - curr;
                float cross = edge.x * toPoint.y - edge.y * toPoint.x;

                if (cross < 0) isOutside = true;

                Vector2 closestOnEdge = GeometryUtil.ClosestPointOnSegment(desiredPos, curr, next);
                float distSq = (desiredPos - closestOnEdge).sqrMagnitude;

                if (distSq < minDistanceSq)
                {
                    minDistanceSq = distSq;
                    closestPointOnPerimeter = closestOnEdge;
                }
            }

            return isOutside ? closestPointOnPerimeter : desiredPos;
        }

        /// <summary>Moves from <paramref name="origin"/> towards <paramref name="target"/>, stopping at the cell's border.</summary>
        public Vector2 ConstrainAlongLine(Vector2 origin, Vector2 target)
        {
            if (points == null || points.Count == 0) return target;

            Vector2 safeTarget = target;
            int n = points.Count;

            for (int i = 0; i < n; i++)
            {
                // The old test treated only an exactly zero denominator as parallel
                if (GeometryUtil.SegmentIntersection(origin, target, points[i], points[(i + 1) % n], 0f,
                                                     out Vector2 intersectionPoint, 0f))
                {
                    safeTarget = intersectionPoint;
                    break;
                }
            }
            return ConstrainPoint(safeTarget);
        }
    }

    /// <summary>The cells in node order, for drawing.</summary>
    public readonly List<Cell> cells = new List<Cell>();

    private readonly Dictionary<int, Cell> cellOfNode = new Dictionary<int, Cell>();
    private readonly List<Vector2> sites = new List<Vector2>();
    private readonly float cellSize;

    public Voronoi(GraphData graphData, float cellSize)
    {
        this.cellSize = cellSize;
        float maxX = graphData.gridSizeX * cellSize;
        float maxY = graphData.gridSizeY * cellSize;

        foreach (var node in graphData.nodes)
        {
            Cell cell = new Cell(node.id, maxX, maxY);
            cells.Add(cell);
            cellOfNode[node.id] = cell;
            sites.Add(node.position);
        }
    }

    /// <summary>Clips every cell by the bisectors with all other nodes.</summary>
    public void Build()
    {
        for (int i = 0; i < sites.Count; i++)
        {
            for (int j = 0; j < sites.Count; j++)
            {
                if (i == j) continue;
                cells[i].CutByBisector(sites[i], sites[j]);
            }
        }
    }

    /// <summary>
    /// Stage 1. Jitters every node that is not an anchor inside its cell, then turns the editor's
    /// temp crossing nodes into ordinary nodes: each crossed edge is split at its crossings and
    /// every crossing gets its intersection type.
    /// </summary>
    public void RandomizeNodesAndResolveCrossings(GraphData graphData, float maxMoveRadius)
    {
        List<MapEdge> splitEdges = SplitEdgesAtCrossings(graphData);

        RandomizeNodes(graphData.nodes, splitEdges, maxMoveRadius,
                       graphData.gridSizeX * cellSize, graphData.gridSizeY * cellSize);

        // Read the edge types now, while the original crossing edges still exist
        ResolveCrossingTypes(graphData);

        graphData.edges = splitEdges;
        foreach (var node in graphData.nodes) node.isTempNode = false;
    }

    /// <summary>The graph's edges, each split into pieces at the temp crossing nodes lying on it.</summary>
    private static List<MapEdge> SplitEdgesAtCrossings(GraphData graphData)
    {
        List<MapEdge> splitEdges = new List<MapEdge>();

        foreach (var baseEdge in graphData.edges)
        {
            List<MapNode> nodesOnEdge = graphData.nodes.FindAll(n =>
                n.isTempNode &&
                ((n.edge1From == baseEdge.fromNodeId && n.edge1To == baseEdge.toNodeId) ||
                 (n.edge1From == baseEdge.toNodeId && n.edge1To == baseEdge.fromNodeId) ||
                 (n.edge2From == baseEdge.fromNodeId && n.edge2To == baseEdge.toNodeId) ||
                 (n.edge2From == baseEdge.toNodeId && n.edge2To == baseEdge.fromNodeId))
            );

            if (nodesOnEdge.Count == 0)
            {
                splitEdges.Add(new MapEdge { fromNodeId = baseEdge.fromNodeId, toNodeId = baseEdge.toNodeId, edgeType = baseEdge.edgeType, bankSide = baseEdge.bankSide });
                continue;
            }

            MapNode startNode = graphData.nodes.Find(n => n.id == baseEdge.fromNodeId);
            nodesOnEdge.Sort((a, b) => Vector2.Distance(startNode.position, a.position).CompareTo(Vector2.Distance(startNode.position, b.position)));

            int currentNodeId = baseEdge.fromNodeId;
            foreach (var tNode in nodesOnEdge)
            {
                splitEdges.Add(new MapEdge { fromNodeId = currentNodeId, toNodeId = tNode.id, edgeType = baseEdge.edgeType, bankSide = baseEdge.bankSide });
                currentNodeId = tNode.id;
            }
            splitEdges.Add(new MapEdge { fromNodeId = currentNodeId, toNodeId = baseEdge.toNodeId, edgeType = baseEdge.edgeType, bankSide = baseEdge.bankSide });
        }

        return splitEdges;
    }

    private void RandomizeNodes(List<MapNode> nodes, List<MapEdge> splitEdges, float maxMoveRadius, float maxX, float maxY)
    {
        Dictionary<int, MapNode> nodeById = new Dictionary<int, MapNode>();
        foreach (var n in nodes) nodeById[n.id] = n;

        Dictionary<int, List<MapEdge>> edgesOf = new Dictionary<int, List<MapEdge>>();
        foreach (var e in splitEdges)
        {
            if (!edgesOf.ContainsKey(e.fromNodeId)) edgesOf[e.fromNodeId] = new List<MapEdge>();
            edgesOf[e.fromNodeId].Add(e);
            if (e.toNodeId == e.fromNodeId) continue;
            if (!edgesOf.ContainsKey(e.toNodeId)) edgesOf[e.toNodeId] = new List<MapEdge>();
            edgesOf[e.toNodeId].Add(e);
        }

        foreach (MapNode node in nodes)
        {
            // Author-placed anchors (bridges, defined intersection nodes) stay exactly where
            // they were drawn - the rest of the route adapts to them, not the other way round.
            if (GraphRules.IsAnchorNode(node)) continue;
            if (!cellOfNode.TryGetValue(node.id, out Cell cell)) continue;

            if (node.isTempNode)
            {
                Vector2 randomOffset2D = Random.insideUnitCircle * maxMoveRadius;
                node.position = cell.ConstrainPoint(node.position + randomOffset2D);
                continue;
            }

            bool isOnLeftBorder = Mathf.Approximately(node.position.x, 0f);
            bool isOnRightBorder = Mathf.Approximately(node.position.x, maxX);
            bool isOnBottomBorder = Mathf.Approximately(node.position.y, 0f);
            bool isOnTopBorder = Mathf.Approximately(node.position.y, maxY);

            bool onVerticalBorder = isOnLeftBorder || isOnRightBorder;
            bool onHorizontalBorder = isOnBottomBorder || isOnTopBorder;
            bool isBoundaryNode = onVerticalBorder || onHorizontalBorder;

            // Corners stay put; other border nodes slide along their border
            if (onVerticalBorder && onHorizontalBorder) continue;

            if (!edgesOf.TryGetValue(node.id, out List<MapEdge> connectedEdges)) connectedEdges = new List<MapEdge>();

            Vector2 lineDirection;
            if (isBoundaryNode)
            {
                lineDirection = onVerticalBorder ? new Vector2(0, 1) : new Vector2(1, 0);
            }
            else
            {
                if (connectedEdges.Count == 0)
                {
                    Vector2 randomOffset = Random.insideUnitCircle * maxMoveRadius;
                    node.position = cell.ConstrainPoint(node.position + randomOffset);
                    continue;
                }

                // Interior nodes slide along one of their own edges, so the route keeps its shape
                MapEdge chosenEdge = connectedEdges[Random.Range(0, connectedEdges.Count)];
                int neighborId = (chosenEdge.fromNodeId == node.id) ? chosenEdge.toNodeId : chosenEdge.fromNodeId;
                if (!nodeById.TryGetValue(neighborId, out MapNode neighbor)) continue;

                lineDirection = (neighbor.position - node.position).normalized;
            }

            float randomDistance = Random.Range(-maxMoveRadius, maxMoveRadius);
            Vector2 desiredPosition = node.position + (lineDirection * randomDistance);

            node.position = (isBoundaryNode && connectedEdges.Count <= 1)
                ? cell.ConstrainPoint(desiredPosition)
                : cell.ConstrainAlongLine(node.position, desiredPosition);
        }
    }

    /// <summary>
    /// Crossings become the user's 3x3 intersection prefab when one is defined for the pair - also
    /// for graphs saved before the priority option was removed. The rest take the first edge's type.
    /// </summary>
    private static void ResolveCrossingTypes(GraphData graphData)
    {
        foreach (var node in graphData.nodes)
        {
            if (!node.isTempNode || node.typeName != GraphRules.TempTypeName) continue;

            string type1 = GraphRules.EdgeTypeBetween(graphData, node.edge1From, node.edge1To);
            string type2 = GraphRules.EdgeTypeBetween(graphData, node.edge2From, node.edge2To);
            IntersectionNodeDef def = SettingsService.FindIntersectionForCrossing(type1, type2);

            node.typeName = (def != null) ? def.name : node.priorityTypeName;
        }
    }
}
