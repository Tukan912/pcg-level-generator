using System;
using System.Collections.Generic;
using UnityEngine;
using Dir = EdgeRasterizer.Dir;

public static class CellDisambiguation
{
    /// <summary>Nodes moved by this stage are kept this many world units inside the map border.</summary>
    public const float BorderInset = 2f;

    private const int MaxSeparationPasses = 8;
    private const int MaxUncrossPasses = 4;
    private const int MaxExcursionPasses = 4;

    // How far past the face a snapped node lands, as a fraction of a cell
    private const float ExcursionSnapMargin = 0.2f;

    // A dip over a grid line no deeper than this (fraction of a cell) is treated as noise, even
    // when it spans several cells. Deeper ones are left alone as genuine meanders.
    private const float ShallowExcursionDepth = 0.5f;
    private const int MaxExcursionRun = 4;

    private static readonly Dir[] Faces = { Dir.North, Dir.East, Dir.South, Dir.West };

    /// <summary>
    /// Nudges individual colliding nodes so no non-exempt grid cell has more
    /// than one node. If a node can't be nudged safely, it gets deleted and
    /// its neighbors are reconnected. Then separates edges so no cell carries
    /// two unrelated edges, removes crossings the author did not ask for, and
    /// straightens lines that dip into a cell and leave it through the same face.
    /// Returns true when anything changed.
    /// </summary>
    public static bool EnforceOnePerCell(GraphData graphData, float cellSize)
    {
        if (graphData == null || graphData.nodes == null || graphData.nodes.Count == 0) return false;

        float cSize = (cellSize > 0f) ? cellSize : GenerationDefaults.CellSize;
        int gridW = GenerationDefaults.GridWidth(graphData);
        int gridH = GenerationDefaults.GridHeight(graphData);
        float maxX = gridW * cSize;
        float maxY = gridH * cSize;
        bool didChange = false;

        // ---------- helpers ----------

        bool OnBorder(Vector2 pos)
        {
            return pos.x <= 1f || pos.x >= maxX - 1f ||
                   pos.y <= 1f || pos.y >= maxY - 1f;
        }

        // ---------- 1. build adjacency & mark junctions ----------

        Dictionary<int, List<MapEdge>> nodeEdges = new Dictionary<int, List<MapEdge>>();
        foreach (var n in graphData.nodes) nodeEdges[n.id] = new List<MapEdge>();
        foreach (var e in graphData.edges)
        {
            if (nodeEdges.ContainsKey(e.fromNodeId)) nodeEdges[e.fromNodeId].Add(e);
            if (nodeEdges.ContainsKey(e.toNodeId))   nodeEdges[e.toNodeId].Add(e);
        }

        HashSet<Vector2Int> exemptCells = new HashSet<Vector2Int>();
        HashSet<int> frozenIds = new HashSet<int>();

        foreach (var node in graphData.nodes)
        {
            var conn = nodeEdges[node.id];
            HashSet<string> types = new HashSet<string>();
            foreach (var e in conn) types.Add(e.edgeType);

            // Author anchors are frozen and their cell is exempt: a bridge is *meant* to carry
            // a path and a river at once, so it must not be pulled apart or moved.
            bool isAnchor = GraphRules.IsAnchorNode(node);
            bool isJunction = conn.Count >= 3 || types.Count >= 2 || isAnchor;
            bool isEndpoint = conn.Count <= 1;
            if (isJunction || isEndpoint || OnBorder(node.position))
            {
                frozenIds.Add(node.id);
                Vector2Int c = GeometryUtil.CellOf(node.position, cSize);

                // Bridge corners and stubs own only their cell. Exempting their neighbourhood would
                // hide the ring around the prefab, where a river and a path must never share a cell.
                int reach = (node.isBridgeCorner || node.isBridgeStub) ? 0 : 1;
                for (int dx = -reach; dx <= reach; dx++)
                    for (int dy = -reach; dy <= reach; dy++)
                        exemptCells.Add(new Vector2Int(c.x + dx, c.y + dy));
            }
        }

        // Bridge prefabs cover their whole 3x3 footprint: no node may be moved into it. Once the
        // banks are routed into the prefab, the ring of stubs around it is off limits too.
        int ring = GraphRules.BridgeFootprintHalf + 1;

        List<Vector2Int> routedBridges = new List<Vector2Int>();
        HashSet<Vector2Int> footprintCells = new HashSet<Vector2Int>();
        HashSet<Vector2Int> blockedCells = new HashSet<Vector2Int>();
        foreach (var node in graphData.nodes)
        {
            if (!GraphRules.IsBridgeNode(node)) continue;
            Vector2Int c = GeometryUtil.CellOf(node.position, cSize);

            bool routed = graphData.nodes.Exists(n => n.isBridgeCorner && GraphRules.IsInBridgeFootprint(GeometryUtil.CellOf(n.position, cSize), c));
            if (routed) routedBridges.Add(c);

            int reach = routed ? ring : GraphRules.BridgeFootprintHalf;
            for (int dx = -reach; dx <= reach; dx++)
                for (int dy = -reach; dy <= reach; dy++)
                    blockedCells.Add(new Vector2Int(c.x + dx, c.y + dy));

            for (int dx = -GraphRules.BridgeFootprintHalf; dx <= GraphRules.BridgeFootprintHalf; dx++)
                for (int dy = -GraphRules.BridgeFootprintHalf; dy <= GraphRules.BridgeFootprintHalf; dy++)
                    footprintCells.Add(new Vector2Int(c.x + dx, c.y + dy));
        }

        // In that ring only the stubs may carry an edge: anything else passing through is cutting
        // the corner of the prefab, usually straight into the other type's bank.
        HashSet<Vector2Int> stubCells = new HashSet<Vector2Int>();
        foreach (var node in graphData.nodes)
            if (node.isBridgeStub) stubCells.Add(GeometryUtil.CellOf(node.position, cSize));

        HashSet<Vector2Int> reservedCells = new HashSet<Vector2Int>();
        foreach (var b in routedBridges)
        {
            for (int dx = -ring; dx <= ring; dx++)
            {
                for (int dy = -ring; dy <= ring; dy++)
                {
                    if (Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy)) != ring) continue;
                    Vector2Int c = new Vector2Int(b.x + dx, b.y + dy);
                    if (!stubCells.Contains(c) && !footprintCells.Contains(c)) reservedCells.Add(c);
                }
            }
        }

        // ---------- 2. node dict ----------

        Dictionary<int, MapNode> nodeDict = new Dictionary<int, MapNode>();
        foreach (var n in graphData.nodes) nodeDict[n.id] = n;

        // ---------- 3. build cell occupancy ----------

        Dictionary<Vector2Int, List<MapNode>> cellMap = new Dictionary<Vector2Int, List<MapNode>>();
        foreach (var n in graphData.nodes)
        {
            Vector2Int c = GeometryUtil.CellOf(n.position, cSize);
            if (!cellMap.ContainsKey(c)) cellMap[c] = new List<MapNode>();
            cellMap[c].Add(n);
        }

        // ---------- 4. collect collisions ----------

        List<(Vector2Int cell, MapNode target)> collisions = new List<(Vector2Int, MapNode)>();

        foreach (var kvp in cellMap)
        {
            if (exemptCells.Contains(kvp.Key)) continue;
            if (kvp.Value.Count <= 1) continue;

            for (int i = 1; i < kvp.Value.Count; i++)
            {
                MapNode target = kvp.Value[i];
                if (frozenIds.Contains(target.id)) continue;
                collisions.Add((kvp.Key, target));
            }
        }

        // ---------- 5. resolve: try nudge first, delete if impossible ----------

        List<MapNode> nodesToDelete = new List<MapNode>();

        foreach (var (cell, target) in collisions)
        {
            // recheck — a previous nudge may have resolved this
            Vector2Int currentCell = GeometryUtil.CellOf(target.position, cSize);
            if (cellMap.ContainsKey(currentCell) && cellMap[currentCell].Count <= 1) continue;

            List<MapEdge> adjEdges = nodeEdges.ContainsKey(target.id) ? nodeEdges[target.id] : new List<MapEdge>();

            Vector2 tangent = LocalTangent(target, adjEdges, nodeDict);
            Vector2 perpL = new Vector2(-tangent.y, tangent.x);

            // try nudging in 4 directions at decreasing distances
            bool moved = false;
            float[] nudgeAmounts = { cSize * 0.4f, cSize * 0.3f, cSize * 0.2f };

            foreach (float nudge in nudgeAmounts)
            {
                if (moved) break;

                Vector2[] candidates = {
                    target.position + perpL * nudge,
                    target.position - perpL * nudge,
                    target.position + tangent * nudge,
                    target.position - tangent * nudge,
                };

                foreach (Vector2 cand in candidates)
                {
                    if (moved) break;

                    Vector2 newPos = new Vector2(
                        Mathf.Clamp(cand.x, BorderInset, maxX - BorderInset),
                        Mathf.Clamp(cand.y, BorderInset, maxY - BorderInset)
                    );

                    Vector2Int newCell = GeometryUtil.CellOf(newPos, cSize);
                    if (newCell == currentCell) continue;
                    if (exemptCells.Contains(newCell)) continue;
                    if (blockedCells.Contains(newCell)) continue;
                    if (cellMap.ContainsKey(newCell) && cellMap[newCell].Count > 0) continue;

                    // check it won't create edge crossings
                    if (WouldCreateIntersection(target.id, newPos, adjEdges, graphData.edges, nodeDict))
                        continue;

                    // commit the move
                    target.position = newPos;

                    if (cellMap.ContainsKey(currentCell)) cellMap[currentCell].Remove(target);
                    if (!cellMap.ContainsKey(newCell)) cellMap[newCell] = new List<MapNode>();
                    cellMap[newCell].Add(target);

                    moved = true;
                    didChange = true;
                }
            }

            // if nudge failed, mark for deletion
            if (!moved)
            {
                nodesToDelete.Add(target);
            }
        }

        // ---------- 6. delete nodes that couldn't be nudged, reconnect neighbors ----------

        foreach (var doomed in nodesToDelete)
        {
            List<MapEdge> adjEdges = graphData.edges.FindAll(e => e.fromNodeId == doomed.id || e.toNodeId == doomed.id);

            // collect neighbor IDs
            List<int> neighborIds = new List<int>();
            foreach (var e in adjEdges)
            {
                int otherId = (e.fromNodeId == doomed.id) ? e.toNodeId : e.fromNodeId;
                if (otherId != doomed.id && !neighborIds.Contains(otherId))
                    neighborIds.Add(otherId);
            }

            // remove all edges touching this node
            graphData.edges.RemoveAll(e => e.fromNodeId == doomed.id || e.toNodeId == doomed.id);

            // A node in the middle of a chain keeps the chain's stored direction (a -> x -> b
            // becomes a -> b): asymmetric edges and bank tiles read their side from it.
            if (neighborIds.Count == 2 && adjEdges.Count == 2)
            {
                MapEdge first = adjEdges[0];
                int firstOther = (first.fromNodeId == doomed.id) ? first.toNodeId : first.fromNodeId;
                if (first.toNodeId != doomed.id && neighborIds[0] == firstOther)
                    neighborIds.Reverse();
            }

            // reconnect neighbors in a chain (first -> second, second -> third, etc.)
            for (int i = 0; i < neighborIds.Count - 1; i++)
            {
                // only add if this edge doesn't already exist
                int fromId = neighborIds[i];
                int toId = neighborIds[i + 1];
                bool exists = graphData.edges.Exists(e =>
                    (e.fromNodeId == fromId && e.toNodeId == toId) ||
                    (e.fromNodeId == toId && e.toNodeId == fromId));

                if (!exists)
                {
                    MapEdge template = (adjEdges.Count > 0) ? adjEdges[0] : null;
                    graphData.edges.Add(new MapEdge
                    {
                        fromNodeId = fromId,
                        toNodeId = toId,
                        edgeType = (template != null) ? template.edgeType : "",
                        bankSide = (template != null) ? template.bankSide : BankSide.None
                    });
                }
            }

            // remove the node
            graphData.nodes.Remove(doomed);

            // update cell map
            Vector2Int dc = GeometryUtil.CellOf(doomed.position, cSize);
            if (cellMap.ContainsKey(dc)) cellMap[dc].Remove(doomed);

            didChange = true;
        }

        // ---------- 7. one edge per cell, and no unrequested crossings ----------

        if (StraightenBridgeApproaches(graphData, cSize, gridW, gridH, blockedCells, reservedCells)) didChange = true;
        if (SeparateEdges(graphData, cSize, gridW, gridH, maxX, maxY, frozenIds, exemptCells, blockedCells, reservedCells)) didChange = true;
        if (SeparateOverlappingChannels(graphData, cSize, maxX, maxY, frozenIds, blockedCells)) didChange = true;
        if (UncrossEdges(graphData, cSize, maxX, maxY, frozenIds, blockedCells)) didChange = true;

        // ---------- 8. no line enters and leaves a cell through the same face ----------

        if (RemoveSameFaceExcursions(graphData, cSize, gridW, gridH, maxX, maxY, frozenIds, exemptCells, blockedCells, reservedCells)) didChange = true;

        return didChange;
    }

    // ================= bridge approaches =================

    /// <summary>
    /// Makes every bank leave its bridge stub straight for one more cell when it would otherwise
    /// turn at once and cut through the ring around the prefab. Two banks of different types
    /// turning into the same quadrant both clip the cell diagonally outside the corner between
    /// their stubs; a lead node one cell further out along the stub's axis keeps each in its own
    /// row or column. Idempotent: once the stub-lead segment is straight it no longer triggers.
    /// </summary>
    private static bool StraightenBridgeApproaches(GraphData g, float cSize, int gw, int gh,
                                                   HashSet<Vector2Int> blockedCells, HashSet<Vector2Int> reservedCells)
    {
        if (reservedCells.Count == 0) return false;

        Dictionary<int, MapNode> nodes = new Dictionary<int, MapNode>();
        HashSet<Vector2Int> occupied = new HashSet<Vector2Int>();
        foreach (var n in g.nodes)
        {
            nodes[n.id] = n;
            occupied.Add(GeometryUtil.CellOf(n.position, cSize));
        }

        int nextId = g.GetNextAvailableId();
        int added = 0;

        foreach (var stub in new List<MapNode>(g.nodes))
        {
            if (!stub.isBridgeStub) continue;

            MapNode corner = null;
            MapNode next = null;
            MapEdge outer = null;
            foreach (var e in g.edges)
            {
                if (e.fromNodeId != stub.id && e.toNodeId != stub.id) continue;
                int otherId = (e.fromNodeId == stub.id) ? e.toNodeId : e.fromNodeId;
                if (!nodes.TryGetValue(otherId, out MapNode other)) continue;

                if (other.isBridgeCorner) corner = other;
                else if (!other.isBridgeStub && outer == null) { outer = e; next = other; }
            }
            if (corner == null || outer == null) continue;

            bool cutsRing = false;
            foreach (var c in EdgeRasterizer.TraceCells(stub.position, next.position, cSize, gw, gh))
            {
                if (reservedCells.Contains(c)) { cutsRing = true; break; }
            }
            if (!cutsRing) continue;

            Vector2 d = stub.position - corner.position;
            Vector2 outward = (Mathf.Abs(d.x) >= Mathf.Abs(d.y))
                ? new Vector2(Mathf.Sign(d.x), 0f)
                : new Vector2(0f, Mathf.Sign(d.y));

            // No room to go straight first: the next waypoint is barely further out than the stub
            if (Vector2.Dot(next.position - stub.position, outward) <= cSize) continue;

            Vector2 leadPos = stub.position + outward * cSize;
            if (leadPos.x <= 0f || leadPos.y <= 0f || leadPos.x >= gw * cSize || leadPos.y >= gh * cSize) continue;

            Vector2Int leadCell = GeometryUtil.CellOf(leadPos, cSize);
            if (blockedCells.Contains(leadCell) || reservedCells.Contains(leadCell) || occupied.Contains(leadCell)) continue;

            MapNode lead = new MapNode
            {
                id = nextId,
                position = leadPos,
                typeName = outer.edgeType,
                isTempNode = false,
                bankSide = outer.bankSide
            };

            int crossBefore = CountCrossingsFor(new List<MapEdge> { outer }, g, nodes);

            // Keep the stored direction of the chain: stub -> next becomes stub -> lead -> next
            bool outgoing = outer.fromNodeId == stub.id;
            MapEdge leadToNext = new MapEdge
            {
                fromNodeId = outgoing ? lead.id : next.id,
                toNodeId = outgoing ? next.id : lead.id,
                edgeType = outer.edgeType,
                bankSide = outer.bankSide
            };

            g.nodes.Add(lead);
            nodes[lead.id] = lead;
            g.edges.Add(leadToNext);
            if (outgoing) outer.toNodeId = lead.id;
            else outer.fromNodeId = lead.id;

            // Going straight first must not run the bank into another edge
            if (CountCrossingsFor(new List<MapEdge> { outer, leadToNext }, g, nodes) > crossBefore)
            {
                if (outgoing) outer.toNodeId = next.id;
                else outer.fromNodeId = next.id;
                g.edges.Remove(leadToNext);
                g.nodes.Remove(lead);
                nodes.Remove(lead.id);
                continue;
            }

            nextId++;
            occupied.Add(leadCell);
            added++;
        }

        if (added > 0) PcgLog.Info(PcgLog.CellDisambiguation, $"Straightened {added} bridge approach(es).");
        return added > 0;
    }

    // ================= edge separation =================

    /// <summary>
    /// Occupancy index mapping edges to the cells they run through and back again,
    /// kept in sync as nodes move so every candidate move can be scored and rolled back.
    /// </summary>
    private class EdgeGrid
    {
        public Dictionary<int, MapNode> nodes = new Dictionary<int, MapNode>();
        public Dictionary<int, List<MapEdge>> incident = new Dictionary<int, List<MapEdge>>();
        public Dictionary<MapEdge, HashSet<Vector2Int>> edgeCells = new Dictionary<MapEdge, HashSet<Vector2Int>>();
        public Dictionary<Vector2Int, List<MapEdge>> cellEdges = new Dictionary<Vector2Int, List<MapEdge>>();
        public HashSet<Vector2Int> exempt;
        public HashSet<Vector2Int> blocked;
        public HashSet<Vector2Int> reserved;
        public float cSize;
        public int gw, gh;

        public bool Valid(MapEdge e) =>
            e != null && nodes.ContainsKey(e.fromNodeId) && nodes.ContainsKey(e.toNodeId);

        public void Attach(MapEdge e)
        {
            if (!Valid(e)) return;
            HashSet<Vector2Int> cells = EdgeRasterizer.TraceCells(
                nodes[e.fromNodeId].position, nodes[e.toNodeId].position, cSize, gw, gh);

            edgeCells[e] = cells;
            foreach (var c in cells)
            {
                if (!cellEdges.ContainsKey(c)) cellEdges[c] = new List<MapEdge>();
                cellEdges[c].Add(e);
            }
        }

        public void Detach(MapEdge e)
        {
            if (!edgeCells.ContainsKey(e)) return;
            foreach (var c in edgeCells[e])
                if (cellEdges.ContainsKey(c)) cellEdges[c].Remove(e);
            edgeCells.Remove(e);
        }

        public bool Conflicted(Vector2Int c)
        {
            if (!cellEdges.ContainsKey(c)) return false;

            List<MapEdge> l = cellEdges[c];
            if (reserved.Contains(c) && l.Count > 0) return true;
            if (exempt.Contains(c)) return false;

            for (int i = 0; i < l.Count; i++)
                for (int j = i + 1; j < l.Count; j++)
                    if (!SharesNode(l[i], l[j])) return true;
            return false;
        }

        public Vector2Int CellAt(Vector2 pos) => GeometryUtil.CellOf(pos, cSize);

        public bool IsBlocked(Vector2 pos)
        {
            return blocked.Contains(GeometryUtil.CellOf(pos, cSize));
        }

        public int CountConflicts(IEnumerable<Vector2Int> cells)
        {
            int n = 0;
            foreach (var c in cells) if (Conflicted(c)) n++;
            return n;
        }
    }

    private static EdgeGrid BuildEdgeGrid(GraphData g, float cSize, int gw, int gh,
                                          HashSet<Vector2Int> exemptCells, HashSet<Vector2Int> blockedCells,
                                          HashSet<Vector2Int> reservedCells)
    {
        EdgeGrid grid = new EdgeGrid
        {
            exempt = exemptCells, blocked = blockedCells, reserved = reservedCells,
            cSize = cSize, gw = gw, gh = gh
        };
        foreach (var n in g.nodes) { grid.nodes[n.id] = n; grid.incident[n.id] = new List<MapEdge>(); }
        foreach (var e in g.edges)
        {
            if (grid.incident.ContainsKey(e.fromNodeId)) grid.incident[e.fromNodeId].Add(e);
            if (grid.incident.ContainsKey(e.toNodeId)) grid.incident[e.toNodeId].Add(e);
        }
        foreach (var e in g.edges) grid.Attach(e);
        return grid;
    }

    private static bool SeparateEdges(GraphData g, float cSize, int gw, int gh,
                                      float maxX, float maxY,
                                      HashSet<int> frozenIds, HashSet<Vector2Int> exemptCells, HashSet<Vector2Int> blockedCells,
                                      HashSet<Vector2Int> reservedCells)
    {
        EdgeGrid grid = BuildEdgeGrid(g, cSize, gw, gh, exemptCells, blockedCells, reservedCells);

        bool changed = false;

        for (int pass = 0; pass < MaxSeparationPasses; pass++)
        {
            List<Vector2Int> bad = new List<Vector2Int>();
            foreach (var c in grid.cellEdges.Keys) if (grid.Conflicted(c)) bad.Add(c);
            if (bad.Count == 0) break;

            bool progressed = false;
            foreach (var cell in bad)
            {
                if (!grid.Conflicted(cell)) continue;

                // Try the endpoints of the edges sharing this cell, movable ones only.
                List<int> candidates = new List<int>();
                foreach (var e in grid.cellEdges[cell])
                {
                    if (!candidates.Contains(e.fromNodeId)) candidates.Add(e.fromNodeId);
                    if (!candidates.Contains(e.toNodeId)) candidates.Add(e.toNodeId);
                }

                foreach (int id in candidates)
                {
                    // A single node first; if that cannot help, shift a whole run of the chain.
                    // Two roads running parallel one cell apart cannot be separated node by node -
                    // moving one node just makes a zigzag, which scores no better and gets rolled back.
                    if (TryRelocate(grid, g, id, cSize, maxX, maxY, frozenIds) ||
                        TryRelocateRun(grid, g, id, cSize, maxX, maxY, frozenIds))
                    {
                        progressed = true;
                        changed = true;
                        break;
                    }
                }
            }

            if (!progressed) break;
        }

        return changed;
    }

    /// <summary>
    /// Moves one node if that strictly reduces the number of conflicting cells around it.
    /// Every candidate is applied, scored against the live occupancy index, and rolled back
    /// unless it actually helped — an unverified nudge usually leaves the edge in the same cell.
    /// </summary>
    private static bool TryRelocate(EdgeGrid grid, GraphData g, int nodeId,
                                    float cSize, float maxX, float maxY, HashSet<int> frozenIds)
    {
        if (frozenIds.Contains(nodeId) || !grid.nodes.ContainsKey(nodeId)) return false;

        MapNode node = grid.nodes[nodeId];
        List<MapEdge> adj = TracedEdgesOf(grid, new[] { nodeId });
        if (adj.Count == 0) return false;

        HashSet<Vector2Int> scope = CellsOf(grid, adj);

        int before = grid.CountConflicts(scope);
        if (before == 0) return false;

        // Compare crossings before and after rather than demanding zero: a node that already
        // sits in a crossing would otherwise be frozen out of every candidate move.
        int crossBefore = CountCrossingsFor(adj, g, grid.nodes);

        Vector2 origin = node.position;
        Vector2 tangent = LocalTangent(node, adj, grid.nodes);
        Vector2 perp = new Vector2(-tangent.y, tangent.x);

        // A cell conflict needs at least a whole cell of travel to clear; sub-cell nudges are futile.
        float[] amounts = { cSize * 0.7f, cSize * 1.0f, cSize * 1.5f, cSize * 2.0f };
        Vector2[] dirs = { perp, -perp, tangent, -tangent };

        IEnumerable<Vector2[]> Candidates()
        {
            foreach (float amt in amounts)
            {
                foreach (Vector2 dir in dirs)
                {
                    Vector2 cand = ClampInside(origin + dir * amt, maxX, maxY);
                    if (Vector2.Distance(cand, origin) < cSize * 0.3f) continue;
                    if (grid.IsBlocked(cand)) continue;
                    yield return new[] { cand };
                }
            }
        }

        bool Accept() => grid.CountConflicts(CellsOf(grid, adj, scope)) < before &&
                         CountCrossingsFor(adj, g, grid.nodes) <= crossBefore;

        return TryPositions(new[] { node }, Candidates(), Accept, grid, adj);
    }

    /// <summary>
    /// Collects the node plus up to <paramref name="reach"/> movable chain neighbours on each
    /// side, walking only through degree-2 nodes so the run stays within one strand.
    /// </summary>
    private static List<int> CollectRun(EdgeGrid grid, int nodeId, HashSet<int> frozenIds, int reach)
    {
        List<int> before = new List<int>();
        List<int> after = new List<int>();

        for (int side = 0; side < 2; side++)
        {
            int prev = nodeId;
            int curr = -1;

            List<MapEdge> start = grid.incident[nodeId];
            List<int> firstHop = new List<int>();
            foreach (var e in start)
            {
                if (!grid.Valid(e)) continue;
                int other = (e.fromNodeId == nodeId) ? e.toNodeId : e.fromNodeId;
                if (other != nodeId && !firstHop.Contains(other)) firstHop.Add(other);
            }
            if (side >= firstHop.Count) continue;
            curr = firstHop[side];

            for (int step = 0; step < reach; step++)
            {
                if (curr < 0 || frozenIds.Contains(curr) || !grid.nodes.ContainsKey(curr)) break;

                if (side == 0) before.Insert(0, curr); else after.Add(curr);

                List<int> neigh = new List<int>();
                foreach (var e in grid.incident[curr])
                {
                    if (!grid.Valid(e)) continue;
                    int other = (e.fromNodeId == curr) ? e.toNodeId : e.fromNodeId;
                    if (other != curr && !neigh.Contains(other)) neigh.Add(other);
                }
                if (neigh.Count != 2) break;

                int next = (neigh[0] == prev) ? neigh[1] : neigh[0];
                prev = curr;
                curr = next;
            }
        }

        List<int> run = new List<int>(before);
        run.Add(nodeId);
        run.AddRange(after);
        return run;
    }

    /// <summary>
    /// Shifts a short run of the chain sideways as one piece, tapering to zero at both ends so
    /// the strand stays smooth. This is what separates two roads travelling parallel.
    /// </summary>
    private static bool TryRelocateRun(EdgeGrid grid, GraphData g, int nodeId,
                                       float cSize, float maxX, float maxY, HashSet<int> frozenIds)
    {
        if (frozenIds.Contains(nodeId) || !grid.nodes.ContainsKey(nodeId)) return false;

        List<int> run = CollectRun(grid, nodeId, frozenIds, 2);
        if (run.Count < 2) return false;

        List<MapEdge> affected = TracedEdgesOf(grid, run);
        if (affected.Count == 0) return false;

        HashSet<Vector2Int> scope = CellsOf(grid, affected);

        int before = grid.CountConflicts(scope);
        if (before == 0) return false;
        int crossBefore = CountCrossingsFor(affected, g, grid.nodes);

        List<MapNode> moved = run.ConvertAll(id => grid.nodes[id]);
        Vector2[] origins = moved.ConvertAll(n => n.position).ToArray();

        Vector2 axis = (origins[run.Count - 1] - origins[0]);
        if (axis.sqrMagnitude < 0.01f) return false;
        axis = axis.normalized;
        Vector2 perp = new Vector2(-axis.y, axis.x);

        float centre = (run.Count - 1) * 0.5f;
        float[] amounts = { cSize * 0.8f, cSize * 1.2f, cSize * 1.8f };

        // Shifted sideways, tapering to zero at both ends of the run
        IEnumerable<Vector2[]> Candidates()
        {
            foreach (float amt in amounts)
            {
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    Vector2[] positions = new Vector2[run.Count];
                    for (int i = 0; i < run.Count; i++)
                    {
                        float taper = 1f - Mathf.Abs(i - centre) / (centre + 1f);
                        positions[i] = ClampInside(origins[i] + perp * (sign * amt * taper), maxX, maxY);
                    }
                    yield return positions;
                }
            }
        }

        bool Accept() => !moved.Exists(n => grid.IsBlocked(n.position)) &&
                         grid.CountConflicts(CellsOf(grid, affected, scope)) < before &&
                         CountCrossingsFor(affected, g, grid.nodes) <= crossBefore;

        return TryPositions(moved, Candidates(), Accept, grid, affected);
    }

    // ================= overlapping channels =================

    /// <summary>
    /// Two splitting objects running side by side can end up with interleaved banks: a bank node of
    /// one lies inside the other's channel (the strip between its left and right bank) while the
    /// bank lines barely or never cross, so crossing removal does not see it. Moves such a node out
    /// together with its partner on the opposite bank, by the same vector, so the channel keeps its
    /// width instead of pinching shut.
    /// </summary>
    private static bool SeparateOverlappingChannels(GraphData g, float cSize, float maxX, float maxY,
                                                    HashSet<int> frozenIds, HashSet<Vector2Int> blockedCells)
    {
        const int MaxPasses = 3;

        Dictionary<int, MapNode> nodes = new Dictionary<int, MapNode>();
        foreach (var n in g.nodes) nodes[n.id] = n;

        // Objects: banks connected through bank edges and left/right partners. Bridge corners would
        // join a path and a river that cross there on purpose, so they are left out.
        DisjointSet objects = new DisjointSet();

        foreach (var e in g.edges)
        {
            if (e.bankSide == BankSide.None) continue;
            if (!nodes.TryGetValue(e.fromNodeId, out MapNode a) || !nodes.TryGetValue(e.toNodeId, out MapNode b)) continue;
            if (a.isBridgeCorner || b.isBridgeCorner) continue;
            objects.Union(a.id, b.id);
        }
        foreach (var n in g.nodes)
        {
            if (n.bankPartnerId >= 0 && nodes.ContainsKey(n.bankPartnerId)) objects.Union(n.id, n.bankPartnerId);
        }

        // Channel strips: each left bank segment with the right bank segment opposite it
        List<(int obj, int[] ids)> strips = new List<(int, int[])>();
        foreach (var e in g.edges)
        {
            if (e.bankSide != BankSide.Left) continue;
            if (!nodes.TryGetValue(e.fromNodeId, out MapNode a) || !nodes.TryGetValue(e.toNodeId, out MapNode b)) continue;
            if (!nodes.ContainsKey(a.bankPartnerId) || !nodes.ContainsKey(b.bankPartnerId)) continue;
            strips.Add((objects.Find(a.id), new[] { a.id, b.id, b.bankPartnerId, a.bankPartnerId }));
        }
        if (strips.Count == 0) return false;

        Vector2[] quad = new Vector2[4];
        bool InsideForeignStrip(MapNode n, out Vector2 stripCentre)
        {
            stripCentre = Vector2.zero;
            int own = objects.Find(n.id);
            foreach (var (obj, ids) in strips)
            {
                if (obj == own) continue;
                for (int i = 0; i < 4; i++) quad[i] = nodes[ids[i]].position;
                if (!GeometryUtil.PointInPolygon(n.position, quad)) continue;

                stripCentre = (quad[0] + quad[1] + quad[2] + quad[3]) * 0.25f;
                return true;
            }
            return false;
        }

        float[] amounts = { cSize * 0.5f, cSize * 1.0f, cSize * 1.5f, cSize * 2.0f };
        int movedCount = 0;

        Dictionary<int, List<MapEdge>> incident = IncidentEdges(g);

        for (int pass = 0; pass < MaxPasses; pass++)
        {
            bool progressed = false;

            foreach (var node in g.nodes)
            {
                if (node.bankSide == BankSide.None || frozenIds.Contains(node.id)) continue;
                if (!nodes.TryGetValue(node.bankPartnerId, out MapNode partner) || frozenIds.Contains(partner.id)) continue;
                if (!InsideForeignStrip(node, out Vector2 stripCentre)) continue;

                Vector2 dir = node.position - stripCentre;
                if (dir.sqrMagnitude < 0.0001f) continue;
                dir.Normalize();

                // Edges of either bank node, each once (they are only counted, so order does not matter)
                List<MapEdge> adj = new List<MapEdge>();
                if (incident.TryGetValue(node.id, out List<MapEdge> ofNode)) adj.AddRange(ofNode);
                if (incident.TryGetValue(partner.id, out List<MapEdge> ofPartner))
                    foreach (var e in ofPartner) if (!adj.Contains(e)) adj.Add(e);
                int crossBefore = CountCrossingsFor(adj, g, nodes);

                // Both banks move by the same vector, so the channel keeps its width
                Vector2 nodeOrigin = node.position;
                Vector2 partnerOrigin = partner.position;
                IEnumerable<Vector2[]> Candidates()
                {
                    foreach (float amt in amounts)
                        yield return new[] { ClampInside(nodeOrigin + dir * amt, maxX, maxY), ClampInside(partnerOrigin + dir * amt, maxX, maxY) };
                }

                bool Accept() => !blockedCells.Contains(GeometryUtil.CellOf(node.position, cSize)) &&
                                 !blockedCells.Contains(GeometryUtil.CellOf(partner.position, cSize)) &&
                                 !InsideForeignStrip(node, out _) && !InsideForeignStrip(partner, out _) &&
                                 CountCrossingsFor(adj, g, nodes) <= crossBefore;

                if (TryPositions(new[] { node, partner }, Candidates(), Accept))
                {
                    movedCount++;
                    progressed = true;
                }
            }

            if (!progressed) break;
        }

        if (movedCount > 0) PcgLog.Info(PcgLog.CellDisambiguation, $"Moved {movedCount} bank pair(s) out of a neighbouring channel.");
        return movedCount > 0;
    }

    // ================= crossing removal =================

    /// <summary>
    /// Removes intersections between edges that do not share a node. Author-made crossings
    /// always meet at a shared anchor node, so they share a node and are never touched here.
    /// </summary>
    private static bool UncrossEdges(GraphData g, float cSize, float maxX, float maxY, HashSet<int> frozenIds, HashSet<Vector2Int> blockedCells)
    {
        Dictionary<int, MapNode> nodes = new Dictionary<int, MapNode>();
        foreach (var n in g.nodes) nodes[n.id] = n;

        bool changed = false;
        Dictionary<int, List<MapEdge>> incident = IncidentEdges(g);

        for (int pass = 0; pass < MaxUncrossPasses; pass++)
        {
            List<(MapEdge a, MapEdge b)> crossings = FindCrossings(g, nodes);
            if (crossings.Count == 0) break;

            bool progressed = false;
            foreach (var (a, b) in crossings)
            {
                int[] ids = { a.fromNodeId, a.toNodeId, b.fromNodeId, b.toNodeId };
                foreach (int id in ids)
                {
                    if (frozenIds.Contains(id) || !nodes.ContainsKey(id)) continue;

                    MapNode node = nodes[id];
                    List<MapEdge> adj = incident.TryGetValue(id, out List<MapEdge> ofNode) ? ofNode : new List<MapEdge>();
                    int before = CountCrossingsFor(adj, g, nodes);
                    if (before == 0) continue;

                    Vector2 origin = node.position;
                    Vector2 tangent = LocalTangent(node, adj, nodes);
                    Vector2 perp = new Vector2(-tangent.y, tangent.x);

                    float[] amounts = { cSize * 0.5f, cSize * 1.0f, cSize * 1.5f, cSize * 2.5f };
                    Vector2[] dirs = { perp, -perp, tangent, -tangent };

                    IEnumerable<Vector2[]> Candidates()
                    {
                        foreach (float amt in amounts)
                        {
                            foreach (Vector2 dir in dirs)
                            {
                                Vector2 cand = ClampInside(origin + dir * amt, maxX, maxY);
                                if (blockedCells.Contains(GeometryUtil.CellOf(cand, cSize))) continue;
                                yield return new[] { cand };
                            }
                        }
                    }

                    if (TryPositions(new[] { node }, Candidates(), () => CountCrossingsFor(adj, g, nodes) < before))
                    {
                        progressed = true;
                        changed = true;
                        break;
                    }
                }
            }

            if (!progressed) break;
        }

        return changed;
    }

    private static List<(MapEdge, MapEdge)> FindCrossings(GraphData g, Dictionary<int, MapNode> nodes)
    {
        List<(MapEdge, MapEdge)> found = new List<(MapEdge, MapEdge)>();
        for (int i = 0; i < g.edges.Count; i++)
        {
            MapEdge a = g.edges[i];
            if (!nodes.ContainsKey(a.fromNodeId) || !nodes.ContainsKey(a.toNodeId)) continue;

            for (int j = i + 1; j < g.edges.Count; j++)
            {
                MapEdge b = g.edges[j];
                if (SharesNode(a, b)) continue;
                if (!nodes.ContainsKey(b.fromNodeId) || !nodes.ContainsKey(b.toNodeId)) continue;

                if (SegmentsIntersect(nodes[a.fromNodeId].position, nodes[a.toNodeId].position,
                                      nodes[b.fromNodeId].position, nodes[b.toNodeId].position))
                    found.Add((a, b));
            }
        }
        return found;
    }

    private static int CountCrossingsFor(List<MapEdge> subset, GraphData g, Dictionary<int, MapNode> nodes)
    {
        int n = 0;
        foreach (var a in subset)
        {
            if (!nodes.ContainsKey(a.fromNodeId) || !nodes.ContainsKey(a.toNodeId)) continue;
            foreach (var b in g.edges)
            {
                if (ReferenceEquals(a, b) || SharesNode(a, b)) continue;
                if (!nodes.ContainsKey(b.fromNodeId) || !nodes.ContainsKey(b.toNodeId)) continue;

                if (SegmentsIntersect(nodes[a.fromNodeId].position, nodes[a.toNodeId].position,
                                      nodes[b.fromNodeId].position, nodes[b.toNodeId].position)) n++;
            }
        }
        return n;
    }

    // ================= same-face excursions =================

    /// <summary>
    /// Removes places where a line dips over a grid line and comes straight back. A single segment
    /// is convex and cannot do that, so it always means one or more nodes landed just over a cell
    /// border. Inside one cell the tile builder turns it into a dead-end stub beside a T/fill tile;
    /// spread over several cells it becomes a one-tile step up and down in an otherwise straight
    /// run. The dipped nodes are snapped back across that line, or, when that is not possible, a
    /// lone node is dropped and its neighbours joined directly.
    /// </summary>
    private static bool RemoveSameFaceExcursions(GraphData g, float cSize, int gw, int gh,
                                                 float maxX, float maxY,
                                                 HashSet<int> frozenIds, HashSet<Vector2Int> exemptCells, HashSet<Vector2Int> blockedCells,
                                                 HashSet<Vector2Int> reservedCells)
    {
        EdgeGrid grid = BuildEdgeGrid(g, cSize, gw, gh, exemptCells, blockedCells, reservedCells);
        int fixedCount = 0;

        for (int pass = 0; pass < MaxExcursionPasses; pass++)
        {
            bool progressed = false;

            foreach (int id in new List<int>(grid.nodes.Keys))
            {
                // A collapse earlier in this pass may have removed it
                if (!grid.nodes.ContainsKey(id)) continue;
                if (!FindExcursion(grid, id, frozenIds, out List<int> run, out int entryId, out int exitId, out Dir face, out float line))
                    continue;

                if (TrySnapAcross(grid, g, run, entryId, exitId, face, line, maxX, maxY, frozenIds) ||
                    TryCollapse(grid, g, run, entryId, exitId, frozenIds))
                {
                    fixedCount++;
                    progressed = true;
                }
            }

            if (!progressed) break;
        }

        if (fixedCount > 0) PcgLog.Info(PcgLog.CellDisambiguation, $"Fixed {fixedCount} excursion(s).");
        return fixedCount > 0;
    }

    /// <summary>
    /// Checks every face of <paramref name="nodeId"/>'s cell for a dip over that face's grid line:
    /// a run of chain nodes on the cell's side of the line whose neighbours on both ends,
    /// <paramref name="entryId"/> and <paramref name="exitId"/>, are back on the other side. It
    /// counts when the run is a true same-face excursion in one cell, or when it is shallow.
    /// </summary>
    private static bool FindExcursion(EdgeGrid grid, int nodeId, HashSet<int> frozenIds,
                                      out List<int> run, out int entryId, out int exitId, out Dir face, out float line)
    {
        run = null;
        entryId = -1;
        exitId = -1;
        face = Dir.None;
        line = 0f;

        if (!IsChainNode(grid, nodeId, frozenIds)) return false;

        Vector2Int cell = grid.CellAt(grid.nodes[nodeId].position);
        List<int> first = ChainNeighbours(grid, nodeId);

        foreach (Dir f in Faces)
        {
            float l = FaceLine(cell, f, grid.cSize);

            List<int> back = WalkRunSide(grid, nodeId, first[0], f, l, frozenIds, out int entry);
            List<int> fwd = WalkRunSide(grid, nodeId, first[1], f, l, frozenIds, out int exit);
            if (entry < 0 || exit < 0 || entry == exit) continue;
            if (back.Count + fwd.Count + 1 > MaxExcursionRun) continue;

            // Both ends have to be back across the line, not just stopped at a frozen node
            if (Outside(grid.nodes[entry].position, f, l) <= 0f || Outside(grid.nodes[exit].position, f, l) <= 0f) continue;

            List<int> r = new List<int>();
            for (int i = back.Count - 1; i >= 0; i--) r.Add(back[i]);
            r.Add(nodeId);
            r.AddRange(fwd);

            // The chain closed on itself
            if (r.Contains(entry) || r.Contains(exit)) continue;

            float depth = 0f;
            bool oneCell = true;
            foreach (int id in r)
            {
                Vector2 pos = grid.nodes[id].position;
                depth = Mathf.Max(depth, -Outside(pos, f, l));
                if (grid.CellAt(pos) != cell) oneCell = false;
            }

            bool sameFace = oneCell &&
                            FaceInCell(grid, entry, r[0], cell, true) == f &&
                            FaceInCell(grid, r[r.Count - 1], exit, cell, false) == f;

            if (!sameFace && depth > ShallowExcursionDepth * grid.cSize) continue;

            run = r;
            entryId = entry;
            exitId = exit;
            face = f;
            line = l;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Walks from <paramref name="start"/> through <paramref name="curr"/> while the chain stays on
    /// the cell's side of the line, within one cell of it. Returns the nodes passed;
    /// <paramref name="stop"/> is the first node that is not part of the run.
    /// </summary>
    private static List<int> WalkRunSide(EdgeGrid grid, int start, int curr, Dir face, float line,
                                         HashSet<int> frozenIds, out int stop)
    {
        List<int> passed = new List<int>();
        int prev = start;

        while (curr != start && !passed.Contains(curr) && passed.Count < MaxExcursionRun &&
               IsChainNode(grid, curr, frozenIds))
        {
            float outside = Outside(grid.nodes[curr].position, face, line);
            if (outside > 0f || outside < -grid.cSize) break;

            passed.Add(curr);
            List<int> neigh = ChainNeighbours(grid, curr);
            int next = (neigh[0] == prev) ? neigh[1] : neigh[0];
            prev = curr;
            curr = next;
        }

        stop = grid.nodes.ContainsKey(curr) ? curr : -1;
        return passed;
    }

    /// <summary>World coordinate of a cell face's grid line, on the axis perpendicular to it.</summary>
    private static float FaceLine(Vector2Int cell, Dir face, float cSize)
    {
        if (face == Dir.North) return (cell.y + 1) * cSize;
        if (face == Dir.South) return cell.y * cSize;
        if (face == Dir.East) return (cell.x + 1) * cSize;
        return cell.x * cSize;
    }

    /// <summary>
    /// Signed distance of <paramref name="pos"/> past the face's grid line: positive on the far
    /// side of the face, negative on the cell's own side.
    /// </summary>
    private static float Outside(Vector2 pos, Dir face, float line)
    {
        if (face == Dir.North) return pos.y - line;
        if (face == Dir.South) return line - pos.y;
        if (face == Dir.East) return pos.x - line;
        return line - pos.x;
    }

    /// <summary>
    /// The face through which segment a->b crosses into (<paramref name="entering"/>) or out of
    /// <paramref name="cell"/>, using the same rasterizer as the tile builder.
    /// </summary>
    private static Dir FaceInCell(EdgeGrid grid, int a, int b, Vector2Int cell, bool entering)
    {
        List<EdgeRasterizer.CellHit> hits = EdgeRasterizer.Trace(
            grid.nodes[a].position / grid.cSize, grid.nodes[b].position / grid.cSize, grid.gw, grid.gh);

        Dir face = Dir.None;
        foreach (var hit in hits)
        {
            if (hit.cx != cell.x || hit.cy != cell.y) continue;
            face = entering ? hit.enter : hit.exit;
            if (!entering) break;
        }
        return face;
    }

    private static bool IsChainNode(EdgeGrid grid, int nodeId, HashSet<int> frozenIds)
    {
        return !frozenIds.Contains(nodeId) && grid.nodes.ContainsKey(nodeId) &&
               ChainNeighbours(grid, nodeId).Count == 2;
    }

    private static List<int> ChainNeighbours(EdgeGrid grid, int nodeId)
    {
        List<int> result = new List<int>();
        foreach (var e in grid.incident[nodeId])
        {
            if (!grid.Valid(e)) continue;
            int other = (e.fromNodeId == nodeId) ? e.toNodeId : e.fromNodeId;
            if (other != nodeId && !result.Contains(other)) result.Add(other);
        }
        return result;
    }

    private static bool AnyExcursionAround(EdgeGrid grid, List<int> run, int entryId, int exitId, HashSet<int> frozenIds)
    {
        List<int> check = new List<int>(run) { entryId, exitId };
        foreach (int id in check)
        {
            if (FindExcursion(grid, id, frozenIds, out _, out _, out _, out _, out _)) return true;
        }
        return false;
    }

    private static bool CellHasOtherNode(EdgeGrid grid, Vector2Int cell, List<int> except)
    {
        if (grid.exempt.Contains(cell)) return false;
        foreach (var kv in grid.nodes)
        {
            if (!except.Contains(kv.Key) && grid.CellAt(kv.Value.position) == cell) return true;
        }
        return false;
    }

    /// <summary>
    /// Moves the whole run back across the grid line of <paramref name="face"/>, changing only the
    /// coordinate perpendicular to it, so the line runs straight along the row it came from.
    /// Applied, scored and rolled back unless it is clean.
    /// </summary>
    private static bool TrySnapAcross(EdgeGrid grid, GraphData g, List<int> run, int entryId, int exitId, Dir face,
                                      float line, float maxX, float maxY, HashSet<int> frozenIds)
    {
        float margin = grid.cSize * ExcursionSnapMargin;

        List<MapEdge> affected = TracedEdgesOf(grid, run);
        if (affected.Count == 0) return false;

        HashSet<Vector2Int> scope = CellsOf(grid, affected);

        int conflictsBefore = grid.CountConflicts(scope);
        int crossBefore = CountCrossingsFor(affected, g, grid.nodes);

        List<MapNode> moved = run.ConvertAll(id => grid.nodes[id]);
        Vector2[] snapped = new Vector2[run.Count];
        for (int i = 0; i < run.Count; i++)
        {
            Vector2 p = moved[i].position;
            if (face == Dir.North) p.y = line + margin;
            else if (face == Dir.South) p.y = line - margin;
            else if (face == Dir.East) p.x = line + margin;
            else p.x = line - margin;
            snapped[i] = ClampInside(p, maxX, maxY);
        }

        bool Accept()
        {
            foreach (MapNode n in moved)
            {
                if (grid.IsBlocked(n.position) || Outside(n.position, face, line) <= 0f ||
                    CellHasOtherNode(grid, grid.CellAt(n.position), run)) return false;
            }

            return grid.CountConflicts(CellsOf(grid, affected, scope)) <= conflictsBefore &&
                   CountCrossingsFor(affected, g, grid.nodes) <= crossBefore &&
                   !AnyExcursionAround(grid, run, entryId, exitId, frozenIds);
        }

        return TryPositions(moved, new[] { snapped }, Accept, grid, affected);
    }

    /// <summary>
    /// Drops a lone excursion node and joins its neighbours directly, keeping the chain's stored
    /// direction, type and bank. Rolled back unless it is clean.
    /// </summary>
    private static bool TryCollapse(EdgeGrid grid, GraphData g, List<int> run, int entryId, int exitId, HashSet<int> frozenIds)
    {
        if (run.Count != 1) return false;
        int id = run[0];

        MapEdge e0 = null;
        MapEdge e1 = null;
        foreach (var e in grid.incident[id])
        {
            if (!grid.Valid(e)) continue;
            int other = (e.fromNodeId == id) ? e.toNodeId : e.fromNodeId;
            if (other == entryId && e0 == null) e0 = e;
            else if (other == exitId && e1 == null) e1 = e;
        }
        if (e0 == null || e1 == null) return false;
        if (e0.edgeType != e1.edgeType || e0.bankSide != e1.bankSide) return false;
        if (!grid.edgeCells.ContainsKey(e0) || !grid.edgeCells.ContainsKey(e1)) return false;

        // Only a line that was meant to be straight. A real spike would lose its whole tip.
        float offLine = GeometryUtil.DistanceToSegment(grid.nodes[id].position, grid.nodes[entryId].position, grid.nodes[exitId].position);
        if (offLine > grid.cSize) return false;

        bool exists = g.edges.Exists(e =>
            (e.fromNodeId == entryId && e.toNodeId == exitId) ||
            (e.fromNodeId == exitId && e.toNodeId == entryId));
        if (exists) return false;

        HashSet<Vector2Int> scope = new HashSet<Vector2Int>(grid.edgeCells[e0]);
        scope.UnionWith(grid.edgeCells[e1]);

        int conflictsBefore = grid.CountConflicts(scope);
        int crossBefore = CountCrossingsFor(new List<MapEdge> { e0, e1 }, g, grid.nodes);

        // Keep the stored direction of the chain: entry -> node -> exit becomes entry -> exit
        bool forward = e0.toNodeId == id;
        MapEdge joined = new MapEdge
        {
            fromNodeId = forward ? entryId : exitId,
            toNodeId = forward ? exitId : entryId,
            edgeType = e0.edgeType,
            bankSide = e0.bankSide
        };

        MapNode node = grid.nodes[id];
        List<MapEdge> nodeIncident = grid.incident[id];

        grid.Detach(e0);
        grid.Detach(e1);
        grid.nodes.Remove(id);
        grid.incident.Remove(id);
        grid.incident[entryId].Remove(e0);
        grid.incident[exitId].Remove(e1);
        grid.incident[entryId].Add(joined);
        grid.incident[exitId].Add(joined);
        g.edges.Add(joined);
        grid.Attach(joined);

        HashSet<Vector2Int> after = CellsOf(grid, new List<MapEdge> { joined }, scope);

        bool ok = grid.CountConflicts(after) <= conflictsBefore &&
                  CountCrossingsFor(new List<MapEdge> { joined }, g, grid.nodes) <= crossBefore &&
                  !AnyExcursionAround(grid, new List<int>(), entryId, exitId, frozenIds);

        if (ok)
        {
            g.edges.Remove(e0);
            g.edges.Remove(e1);
            g.nodes.Remove(node);
            return true;
        }

        grid.Detach(joined);
        g.edges.Remove(joined);
        grid.incident[entryId].Remove(joined);
        grid.incident[exitId].Remove(joined);
        grid.incident[entryId].Add(e0);
        grid.incident[exitId].Add(e1);
        grid.nodes[id] = node;
        grid.incident[id] = nodeIncident;
        grid.Attach(e0);
        grid.Attach(e1);
        return false;
    }

    // ================= trying moves =================

    /// <summary>
    /// Places <paramref name="moved"/> at each set of candidate positions in turn and keeps the first
    /// set <paramref name="accept"/> approves. When none is accepted the nodes go back where they
    /// were. With a grid, the <paramref name="affected"/> edges are traced again on every move so the
    /// occupancy index stays live while candidates are scored.
    /// </summary>
    private static bool TryPositions(IReadOnlyList<MapNode> moved, IEnumerable<Vector2[]> candidates, Func<bool> accept,
                                     EdgeGrid grid = null, List<MapEdge> affected = null)
    {
        Vector2[] origins = new Vector2[moved.Count];
        for (int i = 0; i < moved.Count; i++) origins[i] = moved[i].position;

        bool placed = false;
        foreach (Vector2[] positions in candidates)
        {
            Place(moved, positions, grid, affected);
            placed = true;
            if (accept()) return true;
        }

        if (placed) Place(moved, origins, grid, affected);
        return false;
    }

    private static void Place(IReadOnlyList<MapNode> moved, Vector2[] positions, EdgeGrid grid, List<MapEdge> affected)
    {
        if (grid != null) foreach (var e in affected) grid.Detach(e);
        for (int i = 0; i < moved.Count; i++) moved[i].position = positions[i];
        if (grid != null) foreach (var e in affected) grid.Attach(e);
    }

    /// <summary>The traced edges touching any of <paramref name="ids"/>, each once, in incident order.</summary>
    private static List<MapEdge> TracedEdgesOf(EdgeGrid grid, IEnumerable<int> ids)
    {
        List<MapEdge> edges = new List<MapEdge>();
        HashSet<MapEdge> seen = new HashSet<MapEdge>();
        foreach (int id in ids)
            foreach (var e in grid.incident[id])
                if (grid.Valid(e) && grid.edgeCells.ContainsKey(e) && seen.Add(e)) edges.Add(e);
        return edges;
    }

    /// <summary>Every cell the given edges currently run through, plus <paramref name="extra"/>.</summary>
    private static HashSet<Vector2Int> CellsOf(EdgeGrid grid, List<MapEdge> edges, HashSet<Vector2Int> extra = null)
    {
        HashSet<Vector2Int> cells = (extra != null) ? new HashSet<Vector2Int>(extra) : new HashSet<Vector2Int>();
        foreach (var e in edges) cells.UnionWith(grid.edgeCells[e]);
        return cells;
    }

    /// <summary>Edges by node, in the graph's edge order.</summary>
    private static Dictionary<int, List<MapEdge>> IncidentEdges(GraphData g)
    {
        Dictionary<int, List<MapEdge>> incident = new Dictionary<int, List<MapEdge>>();
        foreach (var e in g.edges)
        {
            if (!incident.ContainsKey(e.fromNodeId)) incident[e.fromNodeId] = new List<MapEdge>();
            incident[e.fromNodeId].Add(e);
            if (e.toNodeId == e.fromNodeId) continue;
            if (!incident.ContainsKey(e.toNodeId)) incident[e.toNodeId] = new List<MapEdge>();
            incident[e.toNodeId].Add(e);
        }
        return incident;
    }

    private static Vector2 ClampInside(Vector2 p, float maxX, float maxY)
    {
        return new Vector2(Mathf.Clamp(p.x, BorderInset, maxX - BorderInset), Mathf.Clamp(p.y, BorderInset, maxY - BorderInset));
    }

    // ================= shared geometry =================

    private static bool SharesNode(MapEdge a, MapEdge b)
    {
        return a.fromNodeId == b.fromNodeId || a.fromNodeId == b.toNodeId ||
               a.toNodeId == b.fromNodeId || a.toNodeId == b.toNodeId;
    }

    private static Vector2 LocalTangent(MapNode node, List<MapEdge> adjEdges, Dictionary<int, MapNode> nodeDict)
    {
        Vector2 sum = Vector2.zero;
        foreach (var e in adjEdges)
        {
            int otherId = (e.fromNodeId == node.id) ? e.toNodeId : e.fromNodeId;
            if (nodeDict.ContainsKey(otherId))
                sum += (nodeDict[otherId].position - node.position).normalized;
        }
        return (sum.sqrMagnitude > 0.001f) ? sum.normalized : Vector2.right;
    }

    /// <summary>
    /// Returns true if moving nodeId to newPos would cause any of its adjacent
    /// edges to intersect with any other edge in the graph.
    /// </summary>
    private static bool WouldCreateIntersection(
        int nodeId, Vector2 newPos,
        List<MapEdge> adjEdges, List<MapEdge> allEdges,
        Dictionary<int, MapNode> nodeDict)
    {
        foreach (var adj in adjEdges)
        {
            int otherId = (adj.fromNodeId == nodeId) ? adj.toNodeId : adj.fromNodeId;
            if (!nodeDict.ContainsKey(otherId)) continue;

            Vector2 a1 = newPos;
            Vector2 a2 = nodeDict[otherId].position;

            foreach (var other in allEdges)
            {
                if (other.fromNodeId == nodeId || other.toNodeId == nodeId ||
                    other.fromNodeId == otherId || other.toNodeId == otherId)
                    continue;

                if (!nodeDict.ContainsKey(other.fromNodeId) || !nodeDict.ContainsKey(other.toNodeId))
                    continue;

                Vector2 b1 = nodeDict[other.fromNodeId].position;
                Vector2 b2 = nodeDict[other.toNodeId].position;

                if (SegmentsIntersect(a1, a2, b1, b2))
                    return true;
            }
        }
        return false;
    }

    // Crossings this close to a segment's end (as a fraction of its length) count as touching, not crossing
    private const float CrossingEndMargin = 0.02f;

    private static bool SegmentsIntersect(Vector2 p1, Vector2 p2, Vector2 p3, Vector2 p4)
    {
        return GeometryUtil.SegmentsIntersect(p1, p2, p3, p4, CrossingEndMargin);
    }
}
