using System.Collections.Generic;
using UnityEngine;

public static class EdgeSplitting
{
    // Crossings this close to a segment's end (as a fraction of its length) are where banks meet, not cross
    private const float CrossingEndMargin = 0.01f;

    private static bool BanksCross(Vector2 p1, Vector2 p2, Vector2 p3, Vector2 p4, out Vector2 intersection)
    {
        return GeometryUtil.SegmentIntersection(p1, p2, p3, p4, CrossingEndMargin, out intersection);
    }

    /// <summary>
    /// Default distance between the two banks, in cells. The two banks must never land in the same
    /// grid cell: the tile builder would then see two runs in one cell and have no way to pick a
    /// tile. A* keeps routes at least this far apart for the same reason.
    /// </summary>
    public const float MinBankSeparationCells = 3f;

    // Default half-offset of a bank from the centre line, in cells, before the floor above applies
    private const float DefaultHalfOffsetCells = 0.9f;
    // A bank node must stay at least this far (in cells) from unrelated nodes
    private const float NodeClearanceCells = 0.5f;
    // Bank narrowing one and two nodes away from a junction, as a fraction of the type's width
    private const float JunctionNarrowingNear = 0.35f;
    private const float JunctionNarrowingFar = 0.65f;
    // How far a bank may reach towards a node it comes too close to, as a fraction of their distance
    private const float ClearanceShrink = 0.35f;

    public static void SplitEdges(GraphData graphData, float cellSize, IDictionary<string, int> suggestedWidths = null)
    {
        if (graphData == null || graphData.edges == null || graphData.edges.Count == 0) return;
        new SplitContext(graphData, cellSize, suggestedWidths).Run();
    }

    /// <summary>
    /// The state of one <see cref="SplitEdges"/> run, shared by its steps. Each numbered step is a method;
    /// the helpers below them answer questions about the graph being split.
    /// </summary>
    private class SplitContext
    {
        private readonly GraphData graphData;
        private readonly float cellSize;
        private readonly IDictionary<string, int> suggestedWidths;
        private float maxX;
        private float maxY;
        private float minBankSeparation;
        private float minSpriteHalfOffset;
        private float baseHalfOffset;
        private float minNodeClearance;
        private HashSet<string> splittingTypes;
        private List<MapEdge> edgesToSplit;
        private List<MapEdge> edgesToKeep;
        private List<MapNode> candidateNodes;
        private HashSet<int> nonSplittingNodeIds;
        private float objectClearance;
        private float narrowHalfOffset;
        private Dictionary<int, int> objectOf;
        private List<MapEdge> centreSegments;
        private List<Vector2> bridgePositions;
        private Dictionary<int, MapNode> centreNodes;
        private int nextNodeId;
        private List<MapNode> finalNodes;
        private Dictionary<int, MapNode> allNodesDict;
        private Dictionary<int, (MapNode left, MapNode right)> splitMap;
        private Dictionary<int, BankShrink> shrinkable;
        private Dictionary<int, Vector2> chainTangents;
        // Junctions of one splitting type (three or more arms) by centre node id
        private Dictionary<int, JunctionCorners> junctions;
        private List<MapEdge> finalEdges;
        private HashSet<int> bridgeIds;
        private List<BridgeApproachSeed> bridgeSeeds;
        private Dictionary<int, List<int>> centreAdjacency;
        // Splitting edges by node, in edgesToSplit order
        private Dictionary<int, List<MapEdge>> splitEdgesOf;

        public SplitContext(GraphData graphData, float cellSize, IDictionary<string, int> suggestedWidths)
        {
            this.graphData = graphData;
            this.cellSize = cellSize;
            this.suggestedWidths = suggestedWidths;

            maxX = GenerationDefaults.GridWidth(graphData) * cellSize;
            maxY = GenerationDefaults.GridHeight(graphData) * cellSize;

            minBankSeparation = cellSize * MinBankSeparationCells;
            minSpriteHalfOffset = minBankSeparation * 0.5f;
            baseHalfOffset = Mathf.Max(cellSize * DefaultHalfOffsetCells, minSpriteHalfOffset);
            minNodeClearance = cellSize * NodeClearanceCells;
        }

        public void Run()
        {
            if (!GatherSplittingTypes()) return;
            // 1b. Bridges become a 3x3 prefab: nothing may be left inside it or in the ring of stubs around it
            ClearBridgeSurroundings(graphData, cellSize);

            if (!PartitionEdges()) return;
            if (!FindCandidateNodes()) return;

            SeparateSplitObjects();
            SplitCandidateNodes();
            BuildBankEdges();
            RouteBanksIntoBridges();

            // 6. Untangle same-bank self-intersections
            UntangleAllBankLines(finalNodes, finalEdges);

            RemapKeptEdges();

            graphData.nodes = finalNodes;
            graphData.edges = finalEdges;
        }

        /// <summary>1. Gathers the edge types defined as splitting. False when there are none.</summary>
        private bool GatherSplittingTypes()
        {
            splittingTypes = new HashSet<string>();
            foreach (var def in SettingsService.Current.edgeTypes)
            {
                if (def.splitting)
                {
                    splittingTypes.Add(def.name);
                }
            }

            return splittingTypes.Count > 0;
        }

        /// <summary>2. Separates the edges into those to split and those to keep. False when nothing is split.</summary>
        private bool PartitionEdges()
        {
            edgesToSplit = new List<MapEdge>();
            edgesToKeep = new List<MapEdge>();

            foreach (var edge in graphData.edges)
            {
                if (splittingTypes.Contains(edge.edgeType))
                {
                    edgesToSplit.Add(edge);
                }
                else
                {
                    edgesToKeep.Add(edge);
                }
            }

            // Neighbours along splitting edges, in edge order (an edge to itself counts on both ends)
            centreAdjacency = new Dictionary<int, List<int>>();
            splitEdgesOf = new Dictionary<int, List<MapEdge>>();
            foreach (var e in edgesToSplit)
            {
                if (!centreAdjacency.ContainsKey(e.fromNodeId)) centreAdjacency[e.fromNodeId] = new List<int>();
                if (!centreAdjacency.ContainsKey(e.toNodeId)) centreAdjacency[e.toNodeId] = new List<int>();
                centreAdjacency[e.fromNodeId].Add(e.toNodeId);
                centreAdjacency[e.toNodeId].Add(e.fromNodeId);

                if (!splitEdgesOf.ContainsKey(e.fromNodeId)) splitEdgesOf[e.fromNodeId] = new List<MapEdge>();
                splitEdgesOf[e.fromNodeId].Add(e);
                if (e.toNodeId == e.fromNodeId) continue;
                if (!splitEdgesOf.ContainsKey(e.toNodeId)) splitEdgesOf[e.toNodeId] = new List<MapEdge>();
                splitEdgesOf[e.toNodeId].Add(e);
            }

            return edgesToSplit.Count > 0;
        }

        /// <summary>3. Finds the nodes to split. False when there are none.</summary>
        private bool FindCandidateNodes()
        {
            candidateNodes = new List<MapNode>();
            nonSplittingNodeIds = new HashSet<int>();

            Dictionary<int, List<MapEdge>> edgesOfNode = new Dictionary<int, List<MapEdge>>();
            foreach (var e in graphData.edges)
            {
                if (!edgesOfNode.ContainsKey(e.fromNodeId)) edgesOfNode[e.fromNodeId] = new List<MapEdge>();
                edgesOfNode[e.fromNodeId].Add(e);
                if (e.toNodeId == e.fromNodeId) continue;
                if (!edgesOfNode.ContainsKey(e.toNodeId)) edgesOfNode[e.toNodeId] = new List<MapEdge>();
                edgesOfNode[e.toNodeId].Add(e);
            }

            foreach (var node in graphData.nodes)
            {
                if (ShouldSplitNode(node, edgesOfNode, splittingTypes))
                {
                    candidateNodes.Add(node);
                }
                else
                {
                    nonSplittingNodeIds.Add(node.id);
                }
            }

            return candidateNodes.Count > 0;
        }

        /// <summary>3b. Groups split nodes into objects and pushes objects that are too close apart.</summary>
        private void SeparateSplitObjects()
        {
            // 3b. Separate splitting objects (a river, a second river, a path...) must keep their banks apart.
            //     Two centre lines closer than their combined width would interleave their banks, and no
            //     later per-node nudge can untangle that. Each object is a connected run of split nodes;
            //     runs meeting at a bridge stay separate objects, and the bridge surroundings are left
            //     to the bridge routing.
            objectClearance = cellSize;
            narrowHalfOffset = cellSize;

            objectOf = FindSplitObjects(candidateNodes, edgesToSplit);
            centreSegments = edgesToSplit.FindAll(e => objectOf.ContainsKey(e.fromNodeId) && objectOf.ContainsKey(e.toNodeId));

            // Bridges and other nodes where objects meet on purpose: their surroundings are not "too close"
            bridgePositions = new List<Vector2>();
            foreach (var node in graphData.nodes)
            {
                bool meetingPoint = nonSplittingNodeIds.Contains(node.id) && centreAdjacency.ContainsKey(node.id);
                if (GraphRules.IsBridgeNode(node) || meetingPoint) bridgePositions.Add(node.position);
            }

            centreNodes = new Dictionary<int, MapNode>();
            foreach (var node in graphData.nodes) centreNodes[node.id] = node;

            PushApartCloseObjects();
        }

