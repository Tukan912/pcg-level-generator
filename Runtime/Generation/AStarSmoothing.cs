using System.Collections.Generic;
using UnityEngine;

public static class AStarSmoothing
{
    /// <summary>
    /// A* over the sub-grid. The arrays are allocated once per <see cref="SmoothEdges"/> call and
    /// reused for every edge: a generation stamp marks which cells the current search has touched,
    /// so nothing has to be cleared between searches.
    /// </summary>
    private class AStarSearch
    {
        private static readonly int[] StepX = { -1, 1, 0, 0, -1, -1, 1, 1 };
        private static readonly int[] StepY = { 0, 0, -1, 1, -1, 1, -1, 1 };

        private readonly int gridX;
        private readonly int gridY;
        private readonly float[] gCost;
        private readonly float[] hCost;
        private readonly int[] parent;
        private readonly int[] heapIndex;
        private readonly int[] touchedIn;
        private readonly int[] closedIn;
        private readonly List<int> heap = new List<int>();
        private int generation;

        public AStarSearch(int gridX, int gridY)
        {
            this.gridX = gridX;
            this.gridY = gridY;
            int size = gridX * gridY;
            gCost = new float[size];
            hCost = new float[size];
            parent = new int[size];
            heapIndex = new int[size];
            touchedIn = new int[size];
            closedIn = new int[size];
        }

        private int Index(int x, int y) => x * gridY + y;
        private float FCost(int i) => gCost[i] + hCost[i];
        private float G(int i) => (touchedIn[i] == generation) ? gCost[i] : float.MaxValue;

        private void Touch(int i)
        {
            if (touchedIn[i] == generation) return;
            touchedIn[i] = generation;
            gCost[i] = float.MaxValue;
            hCost[i] = 0f;
            parent[i] = -1;
            heapIndex[i] = 0;
        }

        /// <summary>Cell centres from start to end, or null when the end cannot be reached.</summary>
        public List<Vector2> Run(int startX, int startY, int endX, int endY, float[,] weights, float cellSize, float heuristicScale)
        {
            generation++;
            heap.Clear();

            int start = Index(startX, startY);
            int end = Index(endX, endY);

            Touch(start);
            gCost[start] = 0;
            hCost[start] = Heuristic(startX, startY, endX, endY, heuristicScale);
            Enqueue(start);

            // Every cell is closed at most once, so the loop ends after at most gridX * gridY steps
            while (heap.Count > 0)
            {
                int current = Dequeue();

                if (current == end)
                {
                    List<Vector2> path = new List<Vector2>();
                    for (int curr = end; curr >= 0; curr = parent[curr])
                    {
                        path.Add(new Vector2((curr / gridY + 0.5f) * cellSize, (curr % gridY + 0.5f) * cellSize));
                    }
                    path.Reverse();
                    return path;
                }

                closedIn[current] = generation;
                int cx = current / gridY;
                int cy = current % gridY;

                for (int i = 0; i < 8; i++)
                {
                    int nx = cx + StepX[i];
                    int ny = cy + StepY[i];

                    if (nx < 0 || nx >= gridX || ny < 0 || ny >= gridY) continue;

                    int neighbor = Index(nx, ny);
                    if (closedIn[neighbor] == generation) continue;

                    float moveDist = (i < 4) ? 1.0f : 1.414f;
                    float tentativeGCost = gCost[current] + moveDist * weights[nx, ny];

                    if (tentativeGCost < G(neighbor))
                    {
                        Touch(neighbor);
                        parent[neighbor] = current;
                        gCost[neighbor] = tentativeGCost;
                        hCost[neighbor] = Heuristic(nx, ny, endX, endY, heuristicScale);

                        if (!InOpenSet(neighbor)) Enqueue(neighbor);
                        else SortUp(neighbor);
                    }
                }
            }

            return null;
        }

        // ---- binary min-heap on f = g + h ----

        private bool InOpenSet(int i) => heapIndex[i] < heap.Count && heap[heapIndex[i]] == i;

        private void Enqueue(int i)
        {
            heapIndex[i] = heap.Count;
            heap.Add(i);
            SortUp(i);
        }