        /// <summary>4. Replaces every split node with a left and a right bank node.</summary>
        private void SplitCandidateNodes()
        {
            nextNodeId = graphData.GetNextAvailableId();

            finalNodes = new List<MapNode>(graphData.nodes);
            allNodesDict = new Dictionary<int, MapNode>();
            foreach (var node in graphData.nodes)
            {
                allNodesDict[node.id] = node;
            }

            splitMap = new Dictionary<int, (MapNode left, MapNode right)>();

            // Banks of types with a suggested width, kept so step 5a can pull them in where they cross
            shrinkable = new Dictionary<int, BankShrink>();

            // Travel direction at every node, derived by walking each chain end to end.
            chainTangents = ComputeChainTangents(edgesToSplit, allNodesDict);

            // Junctions of one splitting type (three or more arms) get a corner between every two
            // neighbouring arms instead of a single left/right pair, see BuildJunctionCorners
            junctions = new Dictionary<int, JunctionCorners>();
            foreach (var node in candidateNodes)
            {
                if (!splitEdgesOf.TryGetValue(node.id, out List<MapEdge> arms) || arms.Count < 3) continue;

                JunctionCorners jc = BuildJunctionCorners(node, arms, allNodesDict, BaseHalfOffsetFor(arms[0].edgeType), ref nextNodeId);
                if (jc == null) continue;

                junctions[node.id] = jc;
                foreach (var corner in jc.corners)
                {
                    corner.position = ClampToWorld(corner.position);
                    finalNodes.Add(corner);
                    allNodesDict[corner.id] = corner;
                }

                // The centre stays only as an anchor for non-splitting edges attached to it
                if (!graphData.edges.Exists(e => !splittingTypes.Contains(e.edgeType) && (e.fromNodeId == node.id || e.toNodeId == node.id)))
                    finalNodes.Remove(node);
            }

            HashSet<MapNode> splitNodes = new HashSet<MapNode>();
            foreach (var targetNode in candidateNodes)
            {
                if (junctions.ContainsKey(targetNode.id)) continue;
                if (!splitEdgesOf.TryGetValue(targetNode.id, out List<MapEdge> splittingConnected)) continue;

                Vector2 tangent;
                if (!chainTangents.TryGetValue(targetNode.id, out tangent) || tangent.sqrMagnitude < 0.001f)
                {
                    tangent = Vector2.right;
                }

                Vector2 normalLeft = new Vector2(-tangent.y, tangent.x);

                // ShouldSplitNode guarantees a single splitting type per candidate
                float safeOffset = GetSafeHalfOffset(targetNode, normalLeft, splittingConnected[0].edgeType);

                Vector2 leftPos;
                Vector2 rightPos;

                if (IsOnBorder(targetNode.position))
                {
                    Vector2 rawLeft = targetNode.position + normalLeft * safeOffset;
                    Vector2 rawRight = targetNode.position - normalLeft * safeOffset;

                    leftPos = IntersectBorder(rawLeft, tangent);
                    rightPos = IntersectBorder(rawRight, tangent);
                }
                else
                {
                    leftPos = ClampToWorld(targetNode.position + normalLeft * safeOffset);
                    rightPos = ClampToWorld(targetNode.position - normalLeft * safeOffset);

                    string splitType = splittingConnected[0].edgeType;
                    if (HasSuggestedWidth(splitType, out _))
                    {
                        shrinkable[targetNode.id] = new BankShrink
                        {
                            centre = targetNode.position,
                            normalLeft = normalLeft,
                            offset = safeOffset,
                            floor = FloorHalfOffsetFor(splitType)
                        };
                    }
                }

                MapNode leftNode = new MapNode
                {
                    id = nextNodeId++,
                    position = leftPos,
                    typeName = targetNode.typeName,
                    isTempNode = false,
                    bankSide = BankSide.Left
                };

                MapNode rightNode = new MapNode
                {
                    id = nextNodeId++,
                    position = rightPos,
                    typeName = targetNode.typeName,
                    isTempNode = false,
                    bankSide = BankSide.Right
                };

                leftNode.bankPartnerId = rightNode.id;
                rightNode.bankPartnerId = leftNode.id;

                finalNodes.Add(leftNode);
                finalNodes.Add(rightNode);

                splitMap[targetNode.id] = (leftNode, rightNode);
                allNodesDict[leftNode.id] = leftNode;
                allNodesDict[rightNode.id] = rightNode;

                splitNodes.Add(targetNode);
            }

            // Removed once at the end; the remaining nodes keep their order
            finalNodes.RemoveAll(n => splitNodes.Contains(n));
        }

        /// <summary>5. Builds the left and right bank edges of every splitting edge.</summary>
        private void BuildBankEdges()
        {
            finalEdges = new List<MapEdge>(edgesToKeep);

            bridgeIds = new HashSet<int>();
            foreach (var node in graphData.nodes)
            {
                if (GraphRules.IsBridgeNode(node)) bridgeIds.Add(node.id);
            }

            // Both banks of a base edge running into a bridge, so the bridge routing keeps them together
            bridgeSeeds = new List<BridgeApproachSeed>();

            foreach (var baseEdge in edgesToSplit)
            {
                int leftFrom = splitMap.ContainsKey(baseEdge.fromNodeId) ? splitMap[baseEdge.fromNodeId].left.id : baseEdge.fromNodeId;
                int rightFrom = splitMap.ContainsKey(baseEdge.fromNodeId) ? splitMap[baseEdge.fromNodeId].right.id : baseEdge.fromNodeId;

                int leftTo = splitMap.ContainsKey(baseEdge.toNodeId) ? splitMap[baseEdge.toNodeId].left.id : baseEdge.toNodeId;
                int rightTo = splitMap.ContainsKey(baseEdge.toNodeId) ? splitMap[baseEdge.toNodeId].right.id : baseEdge.toNodeId;

                MapEdge leftEdge = null;
                MapEdge rightEdge = null;

                // An end at a junction takes the corners on either side of this arm. Which of them is
                // the left one follows the side the other end was split to (its chain direction).
                Vector2 LeftNormalAt(int otherId)
                {
                    Vector2 t;
                    if (splitMap.ContainsKey(otherId) && chainTangents.TryGetValue(otherId, out t) && t.sqrMagnitude > 0.001f)
                        return new Vector2(-t.y, t.x);
                    t = allNodesDict[baseEdge.toNodeId].position - allNodesDict[baseEdge.fromNodeId].position;
                    return new Vector2(-t.y, t.x);
                }

                if (junctions.TryGetValue(baseEdge.fromNodeId, out JunctionCorners jFrom) &&
                    jFrom.TryGetBanks(baseEdge.toNodeId, LeftNormalAt(baseEdge.toNodeId), allNodesDict, out int lj, out int rj))
                {
                    leftFrom = lj;
                    rightFrom = rj;
                }
                if (junctions.TryGetValue(baseEdge.toNodeId, out JunctionCorners jTo) &&
                    jTo.TryGetBanks(baseEdge.fromNodeId, LeftNormalAt(baseEdge.fromNodeId), allNodesDict, out int lj2, out int rj2))
                {
                    leftTo = lj2;
                    rightTo = rj2;
                }

                if (leftFrom != leftTo)
                {
                    leftEdge = new MapEdge
                    {
                        fromNodeId = leftFrom,
                        toNodeId = leftTo,
                        edgeType = baseEdge.edgeType,
                        bankSide = BankSide.Left
                    };
                    finalEdges.Add(leftEdge);
                }

                if (rightFrom != rightTo)
                {
                    rightEdge = new MapEdge
                    {
                        fromNodeId = rightFrom,
                        toNodeId = rightTo,
                        edgeType = baseEdge.edgeType,
                        bankSide = BankSide.Right
                    };
                    finalEdges.Add(rightEdge);
                }

                bool fromBridge = bridgeIds.Contains(baseEdge.fromNodeId);
                bool toBridge = bridgeIds.Contains(baseEdge.toNodeId);
                if (fromBridge != toBridge && leftEdge != null && rightEdge != null)
                {
                    int centreId = fromBridge ? baseEdge.toNodeId : baseEdge.fromNodeId;
                    if (splitMap.ContainsKey(centreId))
                    {
                        bridgeSeeds.Add(new BridgeApproachSeed
                        {
                            bridgeId = fromBridge ? baseEdge.fromNodeId : baseEdge.toNodeId,
                            centreId = centreId,
                            left = leftEdge,
                            right = rightEdge
                        });
                    }
                }
            }
        }

        /// <summary>5a and 5b. Narrows wide banks that cross and routes the banks into the bridge prefabs.</summary>
        private void RouteBanksIntoBridges()
        {
            // 5a. Wide banks (suggested width) can cross each other on a sharp turn. Pull them in where
            //     they do - that is the "narrower when needed" side of a suggested width.
            if (shrinkable.Count > 0) NarrowCrossingBanks(finalEdges, allNodesDict, splitMap, shrinkable, maxX, maxY);

            // 5b. Expand bridge nodes into 4 corners and connect bank sub-edges

            SplitBridgeNodesIntoCorners(graphData, finalNodes, finalEdges, allNodesDict, ref nextNodeId, cellSize,
                                        bridgeSeeds, centreAdjacency);
        }

        /// <summary>7. Re-attaches the kept edges (paths, cliffs) to the nearer bank node.</summary>
        private void RemapKeptEdges()
        {
            foreach (var edge in edgesToKeep)
            {
                if (splitMap.ContainsKey(edge.fromNodeId))
                {
                    var (left, right) = splitMap[edge.fromNodeId];
                    Vector2 targetPos = allNodesDict.ContainsKey(edge.toNodeId) ? allNodesDict[edge.toNodeId].position : left.position;
                    edge.fromNodeId = (Vector2.Distance(targetPos, left.position) <= Vector2.Distance(targetPos, right.position)) ? left.id : right.id;
                }

                if (splitMap.ContainsKey(edge.toNodeId))
                {
                    var (left, right) = splitMap[edge.toNodeId];
                    Vector2 targetPos = allNodesDict.ContainsKey(edge.fromNodeId) ? allNodesDict[edge.fromNodeId].position : left.position;
                    edge.toNodeId = (Vector2.Distance(targetPos, left.position) <= Vector2.Distance(targetPos, right.position)) ? left.id : right.id;
                }
            }
        }