        private int Dequeue()
        {
            int first = heap[0];
            int lastIdx = heap.Count - 1;
            heap[0] = heap[lastIdx];
            heapIndex[heap[0]] = 0;
            heap.RemoveAt(lastIdx);

            if (heap.Count > 0) SortDown(heap[0]);
            return first;
        }

        private void SortUp(int i)
        {
            while (heapIndex[i] > 0)
            {
                int parentItem = heap[(heapIndex[i] - 1) / 2];
                if (FCost(i) < FCost(parentItem)) Swap(i, parentItem);
                else break;
            }
        }

        private void SortDown(int i)
        {
            while (true)
            {
                int left = heapIndex[i] * 2 + 1;
                int right = heapIndex[i] * 2 + 2;
                int swapIndex = heapIndex[i];

                if (left < heap.Count && FCost(heap[left]) < FCost(heap[swapIndex])) swapIndex = left;
                if (right < heap.Count && FCost(heap[right]) < FCost(heap[swapIndex])) swapIndex = right;

                if (swapIndex != heapIndex[i]) Swap(i, heap[swapIndex]);
                else break;
            }
        }

        private void Swap(int a, int b)
        {
            heap[heapIndex[a]] = b;
            heap[heapIndex[b]] = a;
            int tmp = heapIndex[a];
            heapIndex[a] = heapIndex[b];
            heapIndex[b] = tmp;
        }
    }

    public static void SmoothEdges(GraphData graphData, float cellSize, IDictionary<string, int> suggestedWidths = null)
    {
        if (graphData == null || graphData.nodes.Count == 0 || graphData.edges.Count == 0) return;

        int gridX = GenerationDefaults.GridWidth(graphData);
        int gridY = GenerationDefaults.GridHeight(graphData);

        int subDivisions = 4; // 4x4 sub-grid resolution for finer pathing
        int subGridX = gridX * subDivisions;
        int subGridY = gridY * subDivisions;
        float subCellSize = cellSize / subDivisions;

        // 1. Generate Cell Weights Grid (Perlin noise + Outer Wall Repulsion)
        float[,] weights = new float[subGridX, subGridY];
        float noiseScale = 0.08f;
        float seedX = Random.Range(0f, 1000f);
        float seedY = Random.Range(0f, 1000f);

        int borderMargin = 5; // sub-cells border margin (~62.5 world units)
        float wallPenaltyBase = 20.0f; // Balanced wall penalty so long border paths don't time out

        for (int x = 0; x < subGridX; x++)
        {
            for (int y = 0; y < subGridY; y++)
            {
                float noiseVal = Mathf.PerlinNoise(seedX + x * noiseScale, seedY + y * noiseScale);
                float weight = 1.0f + noiseVal * 8.0f;

                // Add cost penalty near outer walls to steer paths inward without blocking border endpoints
                int distToBorderX = Mathf.Min(x, (subGridX - 1) - x);
                int distToBorderY = Mathf.Min(y, (subGridY - 1) - y);
                int distToBorder = Mathf.Min(distToBorderX, distToBorderY);

                if (distToBorder > 0 && distToBorder < borderMargin)
                {
                    float borderFactor = (1.0f - (float)distToBorder / borderMargin);
                    weight += wallPenaltyBase * borderFactor;
                }

                weights[x, y] = weight;
            }
        }

        // The heuristic has to be in the same scale as the step costs. Step cost is
        // moveDist * weight, and weight averages well above 1, so a unit-cost heuristic
        // underestimates badly and A* stops being directed, degenerating towards Dijkstra.
        float averageWeight = 0f;
        for (int x = 0; x < subGridX; x++)
            for (int y = 0; y < subGridY; y++)
                averageWeight += weights[x, y];
        averageWeight /= (subGridX * subGridY);

        // Distance between the two banks of the widest splitting type, from its suggested width
        float widestBankSpan = 0f;
        if (suggestedWidths != null)
        {
            foreach (var kv in suggestedWidths)
            {
                if (kv.Value > 0) widestBankSpan = Mathf.Max(widestBankSpan, (kv.Value - 1) * cellSize);
            }
        }

        List<MapEdge> originalEdges = new List<MapEdge>(graphData.edges);
        graphData.edges.Clear();

        float targetSegmentLength = cellSize * 6.0f; // Longer segment length (~300 units = 6.0 cells)
        float minNodeDistance = cellSize * 4.0f;      // Minimum distance between waypoints (~200 units = 4.0 cells)

        // Waypoints are never looked up, so the index of the original nodes is enough
        Dictionary<int, MapNode> nodeById = graphData.NodesById();
        int nextId = graphData.GetNextAvailableId();

        AStarSearch search = new AStarSearch(subGridX, subGridY);

        // Cost penalty field along each path body (excluding junction endpoints).
        // The radius has to cover the banks EdgeSplitting grows later, plus a cell of slack:
        // two roads that pass within one bank-width will have overlapping banks, and no amount
        // of per-node nudging downstream can separate two roads running parallel.
        // Wider types (suggested widths from the tile set) need roads kept further apart.
        int bufferRadius = Mathf.Max(4, Mathf.CeilToInt(Mathf.Max(cellSize * EdgeSplitting.MinBankSeparationCells, widestBankSpan) / subCellSize));
        List<(int dx, int dy, float falloff)> repulsionDisc = BuildRepulsionDisc(bufferRadius);

        foreach (var baseEdge in originalEdges)
        {
            if (!nodeById.TryGetValue(baseEdge.fromNodeId, out MapNode fromNode) ||
                !nodeById.TryGetValue(baseEdge.toNodeId, out MapNode toNode)) continue;

            int startX = Mathf.Clamp(Mathf.FloorToInt(fromNode.position.x / subCellSize), 0, subGridX - 1);
            int startY = Mathf.Clamp(Mathf.FloorToInt(fromNode.position.y / subCellSize), 0, subGridY - 1);
            int endX = Mathf.Clamp(Mathf.FloorToInt(toNode.position.x / subCellSize), 0, subGridX - 1);
            int endY = Mathf.Clamp(Mathf.FloorToInt(toNode.position.y / subCellSize), 0, subGridY - 1);

            List<Vector2> rawPath = search.Run(startX, startY, endX, endY, weights, subCellSize, averageWeight);

            if (rawPath == null || rawPath.Count <= 2)
            {
                graphData.edges.Add(baseEdge);
                continue;
            }

            // Ensure exact start and end node positions
            rawPath[0] = fromNode.position;
            rawPath[rawPath.Count - 1] = toNode.position;

            ApplyPathRepulsion(rawPath, weights, subGridX, subGridY, subCellSize, repulsionDisc);

            // 2. Uniform Arc-Length Path Resampling (Eliminates node clustering & guarantees uniform edge lengths)
            List<Vector2> uniformPath = ResamplePathUniform(rawPath, targetSegmentLength, minNodeDistance);

            // 3. Create intermediate nodes & sub-edges
            int currentFromId = fromNode.id;

            for (int i = 1; i < uniformPath.Count - 1; i++)
            {
                MapNode waypointNode = new MapNode
                {
                    id = nextId++,
                    position = uniformPath[i],
                    typeName = baseEdge.edgeType,
                    isTempNode = false,
                    bankSide = baseEdge.bankSide
                };
                graphData.nodes.Add(waypointNode);

                graphData.edges.Add(new MapEdge
                {
                    fromNodeId = currentFromId,
                    toNodeId = waypointNode.id,
                    edgeType = baseEdge.edgeType,
                    bankSide = baseEdge.bankSide
                });

                currentFromId = waypointNode.id;
            }

            graphData.edges.Add(new MapEdge
            {
                fromNodeId = currentFromId,
                toNodeId = toNode.id,
                edgeType = baseEdge.edgeType,
                bankSide = baseEdge.bankSide
            });
        }
    }

    /// <summary>The cells within <paramref name="radius"/> of a centre cell, with the penalty falloff of each.</summary>
    private static List<(int dx, int dy, float falloff)> BuildRepulsionDisc(int radius)
    {
        List<(int, int, float)> disc = new List<(int, int, float)>();
        for (int dx = -radius; dx <= radius; dx++)
        {
            for (int dy = -radius; dy <= radius; dy++)
            {
                float dist = Mathf.Sqrt(dx * dx + dy * dy);
                if (dist <= radius) disc.Add((dx, dy, 1.0f - (dist / (radius + 1f))));
            }
        }
        return disc;
    }