        // A suggested width (tiles across, bank tile to bank tile) puts the banks width - 1 cells
        // apart. Types without one keep the default above. The floor stays at the default unless
        // the user explicitly asks for something narrower, and never drops below one cell.
        private bool HasSuggestedWidth(string type, out int width)
        {
            width = 0;
            if (suggestedWidths == null || string.IsNullOrEmpty(type)) return false;
            if (!suggestedWidths.TryGetValue(type, out width) || width <= 0) return false;
            width = Mathf.Max(3, width);
            return true;
        }
        private float BaseHalfOffsetFor(string type)
        {
            return HasSuggestedWidth(type, out int width) ? (width - 1) * 0.5f * cellSize : baseHalfOffset;
        }
        private float FloorHalfOffsetFor(string type)
        {
            if (!HasSuggestedWidth(type, out _)) return minSpriteHalfOffset;
            return Mathf.Max(cellSize, Mathf.Min(minSpriteHalfOffset, BaseHalfOffsetFor(type)));
        }
        private bool NearBridge(Vector2 pos)
        {
            foreach (var b in bridgePositions)
            {
                if (Vector2.Distance(pos, b) < 4f * cellSize) return true;
            }
            return false;
        }
        // Nearest centre segment of a different object, or float.MaxValue when there is none
        private float NearestForeignSegment(MapNode node, out Vector2 closest, out string otherType)
        {
            closest = node.position;
            otherType = null;
            float best = float.MaxValue;
            if (!objectOf.TryGetValue(node.id, out int obj)) return best;

            foreach (var seg in centreSegments)
            {
                if (objectOf[seg.fromNodeId] == obj) continue;
                Vector2 a = centreNodes[seg.fromNodeId].position;
                Vector2 b = centreNodes[seg.toNodeId].position;
                if (NearBridge(a) && NearBridge(b)) continue;

                Vector2 q = GeometryUtil.ClosestPointOnSegment(node.position, a, b);
                float d = Vector2.Distance(node.position, q);
                if (d < best)
                {
                    best = d;
                    closest = q;
                    otherType = seg.edgeType;
                }
            }
            return best;
        }
        private bool IsOnBorder(Vector2 pos)
        {
            return Mathf.Approximately(pos.x, 0f) || Mathf.Approximately(pos.x, maxX) ||
                   Mathf.Approximately(pos.y, 0f) || Mathf.Approximately(pos.y, maxY);
        }
        private Vector2 IntersectBorder(Vector2 P, Vector2 T)
        {
            float bestT = float.MaxValue;
            Vector2 bestPoint = P;

            if (Mathf.Abs(T.x) > 0.0001f)
            {
                float t0 = (0f - P.x) / T.x;
                float y0 = P.y + t0 * T.y;
                if (y0 >= -2f && y0 <= maxY + 2f && Mathf.Abs(t0) < Mathf.Abs(bestT))
                {
                    bestT = t0;
                    bestPoint = new Vector2(0f, Mathf.Clamp(y0, 0f, maxY));
                }

                float tMax = (maxX - P.x) / T.x;
                float yMax = P.y + tMax * T.y;
                if (yMax >= -2f && yMax <= maxY + 2f && Mathf.Abs(tMax) < Mathf.Abs(bestT))
                {
                    bestT = tMax;
                    bestPoint = new Vector2(maxX, Mathf.Clamp(yMax, 0f, maxY));
                }
            }

            if (Mathf.Abs(T.y) > 0.0001f)
            {
                float t0 = (0f - P.y) / T.y;
                float x0 = P.x + t0 * T.x;
                if (x0 >= -2f && x0 <= maxX + 2f && Mathf.Abs(t0) < Mathf.Abs(bestT))
                {
                    bestT = t0;
                    bestPoint = new Vector2(Mathf.Clamp(x0, 0f, maxX), 0f);
                }

                float tMax = (maxY - P.y) / T.y;
                float xMax = P.x + tMax * T.x;
                if (xMax >= -2f && xMax <= maxX + 2f && Mathf.Abs(tMax) < Mathf.Abs(bestT))
                {
                    bestT = tMax;
                    bestPoint = new Vector2(Mathf.Clamp(xMax, 0f, maxX), maxY);
                }
            }

            return bestPoint;
        }
        private Vector2 ClampToWorld(Vector2 pos)
        {
            return new Vector2(
                Mathf.Clamp(pos.x, 0f, maxX),
                Mathf.Clamp(pos.y, 0f, maxY)
            );
        }
        private int GetDistanceToJunctionNode(MapNode startNode)
        {
            Queue<(int nodeId, int dist)> queue = new Queue<(int nodeId, int dist)>();
            HashSet<int> visited = new HashSet<int>();

            queue.Enqueue((startNode.id, 0));
            visited.Add(startNode.id);

            while (queue.Count > 0)
            {
                var (currId, dist) = queue.Dequeue();

                if (dist > 0 && nonSplittingNodeIds.Contains(currId))
                {
                    return dist;
                }

                if (dist >= 3) continue;

                if (!centreAdjacency.TryGetValue(currId, out List<int> neighbours)) continue;
                foreach (int next in neighbours)
                {
                    if (visited.Add(next)) queue.Enqueue((next, dist + 1));
                }
            }

            return 99;
        }
        private float GetSmoothNoiseMultiplier(MapNode targetNode, bool suggested)
        {
            float noiseVal = Mathf.PerlinNoise(targetNode.position.x * 0.005f + 12.3f, targetNode.position.y * 0.005f + 45.6f);
            // Kept narrow on purpose: the wider a road can get, the more likely its banks are to
            // reach a neighbouring road's banks, which no downstream nudge can undo. A width the
            // user suggested only varies around itself.
            return suggested ? Mathf.Lerp(0.9f, 1.1f, noiseVal) : Mathf.Lerp(0.9f, 1.3f, noiseVal);
        }
        private float GetSafeHalfOffset(MapNode targetNode, Vector2 normalLeft, string splitType)
        {
            float typeBase = BaseHalfOffsetFor(splitType);
            float safeOffset = typeBase * GetSmoothNoiseMultiplier(targetNode, HasSuggestedWidth(splitType, out _));

            // Narrow the banks near junctions, but never below the floor.
            int distToJunction = GetDistanceToJunctionNode(targetNode);
            if (distToJunction == 1) safeOffset = Mathf.Min(safeOffset, typeBase * JunctionNarrowingNear);
            else if (distToJunction == 2) safeOffset = Mathf.Min(safeOffset, typeBase * JunctionNarrowingFar);

            centreAdjacency.TryGetValue(targetNode.id, out List<int> neighbours);
            foreach (var node in graphData.nodes)
            {
                if (node.id == targetNode.id) continue;

                Vector2 candLeft = targetNode.position + normalLeft * safeOffset;
                Vector2 candRight = targetNode.position - normalLeft * safeOffset;

                float distLeft = Vector2.Distance(candLeft, node.position);
                float distRight = Vector2.Distance(candRight, node.position);
                float minCurrentDist = Mathf.Min(distLeft, distRight);
                if (minCurrentDist >= minNodeClearance) continue;

                // The node's own neighbours along the centre line never narrow it
                bool isNeighbor = neighbours != null && neighbours.Contains(node.id);
                if (!isNeighbor)
                {
                    float reducedOffset = Vector2.Distance(targetNode.position, node.position) * ClearanceShrink;
                    if (reducedOffset < safeOffset)
                    {
                        safeOffset = reducedOffset;
                    }
                }
            }

            float result = Mathf.Max(FloorHalfOffsetFor(splitType), safeOffset);

            // Next to another object both narrow, in proportion to their widths, to keep a cell
            // between their banks. This may go below the type's floor, down to one cell either side.
            if (!NearBridge(targetNode.position))
            {
                float d = NearestForeignSegment(targetNode, out _, out string otherType);
                if (d < float.MaxValue)
                {
                    float mine = BaseHalfOffsetFor(splitType);
                    float theirs = BaseHalfOffsetFor(otherType);
                    float cap = (d - objectClearance) * mine / (mine + theirs);
                    if (cap < result) result = Mathf.Max(narrowHalfOffset, cap);
                }
            }

            return result;
        }
        // Pushes centre lines of different objects apart where even their narrowest banks - one cell
        // either side, with a cell between the objects - would not fit. Narrowing handles the rest.
        private void PushApartCloseObjects()
        {
            const int MaxPasses = 6;
            float minGap = 2f * narrowHalfOffset + objectClearance;

            Dictionary<int, List<int>> chainNeighbours = new Dictionary<int, List<int>>();
            foreach (var seg in centreSegments)
            {
                if (!chainNeighbours.ContainsKey(seg.fromNodeId)) chainNeighbours[seg.fromNodeId] = new List<int>();
                if (!chainNeighbours.ContainsKey(seg.toNodeId)) chainNeighbours[seg.toNodeId] = new List<int>();
                chainNeighbours[seg.fromNodeId].Add(seg.toNodeId);
                chainNeighbours[seg.toNodeId].Add(seg.fromNodeId);
            }

            // Ends of a run, border nodes and bridge surroundings stay where they are
            bool Pinned(MapNode n)
            {
                if (!chainNeighbours.TryGetValue(n.id, out List<int> nb) || nb.Count < 2) return true;
                return IsOnBorder(n.position) || NearBridge(n.position);
            }

            Vector2 ClampInside(Vector2 p)
            {
                float m = cellSize * 0.5f;
                return new Vector2(Mathf.Clamp(p.x, m, maxX - m), Mathf.Clamp(p.y, m, maxY - m));
            }

            for (int pass = 0; pass < MaxPasses; pass++)
            {
                bool moved = false;
                foreach (var node in candidateNodes)
                {
                    float d = NearestForeignSegment(node, out Vector2 closest, out _);
                    if (d >= minGap || d < 0.01f || Pinned(node)) continue;

                    // Each object moves half the shortfall; the other object's nodes take the other half
                    Vector2 push = (node.position - closest).normalized * ((minGap - d) * 0.5f);
                    node.position = ClampInside(node.position + push);

                    foreach (int nb in chainNeighbours[node.id])
                    {
                        MapNode neighbour = centreNodes[nb];
                        if (!Pinned(neighbour)) neighbour.position = ClampInside(neighbour.position + push * 0.5f);
                    }
                    moved = true;
                }
                if (!moved) break;
            }

            foreach (var node in candidateNodes)
            {
                if (NearBridge(node.position)) continue;
                if (NearestForeignSegment(node, out _, out _) < minGap)
                {
                    PcgLog.Warning(PcgLog.EdgeSplitting, $"Splitting objects are still too close to fit their banks near {node.position}.");
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Bank corners around a junction: arms sorted by angle, corner i sits between arm i and arm i+1,
    /// where the offset banks of the two arms meet.
    /// </summary>
    private class JunctionCorners
    {
        public Vector2 centre;
        public List<int> arms = new List<int>();          // neighbour node ids, sorted by angle
        public List<MapNode> corners = new List<MapNode>();

        public bool TryGetBanks(int neighbourId, Vector2 leftNormal, Dictionary<int, MapNode> nodes, out int left, out int right)
        {
            left = right = -1;
            int i = arms.IndexOf(neighbourId);
            if (i < 0 || !nodes.ContainsKey(neighbourId)) return false;

            Vector2 d = nodes[neighbourId].position - centre;
            Vector2 ccwSide = new Vector2(-d.y, d.x);
            int ccw = corners[i].id;
            int cw = corners[(i - 1 + arms.Count) % arms.Count].id;

            bool leftIsCcw = Vector2.Dot(leftNormal, ccwSide) >= 0f;
            left = leftIsCcw ? ccw : cw;
            right = leftIsCcw ? cw : ccw;
            return true;
        }
    }

    private static JunctionCorners BuildJunctionCorners(MapNode centre, List<MapEdge> armEdges, Dictionary<int, MapNode> nodes,
                                                        float halfWidth, ref int nextNodeId)
    {
        List<(int id, float angle)> arms = new List<(int, float)>();
        foreach (var e in armEdges)
        {
            int other = (e.fromNodeId == centre.id) ? e.toNodeId : e.fromNodeId;
            if (other == centre.id || !nodes.ContainsKey(other) || arms.Exists(a => a.id == other)) continue;
            Vector2 d = nodes[other].position - centre.position;
            if (d.sqrMagnitude < 0.0001f) continue;
            arms.Add((other, Mathf.Atan2(d.y, d.x)));
        }
        if (arms.Count < 3) return null;
        arms.Sort((a, b) => a.angle.CompareTo(b.angle));

        JunctionCorners jc = new JunctionCorners { centre = centre.position };
        for (int i = 0; i < arms.Count; i++)
        {
            float a0 = arms[i].angle;
            float a1 = arms[(i + 1) % arms.Count].angle;
            float gap = a1 - a0;
            if (gap <= 0f) gap += 2f * Mathf.PI;

            // Where the two offset banks meet: along the bisector, halfWidth / sin(gap / 2) out.
            // Very narrow gaps would push it far down the arms, so it is capped.
            float mid = a0 + gap * 0.5f;
            float dist = Mathf.Min(halfWidth / Mathf.Max(0.2f, Mathf.Sin(gap * 0.5f)), halfWidth * 2.5f);

            jc.arms.Add(arms[i].id);
            jc.corners.Add(new MapNode
            {
                id = nextNodeId++,
                position = centre.position + new Vector2(Mathf.Cos(mid), Mathf.Sin(mid)) * dist,
                typeName = centre.typeName,
                isTempNode = false,
                bankSide = BankSide.None,
                junctionId = centre.id
            });
        }
        return jc;
    }

    private struct BankShrink
    {
        public Vector2 centre;
        public Vector2 normalLeft;
        public float offset;
        public float floor;
    }

    /// <summary>
    /// Where a left and a right bank of the same type cross, moves both banks of every centre node
    /// involved back towards the centre line, a step at a time and never below the type's floor,
    /// until the crossing is gone. Only banks of types with a suggested width are touched, so
    /// default-width output is unchanged.
    /// </summary>
    private static void NarrowCrossingBanks(List<MapEdge> edges, Dictionary<int, MapNode> nodes,
        Dictionary<int, (MapNode left, MapNode right)> splitMap, Dictionary<int, BankShrink> shrinkable, float maxX, float maxY)
    {
        const int MaxPasses = 6;
        const float Step = 0.75f;

        Dictionary<int, int> centreOf = new Dictionary<int, int>();
        foreach (var kv in splitMap)
        {
            centreOf[kv.Value.left.id] = kv.Key;
            centreOf[kv.Value.right.id] = kv.Key;
        }

        List<MapEdge> banks = edges.FindAll(e => e.bankSide != BankSide.None &&
            nodes.ContainsKey(e.fromNodeId) && nodes.ContainsKey(e.toNodeId));

        for (int pass = 0; pass < MaxPasses; pass++)
        {
            HashSet<int> toShrink = new HashSet<int>();

            for (int i = 0; i < banks.Count; i++)
            {
                MapEdge a = banks[i];
                for (int j = i + 1; j < banks.Count; j++)
                {
                    MapEdge b = banks[j];
                    if (a.edgeType != b.edgeType || a.bankSide == b.bankSide) continue;
                    if (a.fromNodeId == b.fromNodeId || a.fromNodeId == b.toNodeId ||
                        a.toNodeId == b.fromNodeId || a.toNodeId == b.toNodeId) continue;

                    if (!BanksCross(nodes[a.fromNodeId].position, nodes[a.toNodeId].position,
                                                    nodes[b.fromNodeId].position, nodes[b.toNodeId].position, out _)) continue;

                    int[] ends = { a.fromNodeId, a.toNodeId, b.fromNodeId, b.toNodeId };
                    foreach (int id in ends)
                    {
                        if (centreOf.TryGetValue(id, out int centre) && shrinkable.ContainsKey(centre)) toShrink.Add(centre);
                    }
                }
            }

            bool moved = false;
            foreach (int centre in toShrink)
            {
                BankShrink sh = shrinkable[centre];
                float next = Mathf.Max(sh.floor, sh.offset * Step);
                if (next >= sh.offset - 0.01f) continue;

                sh.offset = next;
                shrinkable[centre] = sh;

                var (left, right) = splitMap[centre];
                Vector2 l = sh.centre + sh.normalLeft * next;
                Vector2 r = sh.centre - sh.normalLeft * next;
                left.position = new Vector2(Mathf.Clamp(l.x, 0f, maxX), Mathf.Clamp(l.y, 0f, maxY));
                right.position = new Vector2(Mathf.Clamp(r.x, 0f, maxX), Mathf.Clamp(r.y, 0f, maxY));
                moved = true;
            }

            if (!moved) break;
        }
    }

    /// <summary>
    /// Travel direction at every node of every splitting chain, obtained by walking each chain
    /// end to end. Deriving it per node from incident edges makes its sign depend on how each
    /// edge happens to be stored, and it collapses entirely at a near-hairpin turn where the
    /// incoming and outgoing directions cancel. Either case mirrors the bank normal for one node
    /// and drops a "left" node straight onto the right bank.
    /// </summary>
    private static Dictionary<int, Vector2> ComputeChainTangents(List<MapEdge> edges, Dictionary<int, MapNode> nodes)
    {
        Dictionary<int, List<int>> adj = new Dictionary<int, List<int>>();
        foreach (var e in edges)
        {
            if (e.fromNodeId == e.toNodeId) continue;
            if (!nodes.ContainsKey(e.fromNodeId) || !nodes.ContainsKey(e.toNodeId)) continue;

            if (!adj.ContainsKey(e.fromNodeId)) adj[e.fromNodeId] = new List<int>();
            if (!adj.ContainsKey(e.toNodeId)) adj[e.toNodeId] = new List<int>();
            if (!adj[e.fromNodeId].Contains(e.toNodeId)) adj[e.fromNodeId].Add(e.toNodeId);
            if (!adj[e.toNodeId].Contains(e.fromNodeId)) adj[e.toNodeId].Add(e.fromNodeId);
        }

        // How each edge is actually stored. The tile builder walks a bank in stored from->to
        // order, so the chain has to be walked that way too: the walk direction decides which
        // physical side gets tagged Left, and if the two disagree the banks come out mirrored.
        HashSet<long> stored = new HashSet<long>();
        foreach (var e in edges) stored.Add(DirectedKey(e.fromNodeId, e.toNodeId));

        Dictionary<int, Vector2> tangents = new Dictionary<int, Vector2>();
        HashSet<long> walked = new HashSet<long>();

        // Open chains first, so closed loops only pick up whatever is left over.
        List<int> starts = new List<int>();
        foreach (var kv in adj) if (kv.Value.Count != 2) starts.Add(kv.Key);
        foreach (var kv in adj) starts.Add(kv.Key);

        foreach (int start in starts)
        {
            if (!adj.ContainsKey(start)) continue;

            foreach (int first in adj[start])
            {
                if (walked.Contains(EdgeKey(start, first))) continue;

                List<int> chain = new List<int> { start };
                int prev = start;
                int curr = first;

                while (true)
                {
                    walked.Add(EdgeKey(prev, curr));
                    chain.Add(curr);

                    if (!adj.ContainsKey(curr) || adj[curr].Count != 2) break;
                    int next = (adj[curr][0] == prev) ? adj[curr][1] : adj[curr][0];
                    if (walked.Contains(EdgeKey(curr, next))) break;

                    prev = curr;
                    curr = next;
                }

                AlignChainToStoredDirection(chain, stored);
                AssignChainTangents(chain, nodes, tangents);
            }
        }

        return tangents;
    }

    /// <summary>
    /// Flips the chain if it was walked against the way its edges are stored, so the bank
    /// normal agrees with the direction the tile builder will later travel in.
    /// </summary>
    private static void AlignChainToStoredDirection(List<int> chain, HashSet<long> stored)
    {
        int agree = 0;
        int disagree = 0;

        for (int i = 0; i < chain.Count - 1; i++)
        {
            if (stored.Contains(DirectedKey(chain[i], chain[i + 1]))) agree++;
            else if (stored.Contains(DirectedKey(chain[i + 1], chain[i]))) disagree++;
        }

        if (disagree > agree) chain.Reverse();
    }

    private static long EdgeKey(int a, int b)
    {
        int lo = (a < b) ? a : b;
        int hi = (a < b) ? b : a;
        return ((long)lo << 32) | (uint)hi;
    }

    private static long DirectedKey(int from, int to)
    {
        return ((long)from << 32) | (uint)to;
    }

    private static void AssignChainTangents(List<int> chain, Dictionary<int, MapNode> nodes, Dictionary<int, Vector2> tangents)
    {
        if (chain.Count < 2) return;

        Vector2 previous = Vector2.zero;

        for (int i = 0; i < chain.Count; i++)
        {
            Vector2 pos = nodes[chain[i]].position;
            Vector2 back = (i > 0) ? (pos - nodes[chain[i - 1]].position).normalized : Vector2.zero;
            Vector2 fwd = (i < chain.Count - 1) ? (nodes[chain[i + 1]].position - pos).normalized : Vector2.zero;

            Vector2 t = back + fwd;

            // Near-hairpin: back and fwd cancel. Carry the chain direction instead of an
            // arbitrary axis, which would mirror the bank normal for this one node.
            if (t.sqrMagnitude < 0.01f) t = (fwd.sqrMagnitude > 0.01f) ? fwd : back;
            if (t.sqrMagnitude < 0.01f) t = previous;
            if (t.sqrMagnitude < 0.01f) continue;

            t = t.normalized;

            // Keep the direction monotone along the chain, so left and right never swap sides.
            if (previous.sqrMagnitude > 0.01f && Vector2.Dot(t, previous) < 0f) t = -t;

            previous = t;
            if (!tangents.ContainsKey(chain[i])) tangents[chain[i]] = t;
        }
    }

    /// <summary>
    /// Centres every bridge node in its cell and collapses the waypoints that ended up inside the
    /// 3x3 footprint or the ring of stubs around it. Left there, the banks would be routed through
    /// the prefab instead of into its corner tiles.
    /// </summary>
    private static void ClearBridgeSurroundings(GraphData graphData, float cellSize)
    {
        List<Vector2Int> bridgeCells = new List<Vector2Int>();
        foreach (var node in graphData.nodes)
        {
            if (!GraphRules.IsBridgeNode(node)) continue;

            int cx = Mathf.FloorToInt(node.position.x / cellSize);
            int cy = Mathf.FloorToInt(node.position.y / cellSize);
            node.position = new Vector2((cx + 0.5f) * cellSize, (cy + 0.5f) * cellSize);
            bridgeCells.Add(new Vector2Int(cx, cy));
        }

        if (bridgeCells.Count == 0) return;

        bool changed = true;
        while (changed)
        {
            changed = false;

            foreach (var node in graphData.nodes)
            {
                if (node.isTempNode || GraphRules.IsAnchorNode(node)) continue;

                Vector2Int cell = new Vector2Int(
                    Mathf.FloorToInt(node.position.x / cellSize),
                    Mathf.FloorToInt(node.position.y / cellSize));

                if (!bridgeCells.Exists(b => GraphRules.IsInBridgeFootprint(cell, b, 1))) continue;

                List<MapEdge> incident = graphData.edges.FindAll(e => e.fromNodeId == node.id || e.toNodeId == node.id);
                if (incident.Count != 2) continue;

                MapEdge e0 = incident[0];
                MapEdge e1 = incident[1];
                if (e0.edgeType != e1.edgeType) continue;

                int a = (e0.fromNodeId == node.id) ? e0.toNodeId : e0.fromNodeId;
                int b = (e1.fromNodeId == node.id) ? e1.toNodeId : e1.fromNodeId;
                if (a == b) continue;

                // Keep the stored direction of the chain: a -> node -> b becomes a -> b
                int from = (e0.toNodeId == node.id) ? a : b;
                int to = (e0.toNodeId == node.id) ? b : a;

                graphData.edges.Remove(e0);
                graphData.edges.Remove(e1);

                bool exists = graphData.edges.Exists(e =>
                    (e.fromNodeId == from && e.toNodeId == to) ||
                    (e.fromNodeId == to && e.toNodeId == from));
                if (!exists)
                {
                    graphData.edges.Add(new MapEdge { fromNodeId = from, toNodeId = to, edgeType = e0.edgeType, bankSide = e0.bankSide });
                }

                graphData.nodes.Remove(node);
                changed = true;
                break;
            }
        }
    }

    private static void UntangleAllBankLines(List<MapNode> nodes, List<MapEdge> edges)
    {
        Dictionary<int, MapNode> dict = new Dictionary<int, MapNode>();
        foreach (var n in nodes) dict[n.id] = n;

        for (int i = 0; i < edges.Count; i++)
        {
            MapEdge e1 = edges[i];
            if (!dict.ContainsKey(e1.fromNodeId) || !dict.ContainsKey(e1.toNodeId)) continue;

            for (int j = i + 1; j < edges.Count; j++)
            {
                MapEdge e2 = edges[j];
                if (e1.edgeType != e2.edgeType) continue;

                // Both banks of one road share an edgeType, so matching on type alone would
                // let a left-bank node be swapped onto the right bank. Only untangle a bank
                // against itself.
                if (e1.bankSide != e2.bankSide) continue;

                if (e1.fromNodeId == e2.fromNodeId || e1.fromNodeId == e2.toNodeId ||
                    e1.toNodeId == e2.fromNodeId || e1.toNodeId == e2.toNodeId) continue;

                if (!dict.ContainsKey(e2.fromNodeId) || !dict.ContainsKey(e2.toNodeId)) continue;

                // Re-read each time: a previous swap in this loop may have moved these nodes.
                Vector2 a1 = dict[e1.fromNodeId].position;
                Vector2 a2 = dict[e1.toNodeId].position;
                Vector2 b1 = dict[e2.fromNodeId].position;
                Vector2 b2 = dict[e2.toNodeId].position;

                if (BanksCross(a1, a2, b1, b2, out Vector2 intersection))
                {
                    // Bridge corners and stubs are fixed to the prefab's tiles
                    if (GraphRules.IsAnchorNode(dict[e1.toNodeId]) || GraphRules.IsAnchorNode(dict[e2.fromNodeId])) continue;

                    // Swap the two crossing endpoints to uncross, rather than
                    // collapsing both onto the intersection point
                    Vector2 tmp = dict[e1.toNodeId].position;
                    dict[e1.toNodeId].position = dict[e2.fromNodeId].position;
                    dict[e2.fromNodeId].position = tmp;
                }
            }
        }
    }

    /// <summary>
    /// Groups split nodes into objects: runs connected by splitting edges between split nodes. Runs
    /// that only meet at a node which is not split (a bridge, a junction of two types) stay separate.
    /// </summary>
    private static Dictionary<int, int> FindSplitObjects(List<MapNode> splitNodes, List<MapEdge> splittingEdges)
    {
        DisjointSet sets = new DisjointSet();
        foreach (var n in splitNodes) sets.Add(n.id);

        foreach (var e in splittingEdges)
        {
            if (sets.Contains(e.fromNodeId) && sets.Contains(e.toNodeId)) sets.Union(e.fromNodeId, e.toNodeId);
        }

        Dictionary<int, int> objectOf = new Dictionary<int, int>();
        foreach (var n in splitNodes) objectOf[n.id] = sets.Find(n.id);
        return objectOf;
    }

    private static bool ShouldSplitNode(MapNode node, Dictionary<int, List<MapEdge>> edgesOfNode, HashSet<string> splittingTypes)
    {
        if (node == null) return false;
        if (GraphRules.IsAnchorNode(node)) return false;

        if (!edgesOfNode.TryGetValue(node.id, out List<MapEdge> connected) || connected.Count == 0) return false;

        HashSet<string> connectedSplittingTypes = new HashSet<string>();
        foreach (var edge in connected)
        {
            if (splittingTypes.Contains(edge.edgeType))
            {
                connectedSplittingTypes.Add(edge.edgeType);
            }
        }

        if (connectedSplittingTypes.Count == 0) return false;

        if (connectedSplittingTypes.Count >= 2) return false;

        return true;
    }

    private static void SplitBridgeNodesIntoCorners(
        GraphData graphData,
        List<MapNode> finalNodes,
        List<MapEdge> finalEdges,
        Dictionary<int, MapNode> allNodesDict,
        ref int nextNodeId,
        float cellSize,
        List<BridgeApproachSeed> seeds,
        Dictionary<int, List<int>> centreAdjacency)
    {
        if (graphData == null || graphData.nodes == null) return;

        List<MapNode> bridgeNodes = new List<MapNode>();
        foreach (var node in graphData.nodes)
        {
            if (GraphRules.IsBridgeNode(node))
            {
                bridgeNodes.Add(node);
            }
        }

        if (bridgeNodes.Count == 0) return;

        // Centre nodes whose banks were already pulled onto one bridge's axis; another bridge must not move them again
        HashSet<int> alignedCentres = new HashSet<int>();

        foreach (var bridgeNode in bridgeNodes)
        {
            List<MapEdge> incident = finalEdges.FindAll(e => e.fromNodeId == bridgeNode.id || e.toNodeId == bridgeNode.id);
            if (incident.Count < 2) continue;

            // Each approach - both banks of a split edge, or a single edge - takes one side of the
            // prefab as a whole. Picking a side per bank edge splits a diagonal approach over two sides.
            List<BridgeApproach> approaches = BuildApproaches(bridgeNode, incident, seeds, centreAdjacency, allNodesDict);
            AssignApproachSides(approaches);

            // Which type crosses east-west decides how the tile builder rotates the bridge prefab
            bridgeNode.bridgeHorizontalType = PickHorizontalType(approaches);
            // Corners sit in the centres of the 3x3 prefab's corner tiles (the bridge node was
            // already centred in its cell by ClearBridgeSurroundings)
            Vector2 centre = bridgeNode.position;
            float reach = GraphRules.BridgeFootprintHalf * cellSize;

            float leftX = centre.x - reach;
            float rightX = centre.x + reach;
            float topY = centre.y - reach;
            float bottomY = centre.y + reach;

            string cornerTypeName = !string.IsNullOrEmpty(bridgeNode.typeName) ? bridgeNode.typeName : "Bridge";

            // nextNodeId is a ref parameter, which a local function cannot use, so the id is passed in
            MapNode AddCorner(int id, float x, float y)
            {
                MapNode corner = new MapNode
                {
                    id = id,
                    position = new Vector2(x, y),
                    typeName = cornerTypeName,
                    isTempNode = false,
                    isBridgeCorner = true,
                    bankSide = BankSide.None
                };
                finalNodes.Add(corner);
                allNodesDict[corner.id] = corner;
                return corner;
            }

            MapNode nodeTL = AddCorner(nextNodeId++, leftX, topY);
            MapNode nodeTR = AddCorner(nextNodeId++, rightX, topY);
            MapNode nodeBL = AddCorner(nextNodeId++, leftX, bottomY);
            MapNode nodeBR = AddCorner(nextNodeId++, rightX, bottomY);

            BridgeRouting routing = new BridgeRouting
            {
                bridgeNodeId = bridgeNode.id,
                centre = centre,
                cellSize = cellSize,
                maxX = GenerationDefaults.GridWidth(graphData) * cellSize,
                maxY = GenerationDefaults.GridHeight(graphData) * cellSize,
                nodes = finalNodes,
                edges = finalEdges,
                allNodesDict = allNodesDict
            };

            MapNode[] sideCornerA = { nodeTL, nodeBL, nodeTL, nodeTR };
            MapNode[] sideCornerB = { nodeTR, nodeBR, nodeBL, nodeBR };
            List<BridgeLead> leads = new List<BridgeLead>();

            for (int side = 0; side < SideNormals.Length; side++)
            {
                List<BridgeApproach> onSide = approaches.FindAll(a => a.side == side);
                if (onSide.Count == 0) continue;

                Vector2 outward = SideNormals[side];
                MapNode cornerA = sideCornerA[side];
                MapNode cornerB = sideCornerB[side];

                if (onSide.Count == 1 && onSide[0].IsPair)
                {
                    BridgeApproach approach = onSide[0];

                    // The bank running on the left of outward travel takes the corner on that side
                    Vector2 leftOfOutward = new Vector2(-outward.y, outward.x);
                    bool cornerAIsLeft = Vector2.Dot(cornerA.position - centre, leftOfOutward) > 0f;
                    MapEdge leftRunning = approach.leftBankIsLeftOfOutward ? approach.left : approach.right;
                    MapEdge rightRunning = approach.leftBankIsLeftOfOutward ? approach.right : approach.left;
                    MapEdge edgeForA = cornerAIsLeft ? leftRunning : rightRunning;
                    MapEdge edgeForB = cornerAIsLeft ? rightRunning : leftRunning;

                    BridgeLead lead = AlignApproachWithStubs(approach, ref edgeForA, ref edgeForB, cornerA, cornerB,
                                                             outward, routing, alignedCentres, ref nextNodeId);
                    if (lead != null) leads.Add(lead);

                    RouteBranchEdges(new List<MapEdge> { edgeForA, edgeForB }, cornerA, cornerB, outward, routing, ref nextNodeId, true);
                }
                else
                {
                    List<MapEdge> branch = new List<MapEdge>();
                    foreach (var approach in onSide) branch.AddRange(approach.Edges);
                    RouteBranchEdges(branch, cornerA, cornerB, outward, routing, ref nextNodeId, false);
                }
            }

            ResolveForeignCrossingsNearBridge(leads, routing);

            finalEdges.Add(new MapEdge { fromNodeId = nodeTL.id, toNodeId = nodeTR.id, edgeType = cornerTypeName, bankSide = BankSide.None });
            finalEdges.Add(new MapEdge { fromNodeId = nodeTR.id, toNodeId = nodeBR.id, edgeType = cornerTypeName, bankSide = BankSide.None });
            finalEdges.Add(new MapEdge { fromNodeId = nodeBR.id, toNodeId = nodeBL.id, edgeType = cornerTypeName, bankSide = BankSide.None });
            finalEdges.Add(new MapEdge { fromNodeId = nodeBL.id, toNodeId = nodeTL.id, edgeType = cornerTypeName, bankSide = BankSide.None });
        }
    }

    // Outward normals of the prefab's sides: top, bottom, left, right (the editor's Y grows downwards)
    private static readonly Vector2[] SideNormals =
    {
        new Vector2(0f, -1f),
        new Vector2(0f, 1f),
        new Vector2(-1f, 0f),
        new Vector2(1f, 0f)
    };

    private static bool IsHorizontalSide(int side) => side >= 2;

    private struct BridgeApproachSeed
    {
        public int bridgeId;
        public int centreId;
        public MapEdge left;
        public MapEdge right;
    }

    private class BridgeApproach
    {
        public string type;
        public MapEdge left;
        public MapEdge right;
        public MapEdge single;          // an unsplit edge, or a bank whose partner does not reach the bridge
        public int centreId = -1;
        public bool centreIsChainEnd;
        public Vector2 direction;       // away from the bridge, along the centre line
        public bool leftBankIsLeftOfOutward = true;
        public int side = -1;

        public bool IsPair => left != null && right != null;

        public IEnumerable<MapEdge> Edges
        {
            get
            {
                if (IsPair) { yield return left; yield return right; }
                else if (single != null) yield return single;
            }
        }
    }

    /// <summary>The two bank nodes lined up with a side's stubs, so they can be pushed further out later.</summary>
    private class BridgeLead
    {
        public MapNode a;
        public MapNode b;
        public Vector2 outward;
    }

    private static int OtherEnd(MapEdge edge, int nodeId) => (edge.fromNodeId == nodeId) ? edge.toNodeId : edge.fromNodeId;

    /// <summary>The neighbour of <paramref name="curr"/> along an unforked centre line, or -1 at a fork or chain end.</summary>
    private static int NextCentre(int curr, int prev, Dictionary<int, List<int>> centreAdjacency)
    {
        if (!centreAdjacency.TryGetValue(curr, out List<int> adj) || adj.Count != 2) return -1;
        int next = (adj[0] == prev) ? adj[1] : adj[0];
        return (next == prev) ? -1 : next;
    }

    private static List<BridgeApproach> BuildApproaches(MapNode bridge, List<MapEdge> incident, List<BridgeApproachSeed> seeds,
        Dictionary<int, List<int>> centreAdjacency, Dictionary<int, MapNode> nodes)
    {
        List<BridgeApproach> approaches = new List<BridgeApproach>();
        HashSet<MapEdge> covered = new HashSet<MapEdge>();

        foreach (var seed in seeds)
        {
            if (seed.bridgeId != bridge.id) continue;
            if (!incident.Contains(seed.left) || !incident.Contains(seed.right)) continue;
            if (!nodes.TryGetValue(seed.centreId, out MapNode c1)) continue;

            int c2 = NextCentre(seed.centreId, bridge.id, centreAdjacency);
            BridgeApproach approach = new BridgeApproach
            {
                type = seed.left.edgeType ?? "",
                left = seed.left,
                right = seed.right,
                centreId = seed.centreId,
                centreIsChainEnd = c2 < 0,
                direction = CentrelineDirection(bridge, seed.centreId, centreAdjacency, nodes)
            };

            // Which side of the centre line the Left bank runs on, seen travelling away from the bridge.
            // The two bank nodes sit across the chain tangent, so this holds even when the road turns
            // hard just before the bridge, where comparing bank positions flips.
            Vector2 outwardLocal = (c1.position - bridge.position).normalized;
            if (c2 >= 0 && nodes.ContainsKey(c2)) outwardLocal += (nodes[c2].position - c1.position).normalized;

            if (nodes.TryGetValue(OtherEnd(seed.left, bridge.id), out MapNode leftNode) &&
                nodes.TryGetValue(OtherEnd(seed.right, bridge.id), out MapNode rightNode))
            {
                Vector2 across = leftNode.position - rightNode.position;
                float cross = outwardLocal.x * across.y - outwardLocal.y * across.x;
                if (Mathf.Abs(cross) > 0.001f) approach.leftBankIsLeftOfOutward = cross > 0f;
            }

            approaches.Add(approach);
            covered.Add(seed.left);
            covered.Add(seed.right);
        }

        foreach (var edge in incident)
        {
            if (covered.Contains(edge)) continue;
            if (!nodes.TryGetValue(OtherEnd(edge, bridge.id), out MapNode other)) continue;

            Vector2 delta = other.position - bridge.position;
            if (delta.sqrMagnitude < 0.001f) continue;

            approaches.Add(new BridgeApproach { type = edge.edgeType ?? "", single = edge, direction = delta.normalized });
        }

        return approaches;
    }

    /// <summary>
    /// Direction an approach leaves the bridge in, averaged over the first few centre nodes. A single
    /// node is not enough when the road bends right next to the bridge.
    /// </summary>
    private static Vector2 CentrelineDirection(MapNode bridge, int firstId, Dictionary<int, List<int>> centreAdjacency,
                                               Dictionary<int, MapNode> nodes)
    {
        const int Lookahead = 3;

        Vector2 sum = Vector2.zero;
        int prev = bridge.id;
        int curr = firstId;

        for (int i = 0; i < Lookahead && curr >= 0; i++)
        {
            if (!nodes.TryGetValue(curr, out MapNode node)) break;

            Vector2 delta = node.position - bridge.position;
            if (delta.sqrMagnitude > 0.001f) sum += delta.normalized;

            int next = NextCentre(curr, prev, centreAdjacency);
            prev = curr;
            curr = next;
        }

        return (sum.sqrMagnitude > 0.0001f) ? sum.normalized : Vector2.right;
    }

    /// <summary>
    /// Puts every approach on its own side of the prefab, closest to the direction it actually comes
    /// from, while each type runs straight through (both of its approaches on one axis). Tries every
    /// assignment, which is cheap for the handful of approaches a bridge has.
    /// </summary>
    private static void AssignApproachSides(List<BridgeApproach> approaches)
    {
        const int MaxExhaustive = 7;

        int count = approaches.Count;
        if (count == 0) return;

        if (count > MaxExhaustive)
        {
            foreach (var approach in approaches)
            {
                float best = float.MinValue;
                for (int side = 0; side < SideNormals.Length; side++)
                {
                    float dot = Vector2.Dot(approach.direction, SideNormals[side]);
                    if (dot > best) { best = dot; approach.side = side; }
                }
            }
            return;
        }

        int[] current = new int[count];
        int[] bestSides = new int[count];
        float bestCost = float.MaxValue;

        int combinations = 1 << (2 * count);
        for (int code = 0; code < combinations; code++)
        {
            for (int i = 0; i < count; i++) current[i] = (code >> (2 * i)) & 3;

            float cost = AssignmentCost(approaches, current);
            if (cost < bestCost)
            {
                bestCost = cost;
                System.Array.Copy(current, bestSides, count);
            }
        }

        for (int i = 0; i < count; i++) approaches[i].side = bestSides[i];
    }

    private static float AssignmentCost(List<BridgeApproach> approaches, int[] sides)
    {
        // Two approaches on one side cannot both go through that side's stubs
        const float SharedSidePenalty = 10f;
        // The prefab carries each type straight across, so its approaches belong on one axis
        const float BentTypePenalty = 3f;

        float cost = 0f;
        for (int i = 0; i < approaches.Count; i++)
        {
            cost += 1f - Vector2.Dot(approaches[i].direction, SideNormals[sides[i]]);

            for (int j = i + 1; j < approaches.Count; j++)
            {
                if (sides[i] == sides[j]) cost += SharedSidePenalty;
                else if (approaches[i].type == approaches[j].type &&
                         IsHorizontalSide(sides[i]) != IsHorizontalSide(sides[j])) cost += BentTypePenalty;
            }
        }
        return cost;
    }

    /// <summary>The type whose approaches mostly ended up east-west, split banks counting double; null if none.</summary>
    private static string PickHorizontalType(List<BridgeApproach> approaches)
    {
        Dictionary<string, int> score = new Dictionary<string, int>();
        List<string> order = new List<string>();

        foreach (var approach in approaches)
        {
            if (approach.side < 0) continue;
            if (!score.ContainsKey(approach.type)) { score[approach.type] = 0; order.Add(approach.type); }

            int weight = approach.IsPair ? 2 : 1;
            score[approach.type] += IsHorizontalSide(approach.side) ? weight : -weight;
        }

        string best = null;
        int bestScore = 0;
        foreach (var type in order)
        {
            if (score[type] > bestScore) { bestScore = score[type]; best = type; }
        }
        return best;
    }

    /// <summary>
    /// Places the two bank nodes next to the bridge straight out from the side's stubs, so both banks
    /// leave the prefab along the side's axis before turning to wherever the road goes. A centre node
    /// close to the bridge has its own bank nodes moved there; one further away keeps them, and a new
    /// pair of lead nodes is inserted instead. Returns the pair, or null when it would leave the map.
    /// </summary>
    private static BridgeLead AlignApproachWithStubs(BridgeApproach approach, ref MapEdge edgeForA, ref MapEdge edgeForB,
        MapNode cornerA, MapNode cornerB, Vector2 outward, BridgeRouting routing, HashSet<int> alignedCentres, ref int nextNodeId)
    {
        Dictionary<int, MapNode> nodes = routing.allNodesDict;
        if (!nodes.TryGetValue(approach.centreId, out MapNode centreNode)) return null;

        float cell = routing.cellSize;
        float reach = GraphRules.BridgeFootprintHalf * cell;

        // One tile beyond the stubs, which sit one tile beyond the corners
        float minLead = reach + 2f * cell;
        float dist = Vector2.Distance(centreNode.position, routing.centre);

        bool moveExisting = dist <= minLead + 1.5f * cell
                            && !approach.centreIsChainEnd
                            && !alignedCentres.Contains(approach.centreId);

        float lead = moveExisting ? Mathf.Max(minLead, Mathf.Round(dist / cell) * cell) : minLead;
        Vector2 posA = cornerA.position + outward * (lead - reach);
        Vector2 posB = cornerB.position + outward * (lead - reach);
        if (!InsideWorld(posA, routing) || !InsideWorld(posB, routing)) return null;

        if (moveExisting)
        {
            if (!nodes.TryGetValue(OtherEnd(edgeForA, routing.bridgeNodeId), out MapNode nodeA) ||
                !nodes.TryGetValue(OtherEnd(edgeForB, routing.bridgeNodeId), out MapNode nodeB)) return null;

            nodeA.position = posA;
            nodeB.position = posB;
            alignedCentres.Add(approach.centreId);
            return new BridgeLead { a = nodeA, b = nodeB, outward = outward };
        }

        MapNode leadA = InsertLead(ref edgeForA, posA, routing, ref nextNodeId);
        MapNode leadB = InsertLead(ref edgeForB, posB, routing, ref nextNodeId);
        leadA.bankPartnerId = leadB.id;
        leadB.bankPartnerId = leadA.id;
        return new BridgeLead { a = leadA, b = leadB, outward = outward };
    }

    /// <summary>Splits a bank edge ending at the bridge with a new node; <paramref name="edge"/> becomes the part touching the bridge.</summary>
    private static MapNode InsertLead(ref MapEdge edge, Vector2 position, BridgeRouting routing, ref int nextNodeId)
    {
        MapNode lead = new MapNode
        {
            id = nextNodeId++,
            position = position,
            typeName = edge.edgeType,
            isTempNode = false,
            bankSide = edge.bankSide
        };
        routing.nodes.Add(lead);
        routing.allNodesDict[lead.id] = lead;

        // Keep the stored direction of the chain: x -> bridge becomes x -> lead -> bridge
        bool towardBridge = edge.toNodeId == routing.bridgeNodeId;
        RetargetBridgeEnd(edge, routing.bridgeNodeId, lead.id);

        MapEdge inner = new MapEdge
        {
            fromNodeId = towardBridge ? lead.id : routing.bridgeNodeId,
            toNodeId = towardBridge ? routing.bridgeNodeId : lead.id,
            edgeType = edge.edgeType,
            bankSide = edge.bankSide
        };
        routing.edges.Add(inner);
        edge = inner;
        return lead;
    }

    private static bool InsideWorld(Vector2 pos, BridgeRouting routing)
    {
        return pos.x > 0f && pos.y > 0f && pos.x < routing.maxX && pos.y < routing.maxY;
    }

    /// <summary>
    /// Banks of different types must not cross around the bridge. Where they still do - one type
    /// turning sharply into the other's quadrant - pushes lead pairs one tile further out along their
    /// side's axis, keeping a push only when it removes crossings.
    /// </summary>
    private static void ResolveForeignCrossingsNearBridge(List<BridgeLead> leads, BridgeRouting routing)
    {
        const int MaxPushes = 2;
        float radius = 6f * routing.cellSize;

        int crossings = CountForeignCrossingsNear(routing, radius);

        for (int pass = 0; pass < MaxPushes && crossings > 0; pass++)
        {
            foreach (var lead in leads)
            {
                Vector2 step = lead.outward * routing.cellSize;
                Vector2 oldA = lead.a.position;
                Vector2 oldB = lead.b.position;
                if (!InsideWorld(oldA + step, routing) || !InsideWorld(oldB + step, routing)) continue;

                lead.a.position = oldA + step;
                lead.b.position = oldB + step;

                int after = CountForeignCrossingsNear(routing, radius);
                if (after < crossings)
                {
                    crossings = after;
                }
                else
                {
                    lead.a.position = oldA;
                    lead.b.position = oldB;
                }

                if (crossings == 0) break;
            }
        }

        if (crossings > 0)
            PcgLog.Warning(PcgLog.EdgeSplitting, $"{crossings} bank crossing(s) between different types left near the bridge at {routing.centre}.");
    }

    private static int CountForeignCrossingsNear(BridgeRouting routing, float radius)
    {
        Dictionary<int, MapNode> nodes = routing.allNodesDict;
        List<(MapEdge edge, Vector2 a, Vector2 b)> near = new List<(MapEdge, Vector2, Vector2)>();

        foreach (var e in routing.edges)
        {
            if (e.bankSide == BankSide.None) continue;
            if (!nodes.TryGetValue(e.fromNodeId, out MapNode from) || !nodes.TryGetValue(e.toNodeId, out MapNode to)) continue;
            if (GeometryUtil.DistanceToSegment(routing.centre, from.position, to.position) > radius) continue;
            near.Add((e, from.position, to.position));
        }

        int count = 0;
        for (int i = 0; i < near.Count; i++)
        {
            for (int j = i + 1; j < near.Count; j++)
            {
                MapEdge e1 = near[i].edge;
                MapEdge e2 = near[j].edge;
                if (e1.edgeType == e2.edgeType) continue;
                if (e1.fromNodeId == e2.fromNodeId || e1.fromNodeId == e2.toNodeId ||
                    e1.toNodeId == e2.fromNodeId || e1.toNodeId == e2.toNodeId) continue;

                if (BanksCross(near[i].a, near[i].b, near[j].a, near[j].b, out _)) count++;
            }
        }
        return count;
    }

    private class BridgeRouting
    {
        public int bridgeNodeId;
        public Vector2 centre;
        public float cellSize;
        public float maxX, maxY;
        public List<MapNode> nodes;
        public List<MapEdge> edges;
        public Dictionary<int, MapNode> allNodesDict;
    }

    /// <summary>
    /// Connects one side of the bridge to the 3x3 prefab. Banks end in the centres of that side's two
    /// corner tiles; an unsplit edge ends in the centre of the side's middle tile. Each goes through a
    /// stub one tile further out, so the tile right next to the prefab is always entered straight.
    /// </summary>
    private static void RouteBranchEdges(
        List<MapEdge> branchEdges,
        MapNode cornerA,
        MapNode cornerB,
        Vector2 outward,
        BridgeRouting routing,
        ref int nextNodeId,
        bool presorted)
    {
        if (branchEdges == null || branchEdges.Count == 0) return;

        int bridgeNodeId = routing.bridgeNodeId;
        Dictionary<int, MapNode> allNodesDict = routing.allNodesDict;

        if (branchEdges.Count == 1)
        {
            MapEdge singleEdge = branchEdges[0];
            int otherId = (singleEdge.fromNodeId == bridgeNodeId) ? singleEdge.toNodeId : singleEdge.fromNodeId;
            if (!allNodesDict.ContainsKey(otherId)) return;
            MapNode other = allNodesDict[otherId];

            MapNode target;
            if (singleEdge.bankSide == BankSide.None)
            {
                // Unsplit edge: straight into the middle tile of this side of the prefab. The target
                // is tagged as a corner on purpose: like a corner it is fixed to the prefab's tiles.
                target = new MapNode
                {
                    id = nextNodeId++,
                    position = routing.centre + outward * (GraphRules.BridgeFootprintHalf * routing.cellSize),
                    typeName = singleEdge.edgeType,
                    isTempNode = false,
                    isBridgeCorner = true,
                    bankSide = BankSide.None
                };
                routing.nodes.Add(target);
                allNodesDict[target.id] = target;
            }
            else
            {
                float distA = Vector2.Distance(other.position, cornerA.position);
                float distB = Vector2.Distance(other.position, cornerB.position);
                target = (distA <= distB) ? cornerA : cornerB;
            }

            ConnectThroughStub(singleEdge, target, outward, routing, ref nextNodeId);
        }
        else if (branchEdges.Count == 2)
        {
            int other0 = (branchEdges[0].fromNodeId == bridgeNodeId) ? branchEdges[0].toNodeId : branchEdges[0].fromNodeId;
            int other1 = (branchEdges[1].fromNodeId == bridgeNodeId) ? branchEdges[1].toNodeId : branchEdges[1].fromNodeId;

            bool zeroToA;
            if (presorted)
            {
                // The caller already matched each bank to its corner
                zeroToA = true;
            }
            else if (allNodesDict.ContainsKey(other0) && allNodesDict.ContainsKey(other1))
            {
                // Which bank takes which corner follows where each bank actually runs, a few nodes
                // back. The last node alone is not enough: when the road turns into the bridge from
                // the side, the two last bank nodes end up stacked along the approach rather than
                // side by side, and the nearer-corner pick then crosses the banks on the way in.
                Vector2 across = (cornerB.position - cornerA.position).normalized;
                float side0 = BankOffsetAcross(branchEdges[0], other0, across, routing);
                float side1 = BankOffsetAcross(branchEdges[1], other1, across, routing);
                zeroToA = side0 <= side1;
            }
            else
            {
                Vector2 p0 = allNodesDict.ContainsKey(other0) ? allNodesDict[other0].position : Vector2.zero;
                Vector2 p1 = allNodesDict.ContainsKey(other1) ? allNodesDict[other1].position : Vector2.zero;
                zeroToA = Vector2.Distance(p0, cornerA.position) <= Vector2.Distance(p1, cornerA.position);
            }

            MapEdge edgeForA = zeroToA ? branchEdges[0] : branchEdges[1];
            MapEdge edgeForB = zeroToA ? branchEdges[1] : branchEdges[0];

            UncrossLastBankNodes(zeroToA ? other0 : other1, zeroToA ? other1 : other0,
                                 edgeForA, edgeForB, cornerA, cornerB, outward, routing);

            MapNode stubA = ConnectThroughStub(edgeForA, cornerA, outward, routing, ref nextNodeId);
            MapNode stubB = ConnectThroughStub(edgeForB, cornerB, outward, routing, ref nextNodeId);

            // The two stubs face each other across the channel mouth
            if (stubA != null && stubB != null)
            {
                stubA.bridgePartnerId = stubB.id;
                stubB.bridgePartnerId = stubA.id;
            }
        }
        else
        {
            foreach (var edge in branchEdges)
            {
                int otherId = (edge.fromNodeId == bridgeNodeId) ? edge.toNodeId : edge.fromNodeId;
                if (!allNodesDict.ContainsKey(otherId)) continue;
                MapNode other = allNodesDict[otherId];

                float distA = Vector2.Distance(other.position, cornerA.position);
                float distB = Vector2.Distance(other.position, cornerB.position);

                MapNode chosen = (distA <= distB) ? cornerA : cornerB;
                RetargetBridgeEnd(edge, bridgeNodeId, chosen.id);
            }
        }
    }

    /// <summary>
    /// Where a bank runs across the bridge's approach, as an average offset along
    /// <paramref name="across"/> from the bridge centre. Walks back along the bank from its last
    /// node and leaves that last node out whenever there is anything further back, since it is
    /// the one most likely to be on the wrong side after a sharp turn into the bridge.
    /// </summary>
    private static float BankOffsetAcross(MapEdge branchEdge, int lastId, Vector2 across, BridgeRouting routing)
    {
        const int Lookback = 4;

        float lastOffset = Vector2.Dot(routing.allNodesDict[lastId].position - routing.centre, across);
        float sum = 0f;
        int count = 0;

        int prev = routing.bridgeNodeId;
        int curr = lastId;

        for (int step = 0; step < Lookback; step++)
        {
            int next = NextAlongBank(curr, prev, branchEdge.edgeType, branchEdge.bankSide, routing);
            if (next < 0 || !routing.allNodesDict.ContainsKey(next)) break;

            MapNode node = routing.allNodesDict[next];
            if (GraphRules.IsAnchorNode(node)) break;

            sum += Vector2.Dot(node.position - routing.centre, across);
            count++;

            prev = curr;
            curr = next;
        }

        return (count > 0) ? sum / count : lastOffset;
    }

    /// <summary>The single neighbour of <paramref name="curr"/> along the same bank, or -1 at a fork or dead end.</summary>
    private static int NextAlongBank(int curr, int prev, string edgeType, BankSide bank, BridgeRouting routing)
    {
        int next = -1;
        foreach (var e in routing.edges)
        {
            if (e.edgeType != edgeType || e.bankSide != bank) continue;

            int other;
            if (e.fromNodeId == curr) other = e.toNodeId;
            else if (e.toNodeId == curr) other = e.fromNodeId;
            else continue;

            if (other == prev || other == curr || other == routing.bridgeNodeId) continue;
            if (next != -1) return -1;
            next = other;
        }
        return next;
    }

    /// <summary>
    /// After the corners are chosen, the two last bank nodes can still be the wrong way round -
    /// bank A's last node sitting on bank B's side - which makes both banks zigzag across each
    /// other just before the bridge. Swaps their positions when that is the case, but only if it
    /// does not add a crossing among the segments around them.
    /// </summary>
    private static void UncrossLastBankNodes(int lastA, int lastB, MapEdge edgeForA, MapEdge edgeForB,
                                             MapNode cornerA, MapNode cornerB, Vector2 outward, BridgeRouting routing)
    {
        Dictionary<int, MapNode> nodes = routing.allNodesDict;
        if (!nodes.ContainsKey(lastA) || !nodes.ContainsKey(lastB)) return;

        MapNode a = nodes[lastA];
        MapNode b = nodes[lastB];
        if (GraphRules.IsAnchorNode(a) || GraphRules.IsAnchorNode(b)) return;

        Vector2 across = (cornerB.position - cornerA.position).normalized;
        if (Vector2.Dot(a.position - b.position, across) <= 0f) return;

        int prevA = NextAlongBank(lastA, routing.bridgeNodeId, edgeForA.edgeType, edgeForA.bankSide, routing);
        int prevB = NextAlongBank(lastB, routing.bridgeNodeId, edgeForB.edgeType, edgeForB.bankSide, routing);

        // Where each bank will enter the prefab: its stub, one tile outside the corner
        Vector2 entryA = cornerA.position + outward * routing.cellSize;
        Vector2 entryB = cornerB.position + outward * routing.cellSize;

        int CrossingsHere()
        {
            List<(Vector2, Vector2)> segA = new List<(Vector2, Vector2)> { (a.position, entryA) };
            List<(Vector2, Vector2)> segB = new List<(Vector2, Vector2)> { (b.position, entryB) };
            if (prevA >= 0 && nodes.ContainsKey(prevA)) segA.Add((nodes[prevA].position, a.position));
            if (prevB >= 0 && nodes.ContainsKey(prevB)) segB.Add((nodes[prevB].position, b.position));

            int n = 0;
            foreach (var sa in segA)
                foreach (var sb in segB)
                    if (BanksCross(sa.Item1, sa.Item2, sb.Item1, sb.Item2, out _)) n++;
            return n;
        }

        int before = CrossingsHere();

        Vector2 tmp = a.position;
        a.position = b.position;
        b.position = tmp;

        if (CrossingsHere() > before)
        {
            b.position = a.position;
            a.position = tmp;
        }
    }

    /// <summary>
    /// Reroutes an edge ending at the bridge node through a new stub one tile outside the prefab
    /// and on to <paramref name="target"/>. Returns the stub, or null when it would fall off the map
    /// (the edge then goes straight to the target).
    /// </summary>
    private static MapNode ConnectThroughStub(MapEdge edge, MapNode target, Vector2 outward, BridgeRouting routing, ref int nextNodeId)
    {
        Vector2 stubPos = target.position + outward * routing.cellSize;
        if (stubPos.x <= 0f || stubPos.y <= 0f || stubPos.x >= routing.maxX || stubPos.y >= routing.maxY)
        {
            RetargetBridgeEnd(edge, routing.bridgeNodeId, target.id);
            return null;
        }

        MapNode stub = new MapNode
        {
            id = nextNodeId++,
            position = stubPos,
            typeName = edge.edgeType,
            isTempNode = false,
            isBridgeStub = true,
            bankSide = edge.bankSide
        };
        routing.nodes.Add(stub);
        routing.allNodesDict[stub.id] = stub;

        RetargetBridgeEnd(edge, routing.bridgeNodeId, stub.id);

        // Continue in the edge's stored direction, so the right-bank canonicalisation still holds
        bool incoming = edge.toNodeId == stub.id;
        routing.edges.Add(new MapEdge
        {
            fromNodeId = incoming ? stub.id : target.id,
            toNodeId = incoming ? target.id : stub.id,
            edgeType = edge.edgeType,
            bankSide = edge.bankSide
        });

        return stub;
    }

    private static void RetargetBridgeEnd(MapEdge edge, int bridgeNodeId, int newId)
    {
        if (edge.fromNodeId == bridgeNodeId) edge.fromNodeId = newId;
        else edge.toNodeId = newId;
    }
}