    private static void ApplyPathRepulsion(List<Vector2> path, float[,] weights, int subGridX, int subGridY, float subCellSize,
                                           List<(int dx, int dy, float falloff)> disc)
    {
        if (path == null || path.Count <= 2) return;

        float penaltyBase = 45.0f;

        // Apply repulsion along the entire path body, smoothly scaling down only at the exact endpoint nodes
        for (int pIdx = 1; pIdx < path.Count - 1; pIdx++)
        {
            Vector2 pos = path[pIdx];
            int cx = Mathf.Clamp(Mathf.FloorToInt(pos.x / subCellSize), 0, subGridX - 1);
            int cy = Mathf.Clamp(Mathf.FloorToInt(pos.y / subCellSize), 0, subGridY - 1);

            // Scale penalty near junctions (pIdx == 1 or pIdx == path.Count - 2) so edges can join at vertices but diverge quickly
            float junctionScale = Mathf.Min(1.0f, Mathf.Min(pIdx, path.Count - 1 - pIdx) * 0.75f);

            foreach (var (dx, dy, falloff) in disc)
            {
                int nx = cx + dx;
                int ny = cy + dy;
                if (nx < 0 || nx >= subGridX || ny < 0 || ny >= subGridY) continue;

                weights[nx, ny] += penaltyBase * junctionScale * falloff;
            }
        }
    }

    private static float Heuristic(int x1, int y1, int x2, int y2, float scale)
    {
        int dx = Mathf.Abs(x1 - x2);
        int dy = Mathf.Abs(y1 - y2);
        float octile = (dx + dy) + (1.414f - 2f) * Mathf.Min(dx, dy);
        return octile * scale;
    }

    // --- UNIFORM ARC-LENGTH RESAMPLING ---
    private static List<Vector2> ResamplePathUniform(List<Vector2> points, float targetSegmentLength, float minDistance)
    {
        if (points == null || points.Count <= 2) return points;

        // Calculate cumulative distances along the polyline
        float totalDist = 0f;
        float[] segmentDistances = new float[points.Count - 1];

        for (int i = 0; i < points.Count - 1; i++)
        {
            float d = Vector2.Distance(points[i], points[i + 1]);
            segmentDistances[i] = d;
            totalDist += d;
        }

        if (totalDist < minDistance)
        {
            return new List<Vector2> { points[0], points[points.Count - 1] };
        }

        // Determine exact number of uniform segments
        int numSegments = Mathf.Max(1, Mathf.RoundToInt(totalDist / targetSegmentLength));
        float stepDist = totalDist / numSegments;

        if (stepDist < minDistance && numSegments > 1)
        {
            numSegments = Mathf.Max(1, Mathf.FloorToInt(totalDist / minDistance));
            stepDist = totalDist / numSegments;
        }

        List<Vector2> resampled = new List<Vector2>();
        resampled.Add(points[0]);

        int currentSegIdx = 0;
        float currentSegAccumDist = 0f;

        for (int k = 1; k < numSegments; k++)
        {
            float targetDist = k * stepDist;

            while (currentSegIdx < segmentDistances.Length && currentSegAccumDist + segmentDistances[currentSegIdx] < targetDist)
            {
                currentSegAccumDist += segmentDistances[currentSegIdx];
                currentSegIdx++;
            }

            if (currentSegIdx >= segmentDistances.Length) break;

            float segLength = segmentDistances[currentSegIdx];
            float segProgress = (segLength > 0.001f) ? (targetDist - currentSegAccumDist) / segLength : 0f;

            Vector2 interpPoint = Vector2.Lerp(points[currentSegIdx], points[currentSegIdx + 1], segProgress);

            // Add subtle perpendicular jitter for a rigid, angular path structure
            Vector2 segDir = (points[currentSegIdx + 1] - points[currentSegIdx]).normalized;
            Vector2 perpDir = new Vector2(-segDir.y, segDir.x);
            float jitter = Random.Range(-10f, 10f);
            interpPoint += perpDir * jitter;

            resampled.Add(interpPoint);
        }

        resampled.Add(points[points.Count - 1]);
        return resampled;
    }
}
