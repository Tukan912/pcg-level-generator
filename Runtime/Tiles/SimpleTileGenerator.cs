using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Dir = EdgeRasterizer.Dir;

public static class SimpleTileGenerator
{
    /// <summary>
    /// One pass of an edge through a cell, stored with its direction (entry -> exit).
    /// A direction mask alone is unordered and cannot tell N->E from E->N, but it is exactly
    /// that direction which decides the tile's rotation and which corner variant is used.
    /// </summary>
    private class Traversal
    {
        public Dir enter = Dir.None;
        public Dir exit = Dir.None;
        public string edgeType = "";
        public BankSide bank = BankSide.None;

        // An edge with both ends inside this cell. The rasteriser guesses a full pass for it
        // (inEnter -> inExit), which is only used when nothing else of the line crosses the cell.
        public bool inCell;
        public Dir inEnter = Dir.None;
        public Dir inExit = Dir.None;
    }

    private class CellData
    {
        public int x;
        public int y;
        public Dictionary<string, Dir> masks = new Dictionary<string, Dir>();
        public bool isBridge = false;
        // Covered by a bridge's 3x3 prefab - nothing else is spawned here
        public bool inBridgeFootprint = false;

        public Dir MaskOf(string edgeType)
        {
            Dir m;
            return masks.TryGetValue(edgeType, out m) ? m : Dir.None;
        }
        public List<Traversal> traversals = new List<Traversal>();
        public List<MapNode> nodes = new List<MapNode>();
        // The asymmetric type whose "Fill" tile covers this cell (the cliff side)
        public string sideFill = null;
    }

    /// <summary>
    /// Builds the tiles of a simulated graph into a new "Generated_Map" object (replacing the
    /// previous one), scatters the tile set's props over empty ground and adds a <see cref="PcgMap"/>
    /// describing the cells. Returns the map's root, or null when the graph or tile set is missing.
    /// </summary>
    public static GameObject Generate(GraphData graph, SimpleTileSetSO tileSet, float cellSize, float worldTileSpacing = 1f)
    {
        if (graph == null || tileSet == null) return null;
        unspawnable.Clear();

        // 1. Remove the previous map from the scene
        GameObject mapHolder = GameObject.Find("Generated_Map");
        if (mapHolder != null) UnityEngine.Object.DestroyImmediate(mapHolder);
        mapHolder = new GameObject("Generated_Map");

        int sizeX = GenerationDefaults.GridWidth(graph);
        int sizeY = GenerationDefaults.GridHeight(graph);

        CellData[,] grid = new CellData[sizeX, sizeY];
        for (int x = 0; x < sizeX; x++)
        {
            for (int y = 0; y < sizeY; y++)
            {
                grid[x, y] = new CellData { x = x, y = y };
            }
        }

        // 2. Map node positions to Unity grid coordinates:
        // In the editor window X runs 0 -> maxX (right) and Y runs 0 -> maxY (down).
        // In the Unity scene X runs right (+X / East) and Z runs up (+Z / North).
        // So gx = x / cellSize (X is not flipped) and gy = sizeY - (y / cellSize) (Y is flipped, so up in the window is north in the scene).
        Dictionary<int, Vector2> nodeGridPositions = new Dictionary<int, Vector2>();
        Dictionary<int, MapNode> nodeDict = new Dictionary<int, MapNode>();

        // Bridge candidates are collected separately and only merged into single tiles at the end.
        List<Vector2Int> bridgeCandidates = new List<Vector2Int>();
        HashSet<Vector2Int> anchorCells = new HashSet<Vector2Int>();

        foreach (var node in graph.nodes)
        {
            if (node == null) continue;
            nodeDict[node.id] = node;

            // No clamping: border nodes sit just outside the map on purpose, so the edge leaves its last cell
            float gx = node.position.x / cellSize;
            float gy = sizeY - (node.position.y / cellSize);
            nodeGridPositions[node.id] = new Vector2(gx, gy);

            int cellX = Mathf.Clamp(Mathf.FloorToInt(gx), 0, sizeX - 1);
            int cellY = Mathf.Clamp(Mathf.FloorToInt(gy), 0, sizeY - 1);
            grid[cellX, cellY].nodes.Add(node);

            if (GraphRules.IsBridgeNode(node))
            {
                Vector2Int c = new Vector2Int(cellX, cellY);
                anchorCells.Add(c);
                bridgeCandidates.Add(c);
            }
        }

        // 3. Detect crossings and bridges from the edges and the temp nodes
        DetectBridgeCrossings(graph, nodeGridPositions, sizeX, sizeY, bridgeCandidates, anchorCells);

        // 4. Exact continuous rasterisation of the edges (line-square clipping)
        foreach (var edge in graph.edges)
        {
            if (edge == null) continue;
            if (!nodeGridPositions.ContainsKey(edge.fromNodeId) || !nodeGridPositions.ContainsKey(edge.toNodeId))
                continue;

            Vector2 p0 = nodeGridPositions[edge.fromNodeId];
            Vector2 p1 = nodeGridPositions[edge.toNodeId];

            RasterizeContinuousEdge(grid, p0, p1, sizeX, sizeY, edge.edgeType ?? "", edge.bankSide);
        }

        // 5. Join passes that were split in two.
        // A route bends at its nodes, and a node lies inside a cell: the previous edge ends in the
        // middle of that cell (no exit) and the next one starts there (no entry). Without joining
        // them, most corners would arrive here as two halves of a straight.
        for (int x = 0; x < sizeX; x++)
        {
            for (int y = 0; y < sizeY; y++)
            {
                StitchTraversals(grid[x, y]);
            }
        }

        // 5a. A route that enters a cell and leaves it through the same face (a node just over the
        // cell border) would give a dead end here and a T tile in the neighbouring cell. The simulated
        // graph should no longer contain this (CellDisambiguation); this is only a safety net.
        int cancelled = CancelExcursions(grid, sizeX, sizeY);
        if (cancelled > 0) PcgLog.Warning(PcgLog.TileBuilder, $"Cancelled {cancelled} excursion(s) at tile level.");

        // A dead end that a neighbour leads a line into without an answer (e.g. a node exactly on a
        // cell border: the edge ends on the face and leaves no entry on the other side)
        ReconnectDeadEnds(grid, sizeX, sizeY);

        for (int x = 0; x < sizeX; x++)
        {
            for (int y = 0; y < sizeY; y++)
            {
                CloseDeadEnds(grid[x, y]);
            }
        }

        // 6. Cells where two different edge types meet are bridge candidates.
        for (int x = 0; x < sizeX; x++)
        {
            for (int y = 0; y < sizeY; y++)
            {
                if (grid[x, y].masks.Count >= 2) bridgeCandidates.Add(new Vector2Int(x, y));
            }
        }

        // 6b. One crossing = one bridge. With split banks a path and a river cross in four places
        // (left/right bank x left/right bank), so without merging, four bridges would stand where
        // the author placed one. The other cells go back to normal tiles that simply lead up to
        // the bridge.
        MarkConsolidatedBridges(grid, bridgeCandidates, anchorCells);

        // 6c. Clean up around the bridge. Both types have to cross there, but a cell with two passes
        // has no single direction and ends up as a fill tile; several of those side by side are the
        // mess around a bridge. So the higher-priority route (the one on top) is kept and the lower
        // one is cut: the river simply flows under the bridge.
        ClearOverlapsAroundBridges(grid, tileSet, sizeX, sizeY);

        // 6d. Rasterise the inside of split edges (river bed / roadway)
        float stripEndGap = DefaultMaxStripEndGap;
        foreach (var kv in tileSet.GetSuggestedWidths()) stripEndGap = Mathf.Max(stripEndGap, kv.Value + 2f);
        FillSplitEdgeInteriors(grid, graph, nodeGridPositions, sizeX, sizeY, stripEndGap);

        // 6e. The 3x3 area covered by the bridge prefab
        MarkBridgeFootprints(grid, sizeX, sizeY);

        // 6e2. Splitting types are drawn from the area they cover, not from the single bank passes
        RebuildSplittingTypes(grid, graph, tileSet, nodeGridPositions, sizeX, sizeY);

        // 6f. Asymmetric types (e.g. a cliff): one side of the line, the one with fewer tiles, is
        // covered with that type's "Fill" tile
        FillAsymmetricSides(grid, graph, tileSet, nodeGridPositions, sizeX, sizeY);

        // 7. Place the tiles and rotate them
        List<UnityEngine.Object> groundAlternatives = (tileSet.groundAlternatives != null)
            ? tileSet.groundAlternatives.FindAll(a => a != null)
            : new List<UnityEngine.Object>();

        for (int x = 0; x < sizeX; x++)
        {
            for (int y = 0; y < sizeY; y++)
            {
                CellData cell = grid[x, y];
                Vector3 worldPos = new Vector3(x * worldTileSpacing, 0f, y * worldTileSpacing);

                // The bridge prefab covers the whole 3x3; only ground goes underneath (EnsureGroundUnderlays)
                if (cell.inBridgeFootprint && !cell.isBridge) continue;

                var (assetToSpawn, angle, tileName) = ChooseTile(cell, x, y, tileSet, groundAlternatives);
                if (assetToSpawn == null) continue;

                int sortingOrder = (assetToSpawn == tileSet.ground) ? 0 : 1;
                GameObject obj = SpawnAsset(assetToSpawn, worldPos, angle, tileName, sortingOrder);
                if (obj != null) obj.transform.SetParent(mapHolder.transform);
            }
        }

        // 8. Put a ground tile under every non-ground tile (the PNGs are transparent)
        EnsureGroundUnderlays(mapHolder, grid, tileSet, sizeX, sizeY, worldTileSpacing);

        // 9. Props on bare ground, then the cell description used by gameplay code
        bool[,] free = new bool[sizeX, sizeY];
        for (int x = 0; x < sizeX; x++)
            for (int y = 0; y < sizeY; y++)
                free[x, y] = IsBareGround(grid[x, y]);

        bool[,] propBlocked = PropPlacer.Place(mapHolder.transform, free, tileSet.propGroups, worldTileSpacing);
        DescribeMap(mapHolder, grid, tileSet, sizeX, sizeY, worldTileSpacing, propBlocked);
        RecordMarkers(mapHolder.GetComponent<PcgMap>(), graph, cellSize, sizeX, sizeY);
        ReportUnspawnable();

        // Tiles are laid out flat on the XZ plane (each one is rotated 90 degrees about X).
        // Turning the root 270 degrees about X stands the whole map up on the XY plane, with
        // north (+Z) becoming +Y, so it reads correctly in the 2D Scene view.
        Vector3 currentRotation = mapHolder.transform.eulerAngles;
        currentRotation.x = 270f;
        mapHolder.transform.eulerAngles = currentRotation;

        return mapHolder;
    }

    /// <summary>
    /// Stores the cells of the graph's spawn / exit markers in the map, with the same mapping as
    /// the nodes (a marker outside the map, e.g. on a border node pushed out, gets the nearest cell).
    /// </summary>
    private static void RecordMarkers(PcgMap map, GraphData graph, float cellSize, int sizeX, int sizeY)
    {
        if (map == null || graph.markers == null) return;
        graph.SyncMarkers();
        foreach (var marker in graph.markers)
        {
            if (marker == null) continue;
            float gx = marker.position.x / cellSize;
            float gy = sizeY - (marker.position.y / cellSize);
            Vector2Int cell = new Vector2Int(
                Mathf.Clamp(Mathf.FloorToInt(gx), 0, sizeX - 1),
                Mathf.Clamp(Mathf.FloorToInt(gy), 0, sizeY - 1));
            map.SetMarker(marker.role, cell);
        }
    }

    /// <summary>Ground with nothing else on it: no edge, bridge or asymmetric fill.</summary>
    private static bool IsBareGround(CellData cell)
    {
        return cell.masks.Count == 0 && !cell.isBridge && !cell.inBridgeFootprint && cell.sideFill == null;
    }

    /// <summary>
    /// Adds the <see cref="PcgMap"/> to the map root: the type drawn in every cell (picked in the
    /// same order as the tiles) and the cells blocked by props. In a bridge's 3x3 footprint, the
    /// row along the crossing's first edge type is the bridge's walkway (named after the crossing,
    /// e.g. "Bridge"); the rest of the footprint gets the crossing's second type (e.g. "River").
    /// </summary>
    private static void DescribeMap(GameObject mapHolder, CellData[,] grid, SimpleTileSetSO tileSet,
                                    int sizeX, int sizeY, float spacing, bool[,] propBlocked)
    {
        string[] types = new string[sizeX * sizeY];
        bool[] blocked = new bool[sizeX * sizeY];

        for (int x = 0; x < sizeX; x++)
        {
            for (int y = 0; y < sizeY; y++)
            {
                CellData cell = grid[x, y];
                string type = "";
                foreach (var candidate in tileSet.edgeTiles)
                {
                    if (candidate != null && cell.MaskOf(candidate.typeName) != Dir.None)
                    {
                        type = candidate.typeName;
                        break;
                    }
                }
                // A type with no tile set entry still counts
                if (type == "" && cell.masks.Count > 0)
                    foreach (var key in cell.masks.Keys) { type = key; break; }
                if (type == "" && cell.sideFill != null) type = cell.sideFill + PcgMap.FillSuffix;

                types[x + y * sizeX] = type;
                blocked[x + y * sizeX] = propBlocked[x, y];
            }
        }

        int half = GraphRules.BridgeFootprintHalf;
        for (int x = 0; x < sizeX; x++)
        {
            for (int y = 0; y < sizeY; y++)
            {
                CellData cell = grid[x, y];
                if (!cell.isBridge) continue;

                CrossingTileSet crossingSet = GetCrossingTileSet(cell, tileSet);
                bool walkwayNorthSouth = Mathf.Approximately(BridgeBaseAngle(cell, crossingSet), 0f);
                string walkway = (crossingSet != null && !string.IsNullOrEmpty(crossingSet.typeName)) ? crossingSet.typeName : "Bridge";
                string under = (crossingSet != null) ? crossingSet.edgeType2 : null;

                for (int dx = -half; dx <= half; dx++)
                {
                    for (int dy = -half; dy <= half; dy++)
                    {
                        int nx = x + dx;
                        int ny = y + dy;
                        if (nx < 0 || ny < 0 || nx >= sizeX || ny >= sizeY) continue;

                        bool onWalkway = walkwayNorthSouth ? dx == 0 : dy == 0;
                        int i = nx + ny * sizeX;
                        if (onWalkway) types[i] = walkway;
                        else if (!string.IsNullOrEmpty(under)) types[i] = under;
                    }
                }
            }
        }

        PcgMap map = mapHolder.AddComponent<PcgMap>();
        map.Initialise(sizeX, sizeY, spacing, types, blocked);
    }

    /// <summary>
    /// The asset, rotation and object name for one cell: a bridge prefab, an asymmetric type's side
    /// fill, the edge tile for the cell's highest-priority type, or ground.
    /// </summary>
    private static (UnityEngine.Object asset, float angle, string name) ChooseTile(CellData cell, int x, int y, SimpleTileSetSO tileSet,
                                                                               List<UnityEngine.Object> groundAlternatives)
    {
        UnityEngine.Object assetToSpawn = tileSet.ground;
        // The random draw is kept even when every alternative is empty, so the random sequence stays the same
        if (tileSet.groundAlternatives != null && tileSet.groundAlternatives.Count > 0 && Random.value < tileSet.groundAlternativeChance)
        {
            if (groundAlternatives.Count > 0)
            {
                assetToSpawn = groundAlternatives[Random.Range(0, groundAlternatives.Count)];
            }
        }

        float angle = 0f;
        string tileName = $"Tile_Ground_{x}_{y}";

        // The type drawn in this cell is picked in the order of the PCG settings,
        // so the author controls which type takes priority.
        EdgeTileSet tiles = null;
        Dir mask = Dir.None;
        foreach (var candidate in tileSet.edgeTiles)
        {
            if (candidate == null) continue;
            Dir m = cell.MaskOf(candidate.typeName);
            if (m == Dir.None) continue;

            tiles = candidate;
            mask = m;
            break;
        }

        if (cell.isBridge)
        {
            // Bridge
            CrossingTileSet crossingSet = GetCrossingTileSet(cell, tileSet);

            UnityEngine.Object bridgeAsset = (crossingSet != null && crossingSet.bridge != null)
                ? crossingSet.bridge
                : (tiles != null ? (tiles.straight ?? tiles.fill) : null);

            float bridgeRotOffset = (crossingSet != null) ? crossingSet.bridgeRotationOffset : 0f;

            assetToSpawn = bridgeAsset;

            angle = BridgeBaseAngle(cell, crossingSet) + tileSet.baseRotationOffset + bridgeRotOffset;

            tileName = $"Tile_Bridge_{x}_{y}";
        }
        else if (tiles == null && cell.sideFill != null)
        {
            // The filled side of an asymmetric type
            EdgeTileSet sideTiles = tileSet.GetTiles(cell.sideFill);
            if (sideTiles != null && sideTiles.fill != null)
            {
                assetToSpawn = sideTiles.fill;
                angle = tileSet.baseRotationOffset;
                tileName = $"Tile_{cell.sideFill}Fill_{x}_{y}";
            }
        }
        else if (tiles != null)
        {
            float straightAngle = tileSet.baseRotationOffset + tiles.straightRotationOffset;
            float cornerAngle = tileSet.baseRotationOffset + tiles.cornerRotationOffset;
            float dotAngle = tileSet.baseRotationOffset + tiles.dotRotationOffset;

            bool hasFlow = TryGetFlow(cell, tiles.typeName, out Dir enter, out Dir exit, out BankSide bank);

            // 1. Straights (and dead ends at the ends of a route).
            // The rotation comes from the direction of travel, not just the axis, so an asymmetric
            // tile keeps its verge on the correct side whichever way the route runs.
            if (IsStraightMask(mask))
            {
                assetToSpawn = tiles.straight;
                angle = (hasFlow ? AngleOf(exit) : AxisAngle(mask)) + straightAngle;
            }
            // 2. L corners: the tile variant depends on which way the route turns relative to its travel.
            // After the right bank is canonicalised, a right turn always means the same variant.
            // Banks of splitting types and asymmetric edges have an inside and an outside on every
            // turn; asymmetric edges follow the stored edge direction.
            else if (IsCornerMask(mask))
            {
                bool directional = bank != BankSide.None || SettingsService.IsAsymmetric(tiles.typeName);
                bool useDot = hasFlow
                              && directional
                              && tiles.dot != null
                              && (IsRightTurn(enter, exit) != tiles.invertBankCorners);

                assetToSpawn = useDot ? tiles.dot : tiles.corner;
                angle = CornerAngle(mask) + (useDot ? dotAngle : cornerAngle);
            }
            // 3. T / X junctions or fills
            else
            {
                assetToSpawn = tiles.fill != null ? tiles.fill : tiles.straight;
                angle = 0f + tileSet.baseRotationOffset;
            }

            if (assetToSpawn == null) assetToSpawn = tiles.straight;
            tileName = $"Tile_{tiles.typeName}_{x}_{y}";
        }

        return (assetToSpawn, angle, tileName);
    }

    /// <summary>
    /// Records a continuous segment on the grid using the shared rasterizer.
    /// </summary>
    private static void RasterizeContinuousEdge(CellData[,] grid, Vector2 p0, Vector2 p1, int width, int height, string edgeType, BankSide bankSide = BankSide.None)
    {
        List<EdgeRasterizer.CellHit> hits = EdgeRasterizer.Trace(p0, p1, width, height);

        // An edge entirely inside one cell (e.g. node -> bridge stub). The rasteriser guesses a full
        // pass along the dominant axis for it; if that landed in a cell next to a pass of the same line,
        // the cell would have two passes, the direction would be ambiguous and the bank could flip.
        // StitchTraversals decides.
        if (hits.Count == 1 &&
            Mathf.FloorToInt(p0.x) == Mathf.FloorToInt(p1.x) && Mathf.FloorToInt(p0.y) == Mathf.FloorToInt(p1.y))
        {
            grid[hits[0].cx, hits[0].cy].traversals.Add(new Traversal
            {
                edgeType = edgeType,
                bank = bankSide,
                inCell = true,
                inEnter = hits[0].enter,
                inExit = hits[0].exit
            });
            return;
        }

        foreach (var hit in hits)
        {
            RecordTraversal(grid[hit.cx, hit.cy], hit.enter, hit.exit, edgeType, bankSide);
        }
    }

    private static void RecordTraversal(CellData cell, Dir enter, Dir exit, string edgeType, BankSide bankSide)
    {
        Dir mask = enter | exit;
        cell.masks[edgeType] = cell.MaskOf(edgeType) | mask;

        // Canonicalisation: the right bank is walked in the opposite direction. A left bank going
        // "forward" has the water on one hand and the right bank on the other; reversing it puts the
        // water on the same side of the travel direction across the map, so one rule replaces eight.
        if (bankSide == BankSide.Right)
        {
            Dir swap = enter;
            enter = exit;
            exit = swap;
        }

        cell.traversals.Add(new Traversal
        {
            enter = enter,
            exit = exit,
            edgeType = edgeType,
            bank = bankSide
        });
    }

    /// <summary>
    /// Joins the passes in a cell that stop halfway (an exit without an entry and vice versa) into
    /// one full pass. CloseDeadEnds closes the remaining dead ends later.
    /// </summary>
    private static void StitchTraversals(CellData cell)
    {
        List<Traversal> list = cell.traversals;

        // Edges closed inside the cell: if the same line passes through here some other way, that pass
        // sets the direction and the edge goes away. Otherwise (a short edge on its own) the guessed
        // pass is kept, as before.
        foreach (var t in list.FindAll(t => t.inCell))
        {
            list.Remove(t);
            bool seenOtherwise = list.Exists(o => !o.inCell && o.edgeType == t.edgeType && o.bank == t.bank);
            if (!seenOtherwise) RecordTraversal(cell, t.inEnter, t.inExit, t.edgeType, t.bank);
        }

        for (int i = 0; i < list.Count; i++)
        {
            Traversal head = list[i];
            if (head.enter == Dir.None || head.exit != Dir.None) continue;

            for (int j = 0; j < list.Count; j++)
            {
                if (i == j) continue;

                Traversal tail = list[j];
                if (tail.enter != Dir.None || tail.exit == Dir.None) continue;
                if (tail.edgeType != head.edgeType || tail.bank != head.bank) continue;

                head.exit = tail.exit;
                list.RemoveAt(j);
                if (j < i) i--;
                break;
            }
        }
    }

    private static void ReconnectDeadEnds(CellData[,] grid, int sizeX, int sizeY)
    {
        // Two dead ends of the same line in neighbouring cells, neither pointing at the other:
        // a node right on the cell border cut the line into two halves
        for (int x = 0; x < sizeX; x++)
        {
            for (int y = 0; y < sizeY; y++)
            {
                CellData cell = grid[x, y];
                foreach (var t in cell.traversals)
                {
                    if ((t.enter == Dir.None) == (t.exit == Dir.None)) continue;

                    foreach (var d in DirsNESW)
                    {
                        if ((cell.MaskOf(t.edgeType) & d) != 0) continue;
                        Vector2Int n = new Vector2Int(x, y) + StepOf(d);
                        if (!OnGrid(n, sizeX, sizeY)) continue;

                        CellData other = grid[n.x, n.y];
                        Dir back = EdgeRasterizer.Opposite(d);
                        if ((other.MaskOf(t.edgeType) & back) != 0) continue;

                        // The other half: it lacks the opposite side to ours (entry <-> exit)
                        Traversal o = other.traversals.Find(u => u.edgeType == t.edgeType && u.bank == t.bank &&
                            (t.exit == Dir.None ? (u.enter == Dir.None && u.exit != Dir.None) : (u.exit == Dir.None && u.enter != Dir.None)));
                        if (o == null) continue;

                        if (t.exit == Dir.None) { t.exit = d; o.enter = back; }
                        else { t.enter = d; o.exit = back; }
                        cell.masks[t.edgeType] = cell.MaskOf(t.edgeType) | d;
                        other.masks[t.edgeType] = other.MaskOf(t.edgeType) | back;
                        break;
                    }
                }
            }
        }

        for (int x = 0; x < sizeX; x++)
        {
            for (int y = 0; y < sizeY; y++)
            {
                CellData cell = grid[x, y];
                foreach (var t in cell.traversals)
                {
                    if ((t.enter == Dir.None) == (t.exit == Dir.None)) continue;

                    Dir own = cell.MaskOf(t.edgeType);
                    foreach (var d in DirsNESW)
                    {
                        if ((own & d) != 0) continue;
                        Vector2Int n = new Vector2Int(x, y) + StepOf(d);
                        if (!OnGrid(n, sizeX, sizeY)) continue;
                        if ((grid[n.x, n.y].MaskOf(t.edgeType) & EdgeRasterizer.Opposite(d)) == 0) continue;

                        if (t.enter == Dir.None) t.enter = d;
                        else t.exit = d;
                        cell.masks[t.edgeType] = own | d;
                        break;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Dead ends: a missing direction is treated as going straight through (the old behaviour).
    /// </summary>
    private static void CloseDeadEnds(CellData cell)
    {
        foreach (var t in cell.traversals)
        {
            if (t.enter == Dir.None && t.exit != Dir.None) t.enter = EdgeRasterizer.Opposite(t.exit);
            else if (t.exit == Dir.None && t.enter != Dir.None) t.exit = EdgeRasterizer.Opposite(t.enter);
        }
    }

    /// <summary>
    /// Removes excursions into a neighbouring cell: a pass that enters and leaves through the same
    /// face is dropped, and in the cell on the other side of that face the two halves (to the face
    /// and from it) are joined into one pass. They are found by role, not by order, so this also
    /// works for the right bank after canonicalisation. Returns how many excursions were removed.
    /// </summary>
    private static int CancelExcursions(CellData[,] grid, int sizeX, int sizeY)
    {
        int cancelled = 0;

        for (int x = 0; x < sizeX; x++)
        {
            for (int y = 0; y < sizeY; y++)
            {
                CellData cell = grid[x, y];

                for (int i = cell.traversals.Count - 1; i >= 0; i--)
                {
                    Traversal t = cell.traversals[i];
                    if (t.enter == Dir.None || t.enter != t.exit) continue;

                    Vector2Int n = new Vector2Int(x, y) + StepOf(t.enter);
                    if (n.x < 0 || n.y < 0 || n.x >= sizeX || n.y >= sizeY) continue;

                    CellData other = grid[n.x, n.y];
                    Dir back = EdgeRasterizer.Opposite(t.enter);

                    Traversal into = other.traversals.Find(o =>
                        o.exit == back && o.enter != back && o.edgeType == t.edgeType && o.bank == t.bank);
                    Traversal outOf = other.traversals.Find(o =>
                        o != into && o.enter == back && o.exit != back && o.edgeType == t.edgeType && o.bank == t.bank);
                    if (into == null || outOf == null) continue;

                    into.exit = outOf.exit;
                    other.traversals.Remove(outOf);
                    cell.traversals.RemoveAt(i);

                    RebuildMasks(cell);
                    RebuildMasks(other);
                    cancelled++;
                }
            }
        }

        return cancelled;
    }

    /// <summary>
    /// Rebuilds the masks from the passes. Only safe before interiors are filled and dead ends are
    /// closed: until then masks are only ever created by RecordTraversal.
    /// </summary>
    private static void RebuildMasks(CellData cell)
    {
        cell.masks.Clear();
        foreach (var t in cell.traversals)
        {
            cell.masks[t.edgeType] = cell.MaskOf(t.edgeType) | t.enter | t.exit;
        }
    }

    private static Vector2Int StepOf(Dir d)
    {
        if (d == Dir.North) return new Vector2Int(0, 1);
        if (d == Dir.South) return new Vector2Int(0, -1);
        if (d == Dir.East) return new Vector2Int(1, 0);
        if (d == Dir.West) return new Vector2Int(-1, 0);
        return Vector2Int.zero;
    }

    /// <summary>
    /// Returns the direction of the single pass of a type in the cell. With several passes (a
    /// junction) the direction is ambiguous and false is returned.
    /// </summary>
    private static bool TryGetFlow(CellData cell, string edgeType, out Dir enter, out Dir exit, out BankSide bank)
    {
        enter = Dir.None;
        exit = Dir.None;
        bank = BankSide.None;

        Traversal found = null;
        foreach (var t in cell.traversals)
        {
            if (t.edgeType != edgeType) continue;
            if (found != null) return false;
            found = t;
        }

        if (found == null || found.enter == Dir.None || found.exit == Dir.None) return false;

        enter = found.enter;
        exit = found.exit;
        bank = found.bank;
        return true;
    }

    // --- Direction geometry (N=0, E=1, S=2, W=3) ---

    private static int DirIndex(Dir d)
    {
        if (d == Dir.North) return 0;
        if (d == Dir.East) return 1;
        if (d == Dir.South) return 2;
        if (d == Dir.West) return 3;
        return -1;
    }

    private static float AngleOf(Dir d)
    {
        int i = DirIndex(d);
        return (i < 0) ? 0f : i * 90f;
    }

    /// <summary>
    /// Whether the route turns right (clockwise) relative to its direction of travel.
    /// Entering from the west means travelling east, so leaving to the south is a right turn.
    /// </summary>
    private static bool IsRightTurn(Dir enter, Dir exit)
    {
        int inHeading = DirIndex(EdgeRasterizer.Opposite(enter));
        int outHeading = DirIndex(exit);
        if (inHeading < 0 || outHeading < 0) return false;

        return ((outHeading - inHeading) + 4) % 4 == 1;
    }

    private static bool IsStraightMask(Dir mask)
    {
        return mask == (Dir.North | Dir.South) || mask == (Dir.East | Dir.West) ||
               mask == Dir.North || mask == Dir.South || mask == Dir.East || mask == Dir.West;
    }

    private static bool IsCornerMask(Dir mask)
    {
        return mask == (Dir.North | Dir.East) || mask == (Dir.East | Dir.South) ||
               mask == (Dir.South | Dir.West) || mask == (Dir.West | Dir.North);
    }

    private static float CornerAngle(Dir mask)
    {
        if (mask == (Dir.North | Dir.East)) return 0f;
        if (mask == (Dir.East | Dir.South)) return 90f;
        if (mask == (Dir.South | Dir.West)) return 180f;
        return 270f; // West | North
    }

    /// <summary>Fallback when the direction is unknown: orient by the axis only.</summary>
    private static float AxisAngle(Dir mask)
    {
        bool vertical = mask == (Dir.North | Dir.South) || mask == Dir.North || mask == Dir.South;
        return vertical ? 0f : 90f;
    }

    private static void DetectBridgeCrossings(GraphData graph, Dictionary<int, Vector2> positions, int sizeX, int sizeY, List<Vector2Int> candidates, HashSet<Vector2Int> anchors)
    {
        // 1. Crossing / bridge nodes placed on the graph. The edge-type test only finds anything on a
        //    graph built without simulating: stage 1 splits the crossing edges, so afterwards the
        //    edges a temp node remembers no longer exist and only the IsBridgeNode test applies.
        foreach (var node in graph.nodes)
        {
            if (node == null) continue;

            string t1 = GraphRules.EdgeTypeBetween(graph, node.edge1From, node.edge1To) ?? "";
            string t2 = GraphRules.EdgeTypeBetween(graph, node.edge2From, node.edge2To) ?? "";

            bool isTypeCrossing = !string.IsNullOrEmpty(t1) && !string.IsNullOrEmpty(t2) && t1 != t2;
            bool isCrossingNode = GraphRules.IsBridgeNode(node);

            if ((isTypeCrossing || isCrossingNode) && positions.ContainsKey(node.id))
            {
                Vector2 pos = positions[node.id];
                Vector2Int c = new Vector2Int(
                    Mathf.Clamp(Mathf.FloorToInt(pos.x), 0, sizeX - 1),
                    Mathf.Clamp(Mathf.FloorToInt(pos.y), 0, sizeY - 1));

                anchors.Add(c);
                candidates.Add(c);
            }
        }

        // 2. Geometry intersections between different edge types
        for (int i = 0; i < graph.edges.Count; i++)
        {
            MapEdge a = graph.edges[i];
            if (a == null) continue;
            if (!positions.ContainsKey(a.fromNodeId) || !positions.ContainsKey(a.toNodeId)) continue;

            Vector2 aA = positions[a.fromNodeId];
            Vector2 aB = positions[a.toNodeId];

            for (int j = i + 1; j < graph.edges.Count; j++)
            {
                MapEdge b = graph.edges[j];
                if (b == null || a.edgeType == b.edgeType) continue;
                if (!positions.ContainsKey(b.fromNodeId) || !positions.ContainsKey(b.toNodeId)) continue;

                if (GeometryUtil.SegmentIntersection(aA, aB, positions[b.fromNodeId], positions[b.toNodeId], 0f, out Vector2 intersection))
                {
                    candidates.Add(new Vector2Int(
                        Mathf.Clamp(Mathf.FloorToInt(intersection.x), 0, sizeX - 1),
                        Mathf.Clamp(Mathf.FloorToInt(intersection.y), 0, sizeY - 1)));
                }
            }
        }
    }

    /// <summary>
    /// Consolidates bridge/crossing candidate cells into clusters and marks exactly one cell per cluster.
    /// Prefers a cell containing an author-placed anchor node, otherwise picks the center cell.
    /// </summary>
    private static void MarkConsolidatedBridges(CellData[,] grid, List<Vector2Int> candidates, HashSet<Vector2Int> anchors)
    {
        const int ClusterReach = 3;

        HashSet<Vector2Int> unassigned = new HashSet<Vector2Int>(candidates);

        while (unassigned.Count > 0)
        {
            Vector2Int seed = default;
            foreach (var c in unassigned) { seed = c; break; }

            List<Vector2Int> cluster = new List<Vector2Int>();
            Queue<Vector2Int> pending = new Queue<Vector2Int>();
            pending.Enqueue(seed);
            unassigned.Remove(seed);

            while (pending.Count > 0)
            {
                Vector2Int current = pending.Dequeue();
                cluster.Add(current);

                List<Vector2Int> near = new List<Vector2Int>();
                foreach (var other in unassigned)
                {
                    if (Mathf.Abs(other.x - current.x) <= ClusterReach &&
                        Mathf.Abs(other.y - current.y) <= ClusterReach)
                        near.Add(other);
                }

                foreach (var n in near)
                {
                    unassigned.Remove(n);
                    pending.Enqueue(n);
                }
            }

            // Crossings from the graph have a node (an anchor). Two types merely overlapping elsewhere are
            // routes that came too close - a bridge there would be redundant, and RebuildSplittingTypes
            // settles the overlap. With no anchor at all (old graphs) the old behaviour stays.
            if (anchors.Count > 0 && !cluster.Exists(c => anchors.Contains(c))) continue;

            Vector2Int chosen = PickBridgeCell(cluster, anchors);
            grid[chosen.x, chosen.y].isBridge = true;
        }
    }

    private static void ClearOverlapsAroundBridges(CellData[,] grid, SimpleTileSetSO tileSet, int sizeX, int sizeY)
    {
        // Prefab 3x3 plus the ring of stubs where the banks enter it
        const int Reach = GraphRules.BridgeFootprintHalf + 2;

        List<Vector2Int> bridges = new List<Vector2Int>();
        for (int x = 0; x < sizeX; x++)
        {
            for (int y = 0; y < sizeY; y++)
            {
                if (grid[x, y].isBridge) bridges.Add(new Vector2Int(x, y));
            }
        }

        int dropped = 0;

        foreach (var b in bridges)
        {
            for (int dx = -Reach; dx <= Reach; dx++)
            {
                for (int dy = -Reach; dy <= Reach; dy++)
                {
                    int x = b.x + dx;
                    int y = b.y + dy;
                    if (x < 0 || y < 0 || x >= sizeX || y >= sizeY) continue;

                    CellData cell = grid[x, y];
                    if (cell.masks.Count < 2) continue;

                    // Priority comes from the order of the types in the tile set
                    string keep = null;
                    foreach (var candidate in tileSet.edgeTiles)
                    {
                        if (candidate != null && cell.masks.ContainsKey(candidate.typeName))
                        {
                            keep = candidate.typeName;
                            break;
                        }
                    }
                    if (keep == null) continue;

                    List<string> drop = new List<string>();
                    foreach (var key in cell.masks.Keys)
                    {
                        if (key != keep) drop.Add(key);
                    }
                    foreach (var key in drop) cell.masks.Remove(key);

                    cell.traversals.RemoveAll(t => t.edgeType != keep);

                    // Inside the 3x3 prefab this is expected, so only cells outside it are counted
                    if (Mathf.Abs(dx) > GraphRules.BridgeFootprintHalf || Mathf.Abs(dy) > GraphRules.BridgeFootprintHalf) dropped++;
                }
            }
        }

        if (dropped > 0) PcgLog.Warning(PcgLog.TileBuilder, $"Dropped overlapping types in {dropped} cell(s) around bridges.");
    }

    private static Vector2Int PickBridgeCell(List<Vector2Int> cluster, HashSet<Vector2Int> anchors)
    {
        foreach (var c in cluster)
        {
            if (anchors.Contains(c)) return c;
        }

        float avgX = 0f, avgY = 0f;
        foreach (var c in cluster) { avgX += c.x; avgY += c.y; }
        avgX /= cluster.Count;
        avgY /= cluster.Count;

        Vector2Int best = cluster[0];
        float bestDist = float.MaxValue;
        foreach (var c in cluster)
        {
            float d = (c.x - avgX) * (c.x - avgX) + (c.y - avgY) * (c.y - avgY);
            if (d < bestDist) { bestDist = d; best = c; }
        }
        return best;
    }


    private static void FillSplitEdgeInteriors(CellData[,] grid, GraphData graph, Dictionary<int, Vector2> nodeGridPositions, int sizeX, int sizeY, float stripEndGap)
    {
        if (graph == null || graph.edges == null || graph.nodes == null) return;

        Dictionary<int, MapNode> nodeDict = new Dictionary<int, MapNode>();
        foreach (var n in graph.nodes) nodeDict[n.id] = n;

        // Whole strips between the banks first. Segments that could not be paired with a right
        // bank get the old per-segment quad fill.
        HashSet<MapEdge> filledByStrips = FillBankStrips(grid, graph, nodeDict, nodeGridPositions, sizeX, sizeY, stripEndGap);

        List<MapEdge> leftEdges = graph.edges.FindAll(e => e.bankSide == BankSide.Left && !filledByStrips.Contains(e));

        foreach (var leftEdge in leftEdges)
        {
            if (!nodeDict.ContainsKey(leftEdge.fromNodeId) || !nodeDict.ContainsKey(leftEdge.toNodeId)) continue;
            if (!nodeGridPositions.ContainsKey(leftEdge.fromNodeId) || !nodeGridPositions.ContainsKey(leftEdge.toNodeId)) continue;

            MapNode leftFrom = nodeDict[leftEdge.fromNodeId];
            MapNode leftTo = nodeDict[leftEdge.toNodeId];

            // The stub-to-corner segment lies in the bridge prefab, which has its own channel
            if (leftFrom.isBridgeCorner || leftTo.isBridgeCorner) continue;

            string edgeType = leftEdge.edgeType ?? "";

            MapNode rightFrom = FindCorrespondingRightNode(leftFrom, graph, nodeDict, edgeType);
            MapNode rightTo = FindCorrespondingRightNode(leftTo, graph, nodeDict, edgeType);

            if (rightFrom == null || rightTo == null) continue;
            if (!nodeGridPositions.ContainsKey(rightFrom.id) || !nodeGridPositions.ContainsKey(rightTo.id)) continue;

            Vector2 p0 = nodeGridPositions[leftFrom.id];
            Vector2 p1 = nodeGridPositions[leftTo.id];
            Vector2 p2 = nodeGridPositions[rightTo.id];
            Vector2 p3 = nodeGridPositions[rightFrom.id];

            Vector2[] quad = new Vector2[] { p0, p1, p2, p3 };

            int minCX = Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(Mathf.Min(p0.x, p1.x), Mathf.Min(p2.x, p3.x))), 0, sizeX - 1);
            int maxCX = Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(Mathf.Max(p0.x, p1.x), Mathf.Max(p2.x, p3.x))), 0, sizeX - 1);
            int minCY = Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(Mathf.Min(p0.y, p1.y), Mathf.Min(p2.y, p3.y))), 0, sizeY - 1);
            int maxCY = Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(Mathf.Max(p0.y, p1.y), Mathf.Max(p2.y, p3.y))), 0, sizeY - 1);

            for (int cx = minCX; cx <= maxCX; cx++)
            {
                for (int cy = minCY; cy <= maxCY; cy++)
                {
                    CellData cell = grid[cx, cy];

                    if (cell.MaskOf(edgeType) != Dir.None) continue;

                    Vector2 cellCenter = new Vector2(cx + 0.5f, cy + 0.5f);
                    if (GeometryUtil.PointInPolygon(cellCenter, quad))
                    {
                        cell.masks[edgeType] = cell.MaskOf(edgeType) | (Dir.North | Dir.South | Dir.East | Dir.West);
                    }
                }
            }
        }

        // The middle of a junction of one type: a polygon through the corners between the arms
        Dictionary<int, List<MapNode>> junctionCorners = new Dictionary<int, List<MapNode>>();
        foreach (var n in graph.nodes)
        {
            if (n == null || n.junctionId < 0 || !nodeGridPositions.ContainsKey(n.id)) continue;
            if (!junctionCorners.ContainsKey(n.junctionId)) junctionCorners[n.junctionId] = new List<MapNode>();
            junctionCorners[n.junctionId].Add(n);
        }
        foreach (var kv in junctionCorners)
        {
            if (kv.Value.Count < 3) continue;
            MapEdge armEdge = graph.edges.Find(e => e.fromNodeId == kv.Value[0].id || e.toNodeId == kv.Value[0].id);
            if (armEdge == null) continue;
            string edgeType = armEdge.edgeType ?? "";

            Vector2 centre = Vector2.zero;
            foreach (var n in kv.Value) centre += nodeGridPositions[n.id];
            centre /= kv.Value.Count;
            List<Vector2> pts = kv.Value.ConvertAll(n => nodeGridPositions[n.id]);
            pts.Sort((a, b) => Mathf.Atan2(a.y - centre.y, a.x - centre.x).CompareTo(Mathf.Atan2(b.y - centre.y, b.x - centre.x)));
            Vector2[] poly = pts.ToArray();

            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach (var p in poly)
            {
                minX = Mathf.Min(minX, p.x); minY = Mathf.Min(minY, p.y);
                maxX = Mathf.Max(maxX, p.x); maxY = Mathf.Max(maxY, p.y);
            }
            for (int cx = Mathf.Clamp(Mathf.FloorToInt(minX), 0, sizeX - 1); cx <= Mathf.Clamp(Mathf.CeilToInt(maxX), 0, sizeX - 1); cx++)
            {
                for (int cy = Mathf.Clamp(Mathf.FloorToInt(minY), 0, sizeY - 1); cy <= Mathf.Clamp(Mathf.CeilToInt(maxY), 0, sizeY - 1); cy++)
                {
                    CellData cell = grid[cx, cy];
                    if (cell.MaskOf(edgeType) != Dir.None) continue;
                    if (GeometryUtil.PointInPolygon(new Vector2(cx + 0.5f, cy + 0.5f), poly))
                        cell.masks[edgeType] = Dir.North | Dir.South | Dir.East | Dir.West;
                }
            }
        }

        // The channel mouth at a bridge: the cells between a pair of stubs. Their centres lie exactly
        // on the quad's edge, where point-in-polygon is unreliable, so they are filled directly.
        foreach (var stub in graph.nodes)
        {
            if (stub == null || !stub.isBridgeStub || stub.bankSide != BankSide.Left) continue;
            if (!nodeDict.ContainsKey(stub.bridgePartnerId)) continue;
            if (!nodeGridPositions.ContainsKey(stub.id) || !nodeGridPositions.ContainsKey(stub.bridgePartnerId)) continue;

            string edgeType = stub.typeName ?? "";
            Vector2 a = nodeGridPositions[stub.id];
            Vector2 b = nodeGridPositions[stub.bridgePartnerId];
            Vector2Int cellA = new Vector2Int(Mathf.FloorToInt(a.x), Mathf.FloorToInt(a.y));
            Vector2Int cellB = new Vector2Int(Mathf.FloorToInt(b.x), Mathf.FloorToInt(b.y));

            foreach (var hit in EdgeRasterizer.Trace(a, b, sizeX, sizeY))
            {
                Vector2Int c = new Vector2Int(hit.cx, hit.cy);
                if (c == cellA || c == cellB) continue;

                CellData cell = grid[hit.cx, hit.cy];
                if (cell.MaskOf(edgeType) != Dir.None) continue;
                cell.masks[edgeType] = Dir.North | Dir.South | Dir.East | Dir.West;
            }
        }
    }

    /// <summary>A continuous run of one bank: its nodes in order and the edges between them.</summary>
    private class BankChain
    {
        public string edgeType;
        public List<int> nodes = new List<int>();
        public List<MapEdge> edges = new List<MapEdge>();
    }

    // A larger gap between the ends of a bank pair means they are not banks of the same channel.
    // Wider types (a suggested width in the tile set) raise this limit.
    private const float DefaultMaxStripEndGap = 6f;

    /// <summary>
    /// Fills the inside of split edges as whole strips: the left bank end to end plus the right
    /// bank in reverse form one polygon. This does not depend on both banks having the same number
    /// of nodes or on the nodes lying opposite each other; pairing node by node got lost on bends
    /// and after CellDisambiguation's changes, leaving holes.
    /// Returns the left edges handled this way.
    /// </summary>
    private static HashSet<MapEdge> FillBankStrips(CellData[,] grid, GraphData graph, Dictionary<int, MapNode> nodeDict,
        Dictionary<int, Vector2> nodeGridPositions, int sizeX, int sizeY, float maxEndGap)
    {
        HashSet<MapEdge> handled = new HashSet<MapEdge>();

        List<BankChain> leftChains = BuildBankChains(graph, nodeDict, BankSide.Left);
        List<BankChain> rightChains = BuildBankChains(graph, nodeDict, BankSide.Right);

        Dictionary<int, List<int>> rightChainsOfNode = new Dictionary<int, List<int>>();
        for (int i = 0; i < rightChains.Count; i++)
        {
            foreach (int id in rightChains[i].nodes)
            {
                if (!rightChainsOfNode.ContainsKey(id)) rightChainsOfNode[id] = new List<int>();
                if (!rightChainsOfNode[id].Contains(i)) rightChainsOfNode[id].Add(i);
            }
        }

        foreach (var left in leftChains)
        {
            // The right bank is chosen by a vote of the left bank nodes' partners
            Dictionary<int, int> votes = new Dictionary<int, int>();
            foreach (int id in left.nodes)
            {
                MapNode n = nodeDict[id];
                int partner = nodeDict.ContainsKey(n.bankPartnerId) ? n.bankPartnerId
                            : (n.isBridgeStub ? n.bridgePartnerId : -1);
                if (!rightChainsOfNode.TryGetValue(partner, out List<int> owners)) continue;

                foreach (int idx in owners)
                {
                    if (rightChains[idx].edgeType != left.edgeType) continue;
                    votes[idx] = votes.TryGetValue(idx, out int v) ? v + 1 : 1;
                }
            }
            if (votes.Count == 0) continue;

            int best = -1;
            foreach (var kv in votes)
            {
                if (best < 0 || kv.Value > votes[best]) best = kv.Key;
            }
            BankChain right = rightChains[best];

            List<Vector2> leftPts = new List<Vector2>();
            List<Vector2> rightPts = new List<Vector2>();
            bool missing = false;
            foreach (int id in left.nodes) { if (nodeGridPositions.TryGetValue(id, out Vector2 p)) leftPts.Add(p); else missing = true; }
            foreach (int id in right.nodes) { if (nodeGridPositions.TryGetValue(id, out Vector2 p)) rightPts.Add(p); else missing = true; }
            if (missing || leftPts.Count < 2 || rightPts.Count < 2) continue;

            // Right bank in the same direction as the left
            Vector2 l0 = leftPts[0], ln = leftPts[leftPts.Count - 1];
            Vector2 r0 = rightPts[0], rn = rightPts[rightPts.Count - 1];
            float same = Vector2.Distance(l0, r0) + Vector2.Distance(ln, rn);
            float flipped = Vector2.Distance(l0, rn) + Vector2.Distance(ln, r0);
            if (flipped < same)
            {
                rightPts.Reverse();
                r0 = rightPts[0];
                rn = rightPts[rightPts.Count - 1];
            }

            if (Vector2.Distance(l0, r0) > maxEndGap || Vector2.Distance(ln, rn) > maxEndGap) continue;

            List<Vector2> polygon = new List<Vector2>(leftPts);
            for (int i = rightPts.Count - 1; i >= 0; i--) polygon.Add(rightPts[i]);
            Vector2[] poly = polygon.ToArray();

            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach (var p in poly)
            {
                minX = Mathf.Min(minX, p.x); minY = Mathf.Min(minY, p.y);
                maxX = Mathf.Max(maxX, p.x); maxY = Mathf.Max(maxY, p.y);
            }

            int minCX = Mathf.Clamp(Mathf.FloorToInt(minX), 0, sizeX - 1);
            int maxCX = Mathf.Clamp(Mathf.CeilToInt(maxX), 0, sizeX - 1);
            int minCY = Mathf.Clamp(Mathf.FloorToInt(minY), 0, sizeY - 1);
            int maxCY = Mathf.Clamp(Mathf.CeilToInt(maxY), 0, sizeY - 1);

            for (int cx = minCX; cx <= maxCX; cx++)
            {
                for (int cy = minCY; cy <= maxCY; cy++)
                {
                    CellData cell = grid[cx, cy];
                    if (cell.MaskOf(left.edgeType) != Dir.None) continue;

                    if (GeometryUtil.PointInPolygon(new Vector2(cx + 0.5f, cy + 0.5f), poly))
                    {
                        cell.masks[left.edgeType] = Dir.North | Dir.South | Dir.East | Dir.West;
                    }
                }
            }

            handled.UnionWith(left.edges);
        }

        return handled;
    }

    /// <summary>
    /// Splits the edges of one bank into continuous runs. A run passes through a node only when it
    /// has exactly two edges of the same type and bank; a run ends at a bridge stub, a fork, a
    /// shared crossing node or the end of the route. Stub-to-corner edges are skipped: they lie in
    /// the bridge prefab, which has its own channel.
    /// </summary>
    private static List<BankChain> BuildBankChains(GraphData graph, Dictionary<int, MapNode> nodeDict, BankSide side)
    {
        Dictionary<int, List<MapEdge>> incident = new Dictionary<int, List<MapEdge>>();
        foreach (var e in graph.edges)
        {
            if (e == null || e.bankSide != side || e.fromNodeId == e.toNodeId) continue;
            if (!nodeDict.TryGetValue(e.fromNodeId, out MapNode a) || !nodeDict.TryGetValue(e.toNodeId, out MapNode b)) continue;
            if (a.isBridgeCorner || b.isBridgeCorner) continue;

            if (!incident.ContainsKey(e.fromNodeId)) incident[e.fromNodeId] = new List<MapEdge>();
            if (!incident.ContainsKey(e.toNodeId)) incident[e.toNodeId] = new List<MapEdge>();
            incident[e.fromNodeId].Add(e);
            incident[e.toNodeId].Add(e);
        }

        bool PassesThrough(int id, string type)
        {
            if (nodeDict[id].isBridgeStub) return false;
            int count = 0;
            foreach (var e in incident[id]) if (e.edgeType == type) count++;
            return count == 2;
        }

        HashSet<MapEdge> used = new HashSet<MapEdge>();
        List<BankChain> chains = new List<BankChain>();

        // Start from the end nodes first, then whatever is left (closed loops)
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (var kv in incident)
            {
                foreach (var first in kv.Value)
                {
                    if (used.Contains(first)) continue;
                    string type = first.edgeType ?? "";
                    if (pass == 0 && PassesThrough(kv.Key, type)) continue;

                    BankChain chain = new BankChain { edgeType = type };
                    chain.nodes.Add(kv.Key);

                    MapEdge e = first;
                    int prev = kv.Key;
                    while (true)
                    {
                        used.Add(e);
                        chain.edges.Add(e);
                        int next = (e.fromNodeId == prev) ? e.toNodeId : e.fromNodeId;
                        chain.nodes.Add(next);

                        if (next == kv.Key || !PassesThrough(next, type)) break;

                        MapEdge f = null;
                        foreach (var cand in incident[next])
                        {
                            if (cand != e && cand.edgeType == type) { f = cand; break; }
                        }
                        if (f == null || used.Contains(f)) break;

                        e = f;
                        prev = next;
                    }

                    chains.Add(chain);
                }
            }
        }

        return chains;
    }

    private static MapNode FindCorrespondingRightNode(MapNode leftNode, GraphData graph, Dictionary<int, MapNode> nodeDict, string edgeType = "")
    {
        // 0. Stub at a bridge: the partner across the channel mouth is stored directly
        if (leftNode.isBridgeStub && nodeDict.ContainsKey(leftNode.bridgePartnerId))
        {
            return nodeDict[leftNode.bridgePartnerId];
        }

        // 0b. The node split from the same centre-line node
        if (nodeDict.ContainsKey(leftNode.bankPartnerId))
        {
            return nodeDict[leftNode.bankPartnerId];
        }

        // 1. Direct edge connection to a Right bank node of the same type.
        // Without the type filter a river's left bank could be paired with a crossing path's
        // right bank, producing a bogus quad.
        List<MapEdge> connecting = graph.edges.FindAll(e =>
            (string.IsNullOrEmpty(edgeType) || e.edgeType == edgeType) &&
            ((e.fromNodeId == leftNode.id && nodeDict.ContainsKey(e.toNodeId) && nodeDict[e.toNodeId].bankSide == BankSide.Right) ||
             (e.toNodeId == leftNode.id && nodeDict.ContainsKey(e.fromNodeId) && nodeDict[e.fromNodeId].bankSide == BankSide.Right)));

        if (connecting.Count > 0)
        {
            int rId = (connecting[0].fromNodeId == leftNode.id) ? connecting[0].toNodeId : connecting[0].fromNodeId;
            return nodeDict[rId];
        }

        // 2. Fallback: closest Right bank node matching edgeType
        MapNode bestRight = null;
        float minDist = float.MaxValue;
        string targetType = !string.IsNullOrEmpty(edgeType) ? edgeType : leftNode.typeName;

        foreach (var node in graph.nodes)
        {
            if (node.bankSide != BankSide.Right) continue;
            if (!string.IsNullOrEmpty(targetType) && node.typeName != targetType) continue;

            float dist = Vector2.Distance(leftNode.position, node.position);
            if (dist < minDist)
            {
                minDist = dist;
                bestRight = node;
            }
        }

        return bestRight;
    }

    private static CrossingTileSet GetCrossingTileSet(CellData cell, SimpleTileSetSO tileSet)
    {
        if (cell == null || tileSet == null || tileSet.crossingTiles == null || tileSet.crossingTiles.Count == 0)
            return null;

        if (cell.nodes != null)
        {
            foreach (var node in cell.nodes)
            {
                if (node == null) continue;
                CrossingTileSet set = tileSet.GetCrossingTiles(node.typeName);
                if (set != null) return set;
            }
        }

        if (cell.masks != null && cell.masks.Count >= 2)
        {
            List<string> keys = new List<string>(cell.masks.Keys);
            for (int i = 0; i < keys.Count; i++)
            {
                for (int j = i + 1; j < keys.Count; j++)
                {
                    var def = SettingsService.FindIntersectionForCrossing(keys[i], keys[j]);
                    if (def != null)
                    {
                        CrossingTileSet set = tileSet.GetCrossingTiles(def.name);
                        if (set != null) return set;
                    }
                }
            }
        }

        return null;
    }

    private static void EnsureGroundUnderlays(GameObject mapHolder, CellData[,] grid, SimpleTileSetSO tileSet, int sizeX, int sizeY, float worldTileSpacing)
    {
        if (tileSet == null || mapHolder == null) return;

        for (int x = 0; x < sizeX; x++)
        {
            for (int y = 0; y < sizeY; y++)
            {
                CellData cell = grid[x, y];
                if (cell == null) continue;

                bool isNonGround = cell.isBridge || cell.inBridgeFootprint || cell.masks.Count > 0 || cell.sideFill != null;
                if (!isNonGround) continue;

                Vector3 worldPos = new Vector3(x * worldTileSpacing, 0f, y * worldTileSpacing);
                GameObject underObj = null;

                // A bridge gets its crossing's underlay when it has one; everything else gets ground
                CrossingTileSet crossingSet = cell.isBridge ? GetCrossingTileSet(cell, tileSet) : null;
                if (crossingSet != null && crossingSet.bridgeUnderlay != null)
                {
                    float underAngle = (90f - BridgeBaseAngle(cell, crossingSet))
                                       + tileSet.baseRotationOffset + crossingSet.bridgeUnderlayRotationOffset;
                    underObj = SpawnAsset(crossingSet.bridgeUnderlay, worldPos, underAngle, $"Tile_BridgeUnderlay_{x}_{y}", 0);
                }
                else if (tileSet.ground != null)
                {
                    underObj = SpawnAsset(tileSet.ground, worldPos, 0f, $"Tile_GroundBase_{x}_{y}", 0);
                }

                if (underObj != null) underObj.transform.SetParent(mapHolder.transform);
            }
        }
    }

    /// <summary>
    /// For each asymmetric type with a "Fill" tile: the lines of that type divide the map into
    /// regions (cells with the type are walls, 4-connected). Sampling just left and just right of
    /// every segment, following the stored edge direction, tells which regions lie on which side.
    /// The side with fewer ground cells is filled. Only bare ground is covered; paths, rivers and
    /// bridges are left alone. If the line does not divide the map (both sides connect), there is
    /// nothing to choose and only a warning is logged.
    /// </summary>
    private static void FillAsymmetricSides(CellData[,] grid, GraphData graph, SimpleTileSetSO tileSet,
        Dictionary<int, Vector2> nodeGridPositions, int sizeX, int sizeY)
    {
        if (graph == null || graph.edges == null || tileSet == null || tileSet.edgeTiles == null) return;

        bool Fillable(CellData c) => c.masks.Count == 0 && !c.isBridge && !c.inBridgeFootprint && c.sideFill == null;

        foreach (var tiles in tileSet.edgeTiles)
        {
            if (tiles == null || tiles.fill == null || string.IsNullOrEmpty(tiles.typeName)) continue;
            if (!SettingsService.IsAsymmetric(tiles.typeName)) continue;

            string type = tiles.typeName;
            List<MapEdge> edges = graph.edges.FindAll(e => e != null && e.edgeType == type &&
                nodeGridPositions.ContainsKey(e.fromNodeId) && nodeGridPositions.ContainsKey(e.toNodeId));
            if (edges.Count == 0) continue;

            // 1. Regions separated by this type's lines: -1 = wall (a cell with the type)
            int[,] region = new int[sizeX, sizeY];
            for (int x = 0; x < sizeX; x++)
                for (int y = 0; y < sizeY; y++)
                    region[x, y] = (grid[x, y].MaskOf(type) != Dir.None) ? -1 : 0;

            List<int> fillableCount = new List<int> { 0 }; // index = region id, 0 unused
            Queue<Vector2Int> queue = new Queue<Vector2Int>();
            Vector2Int[] steps = { new Vector2Int(1, 0), new Vector2Int(-1, 0), new Vector2Int(0, 1), new Vector2Int(0, -1) };

            for (int x = 0; x < sizeX; x++)
            {
                for (int y = 0; y < sizeY; y++)
                {
                    if (region[x, y] != 0) continue;

                    int id = fillableCount.Count;
                    int count = 0;
                    region[x, y] = id;
                    queue.Enqueue(new Vector2Int(x, y));

                    while (queue.Count > 0)
                    {
                        Vector2Int c = queue.Dequeue();
                        if (Fillable(grid[c.x, c.y])) count++;

                        foreach (var st in steps)
                        {
                            int nx = c.x + st.x, ny = c.y + st.y;
                            if (nx < 0 || ny < 0 || nx >= sizeX || ny >= sizeY || region[nx, ny] != 0) continue;
                            region[nx, ny] = id;
                            queue.Enqueue(new Vector2Int(nx, ny));
                        }
                    }

                    fillableCount.Add(count);
                }
            }

            // 2. Which regions lie on the left and which on the right of the line
            HashSet<int> left = new HashSet<int>();
            HashSet<int> right = new HashSet<int>();

            void AddSeed(Vector2 p, HashSet<int> side)
            {
                int cx = Mathf.FloorToInt(p.x);
                int cy = Mathf.FloorToInt(p.y);
                if (cx < 0 || cy < 0 || cx >= sizeX || cy >= sizeY) return;
                if (region[cx, cy] > 0) side.Add(region[cx, cy]);
            }

            foreach (var e in edges)
            {
                Vector2 a = nodeGridPositions[e.fromNodeId];
                Vector2 b = nodeGridPositions[e.toNodeId];
                Vector2 d = b - a;
                float len = d.magnitude;
                if (len < 0.0001f) continue;

                Vector2 normalLeft = new Vector2(-d.y, d.x) / len;
                int samples = Mathf.Max(1, Mathf.CeilToInt(len * 4f));
                for (int k = 0; k <= samples; k++)
                {
                    Vector2 p = a + d * (k / (float)samples);
                    AddSeed(p + normalLeft * 0.8f, left);
                    AddSeed(p - normalLeft * 0.8f, right);
                }
            }

            // A region seen from both sides means the line does not divide the map there
            HashSet<int> both = new HashSet<int>(left);
            both.IntersectWith(right);
            if (both.Count > 0)
            {
                PcgLog.Warning(PcgLog.TileBuilder, $"{type} does not split the map into two sides in some places " +
                                 "(its ends should reach the map border or close on themselves), so those areas get no fill.");
                left.ExceptWith(both);
                right.ExceptWith(both);
            }

            int Total(HashSet<int> side)
            {
                int n = 0;
                foreach (int id in side) n += fillableCount[id];
                return n;
            }

            int leftCount = Total(left);
            int rightCount = Total(right);
            if (leftCount == 0 && rightCount == 0) continue;

            // 3. The smaller side gets the "Fill" tile
            HashSet<int> chosen = (leftCount <= rightCount) ? left : right;
            for (int x = 0; x < sizeX; x++)
            {
                for (int y = 0; y < sizeY; y++)
                {
                    if (chosen.Contains(region[x, y]) && Fillable(grid[x, y])) grid[x, y].sideFill = type;
                }
            }
        }
    }

    private static readonly Dir[] DirsNESW = { Dir.North, Dir.East, Dir.South, Dir.West };

    /// <summary>
    /// Rebuilds the tiles of splitting types (river, road) from the area they cover.
    ///
    /// The banks from the graph only decide which cells belong to the bed: the bank cells plus the
    /// interior filled between them. Drawing straight from the edge passes broke on every flaw in a
    /// route - two passes in a cell (a flipped bank), a bank straying into the bed, a gap in the fill,
    /// two rivers meeting. Here the area is tidied first (holes, one-cell narrowings, spurs, straight
    /// entries into bridges), then every bank cell gets the tile its neighbours call for: a straight,
    /// an outer or an inner corner, always with the water on the same side of the heading as before
    /// (on the left).
    /// </summary>
    private static void RebuildSplittingTypes(CellData[,] grid, GraphData graph, SimpleTileSetSO tileSet,
        Dictionary<int, Vector2> nodeGridPositions, int sizeX, int sizeY)
    {
        if (SettingsService.Current == null || SettingsService.Current.edgeTypes == null) return;

        // Order = priority, as when choosing a tile: the tile set first, then the settings
        List<string> types = new List<string>();
        foreach (var set in tileSet.edgeTiles)
        {
            if (set != null && IsSplittingType(set.typeName) && !types.Contains(set.typeName)) types.Add(set.typeName);
        }
        foreach (var def in SettingsService.Current.edgeTypes)
        {
            if (def.splitting && !types.Contains(def.name)) types.Add(def.name);
        }
        if (types.Count == 0) return;

        bool OnMap(int x, int y) => x >= 0 && y >= 0 && x < sizeX && y < sizeY;

        // --- Bridges: the entries into the 3x3 prefab and the corridor walls next to them ---
        Dictionary<string, bool[,]> forced = new Dictionary<string, bool[,]>();
        Dictionary<string, bool[,]> footprintFor = new Dictionary<string, bool[,]>();
        foreach (var t in types)
        {
            forced[t] = new bool[sizeX, sizeY];
            footprintFor[t] = new bool[sizeX, sizeY];
        }
        bool[,] forbidden = new bool[sizeX, sizeY];

        for (int bx = 0; bx < sizeX; bx++)
        {
            for (int by = 0; by < sizeY; by++)
            {
                CellData bridge = grid[bx, by];
                if (!bridge.isBridge) continue;

                CrossingTileSet crossing = GetCrossingTileSet(bridge, tileSet);
                string type1 = crossing != null ? crossing.edgeType1 : null;
                string type2 = crossing != null ? crossing.edgeType2 : null;
                if (crossing == null)
                {
                    List<string> present = new List<string>();
                    foreach (var k in bridge.masks.Keys) present.Add(k);
                    if (present.Count < 2) continue;
                    type1 = present[0];
                    type2 = present[1];
                }

                // The same rotation the prefab is placed with: 0° = type 1 runs north-south
                bool type1Vertical = Mathf.RoundToInt(BridgeBaseAngle(bridge, crossing)) % 180 == 0;
                int half = GraphRules.BridgeFootprintHalf;

                foreach (var t in new[] { type1, type2 })
                {
                    if (t == null || !footprintFor.ContainsKey(t)) continue;
                    for (int dx = -half; dx <= half; dx++)
                        for (int dy = -half; dy <= half; dy++)
                            if (OnMap(bx + dx, by + dy)) footprintFor[t][bx + dx, by + dy] = true;
                }

                for (int side = 0; side < 4; side++)
                {
                    bool vertical = side == 0 || side == 2;
                    string t = (vertical == type1Vertical) ? type1 : type2;
                    if (t == null || !forced.ContainsKey(t)) continue;

                    Vector2Int outward = StepOf(DirsNESW[side]);
                    Vector2Int along = StepOf(DirsNESW[(side + 1) % 4]);

                    // The cells in front of the prefab: bank | bed | bank; the corners of the ring stay ground,
                    // otherwise the bank would not enter the prefab straight. The three cells behind them belong
                    // to the route too - without them the middle of the entry could turn as a corner instead of
                    // bed. Further out the route may turn freely.
                    for (int depth = half + 1; depth <= half + 2; depth++)
                    {
                        for (int k = -half - 1; k <= half + 1; k++)
                        {
                            int x = bx + outward.x * depth + along.x * k;
                            int y = by + outward.y * depth + along.y * k;
                            if (!OnMap(x, y)) continue;
                            if (Mathf.Abs(k) <= half) forced[t][x, y] = true;
                            else if (depth == half + 1) forbidden[x, y] = true;
                        }
                    }
                }
            }
        }

        // --- Who owns each cell. Two types want the same cell only where the routes came too close.
        // A contested cell goes to the route whose uncontested part is nearer (flooding out from the
        // uncontested cells), so routes running right next to each other both stay, just narrower -
        // giving one type priority cut the other one across.
        bool ForcedFor(string t, int x, int y) => forced.ContainsKey(t) && forced[t][x, y];
        bool ForcedForAnyOther(string t, int x, int y)
        {
            foreach (var kv in forced) if (kv.Key != t && kv.Value[x, y]) return true;
            return false;
        }

        string[,] owner = new string[sizeX, sizeY];
        List<string>[,] wanted = new List<string>[sizeX, sizeY];
        Queue<Vector2Int> spread = new Queue<Vector2Int>();
        for (int x = 0; x < sizeX; x++)
        {
            for (int y = 0; y < sizeY; y++)
            {
                CellData c = grid[x, y];
                if (c.inBridgeFootprint) continue;

                List<string> want = new List<string>();
                foreach (var t in types)
                {
                    if (ForcedFor(t, x, y)) { want.Clear(); want.Add(t); break; }
                    if (c.MaskOf(t) != Dir.None && !forbidden[x, y] && !ForcedForAnyOther(t, x, y)) want.Add(t);
                }
                if (want.Count == 0) continue;
                wanted[x, y] = want;
                if (want.Count == 1)
                {
                    owner[x, y] = want[0];
                    spread.Enqueue(new Vector2Int(x, y));
                }
            }
        }
        while (spread.Count > 0)
        {
            Vector2Int c = spread.Dequeue();
            foreach (var d in DirsNESW)
            {
                Vector2Int n = c + StepOf(d);
                if (!OnMap(n.x, n.y) || owner[n.x, n.y] != null || wanted[n.x, n.y] == null) continue;
                if (!wanted[n.x, n.y].Contains(owner[c.x, c.y])) continue;
                owner[n.x, n.y] = owner[c.x, c.y];
                spread.Enqueue(n);
            }
        }
        for (int x = 0; x < sizeX; x++)
            for (int y = 0; y < sizeY; y++)
                if (owner[x, y] == null && wanted[x, y] != null) owner[x, y] = wanted[x, y][0];

        // --- The area of each type in turn; cells added while tidying get an owner too ---
        bool[,] claimed = new bool[sizeX, sizeY];
        Dictionary<string, bool[,]> regions = new Dictionary<string, bool[,]>();
        Dictionary<string, int> widths = tileSet.GetSuggestedWidths();
        Dictionary<string, BorderMouths> mouthsOf = new Dictionary<string, BorderMouths>();

        foreach (var type in types)
        {
            bool[,] region = new bool[sizeX, sizeY];
            bool[,] fp = footprintFor[type];
            bool[,] mine = forced[type];

            bool ForcedForOther(int x, int y)
            {
                foreach (var kv in forced) if (kv.Key != type && kv.Value[x, y]) return true;
                return false;
            }

            bool CanAdd(int x, int y) =>
                OnMap(x, y) && !region[x, y] && !grid[x, y].inBridgeFootprint &&
                (mine[x, y] || (!forbidden[x, y] && !claimed[x, y] && !ForcedForOther(x, y) &&
                                (owner[x, y] == null || owner[x, y] == type)));

            bool any = false;
            for (int x = 0; x < sizeX; x++)
            {
                for (int y = 0; y < sizeY; y++)
                {
                    if (owner[x, y] != type || (claimed[x, y] && !mine[x, y])) continue;
                    region[x, y] = true;
                    any = true;
                }
            }
            if (!any) continue;

            // Beyond the map the route continues as it does in the last cell at the border, but only
            // where the graph's route really leaves the map. Elsewhere the outside is land, so an
            // area that merely reaches the border gets a bank there instead of flowing out.
            int width = widths.TryGetValue(type, out int w) ? w : SimpleTileSetSO.MinSuggestedWidth;
            BorderMouths mouths = FindBorderMouths(graph, type, nodeGridPositions, sizeX, sizeY, 3 * width);
            mouthsOf[type] = mouths;

            bool In(int x, int y)
            {
                if (!OnMap(x, y) && !IsMouth(mouths, x, y, sizeX, sizeY)) return false;
                x = Mathf.Clamp(x, 0, sizeX - 1);
                y = Mathf.Clamp(y, 0, sizeY - 1);
                return region[x, y] || fp[x, y];
            }

            // Closing (notches and gaps up to two cells), holes, opening (hooks and anything narrower
            // than bank | bed | bank), and finally tidying cell by cell
            bool[,] closed = Dilate(region, sizeX, sizeY, CanAdd);
            Erode(closed, mine, sizeX, sizeY, (x, y) =>
                In(x, y) || ((OnMap(x, y) || IsMouth(mouths, x, y, sizeX, sizeY)) &&
                             closed[Mathf.Clamp(x, 0, sizeX - 1), Mathf.Clamp(y, 0, sizeY - 1)]));
            for (int x = 0; x < sizeX; x++) for (int y = 0; y < sizeY; y++) region[x, y] |= closed[x, y];

            FillRegionHoles(region, grid, sizeX, sizeY, CanAdd);

            bool[,] opened = (bool[,])region.Clone();
            Erode(opened, mine, sizeX, sizeY, In);
            bool[,] reopened = Dilate(opened, sizeX, sizeY, (x, y) => region[x, y]);
            for (int x = 0; x < sizeX; x++) for (int y = 0; y < sizeY; y++) region[x, y] = reopened[x, y] || mine[x, y];

            TidyRegion(region, mine, sizeX, sizeY, In, CanAdd, grid);

            // Pieces of one route split apart by the tidying (e.g. a corner of a bridge ring in the way
            // of a route arriving diagonally) are joined by the shortest channel and tidied once more
            if (ConnectRoutePieces(region, type, graph, nodeGridPositions, fp, sizeX, sizeY, CanAdd))
                TidyRegion(region, mine, sizeX, sizeY, In, CanAdd, grid);

            for (int x = 0; x < sizeX; x++)
                for (int y = 0; y < sizeY; y++)
                    if (region[x, y]) claimed[x, y] = true;
            regions[type] = region;
        }

        // --- Write back: the bed as fill, bank cells with a single pass of known direction ---
        for (int x = 0; x < sizeX; x++)
        {
            for (int y = 0; y < sizeY; y++)
            {
                CellData c = grid[x, y];
                foreach (var t in types) c.masks.Remove(t);
                c.traversals.RemoveAll(t => types.Contains(t.edgeType));
            }
        }

        foreach (var kv in regions)
        {
            string type = kv.Key;
            bool[,] region = kv.Value;
            bool[,] fp = footprintFor[type];
            BorderMouths mouths = mouthsOf[type];

            bool In(int x, int y)
            {
                if (!OnMap(x, y) && !IsMouth(mouths, x, y, sizeX, sizeY)) return false;
                x = Mathf.Clamp(x, 0, sizeX - 1);
                y = Mathf.Clamp(y, 0, sizeY - 1);
                return region[x, y] || fp[x, y];
            }

            for (int x = 0; x < sizeX; x++)
            {
                for (int y = 0; y < sizeY; y++)
                {
                    if (!region[x, y]) continue;
                    CellData c = grid[x, y];

                    if (!TryBankShape(x, y, In, out Dir enter, out Dir exit))
                    {
                        c.masks[type] = Dir.North | Dir.East | Dir.South | Dir.West;
                        continue;
                    }

                    RecordTraversal(c, enter, exit, type, BankSide.Left);
                }
            }
        }
    }

    /// <summary>
    /// Where routes of one type leave the map, as stretches of the map edge. The edge is walked as a
    /// single loop (see <see cref="PerimeterOf"/>), so the two banks of a route leaving through a
    /// corner - one through each side - still form one stretch.
    /// </summary>
    private class BorderMouths
    {
        public float length;
        public List<(float from, float to)> open = new List<(float, float)>();

        public bool Contains(float s)
        {
            foreach (var (from, to) in open)
            {
                if (from <= to ? (s >= from && s <= to) : (s >= from || s <= to)) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Position along the map edge, counter-clockwise from the south-west corner: the south side
    /// (x 0..sizeX), the east side (y 0..sizeY), the north side (x sizeX..0), the west side (y sizeY..0).
    /// The point is first pulled onto the edge.
    /// </summary>
    private static float PerimeterOf(Vector2 p, int sizeX, int sizeY)
    {
        float x = Mathf.Clamp(p.x, 0f, sizeX);
        float y = Mathf.Clamp(p.y, 0f, sizeY);
        // The side the point is closest to (outside the map: the one it lies beyond the most)
        float dS = p.y, dE = sizeX - p.x, dN = sizeY - p.y, dW = p.x;
        float min = Mathf.Min(Mathf.Min(dS, dE), Mathf.Min(dN, dW));
        if (min == dS) return x;
        if (min == dE) return sizeX + y;
        if (min == dN) return sizeX + sizeY + (sizeX - x);
        return 2 * sizeX + sizeY + (sizeY - y);
    }

    /// <summary>
    /// The stretches of the map edge where a route of <paramref name="type"/> leaves the map: one cell
    /// either side of every place an edge of the type crosses the border, and the whole stretch between
    /// the two banks of one route (neighbouring crossings whose bank nodes are partners, at most
    /// <paramref name="maxGap"/> apart - earlier steps can push the banks of a mouth apart), with its
    /// bed between them.
    /// </summary>
    private static BorderMouths FindBorderMouths(GraphData graph, string type, Dictionary<int, Vector2> nodeGridPositions,
        int sizeX, int sizeY, int maxGap)
    {
        BorderMouths mouths = new BorderMouths { length = 2f * (sizeX + sizeY) };
        List<(float at, MapEdge edge, bool leaves)> crossings = new List<(float, MapEdge, bool)>();

        bool OnMap(Vector2 p) => p.x >= 0f && p.y >= 0f && p.x <= sizeX && p.y <= sizeY;

        Dictionary<int, List<int>> neighbours = new Dictionary<int, List<int>>();
        foreach (var e in graph.edges)
        {
            if (e == null || e.edgeType != type) continue;
            if (!neighbours.ContainsKey(e.fromNodeId)) neighbours[e.fromNodeId] = new List<int>();
            if (!neighbours.ContainsKey(e.toNodeId)) neighbours[e.toNodeId] = new List<int>();
            neighbours[e.fromNodeId].Add(e.toNodeId);
            neighbours[e.toNodeId].Add(e.fromNodeId);
        }

        // A route leaves the map when, followed outwards from the crossing, it ends while still outside.
        // A bank that only dips out (a node clamped onto the border and pushed out) comes back in.
        bool LeavesMap(int insideId, int outsideId)
        {
            int prev = insideId, current = outsideId;
            for (int steps = 0; steps < 64; steps++)
            {
                if (!neighbours.TryGetValue(current, out List<int> next)) return true;
                int forward = -1, count = 0;
                foreach (int n in next) if (n != prev) { forward = n; count++; }
                if (count == 0) return true;                      // the end of the route
                if (count > 1) return true;                       // a fork outside the map: leave it open
                if (!nodeGridPositions.TryGetValue(forward, out Vector2 p)) return true;
                if (OnMap(p)) return false;                       // back into the map: only a dip
                prev = current;
                current = forward;
            }
            return true;
        }

        foreach (var e in graph.edges)
        {
            if (e == null || e.edgeType != type) continue;
            if (!nodeGridPositions.TryGetValue(e.fromNodeId, out Vector2 a) || !nodeGridPositions.TryGetValue(e.toNodeId, out Vector2 b)) continue;
            if (OnMap(a) == OnMap(b)) continue;
            bool leaves = LeavesMap(OnMap(a) ? e.fromNodeId : e.toNodeId, OnMap(a) ? e.toNodeId : e.fromNodeId);

            Vector2 inside = OnMap(a) ? a : b;
            Vector2 outside = OnMap(a) ? b : a;
            Vector2 d = outside - inside;

            // Where the segment leaves the map: the first border line it reaches
            float t = 1f;
            if (outside.x < 0f) t = Mathf.Min(t, -inside.x / d.x);
            if (outside.x > sizeX) t = Mathf.Min(t, (sizeX - inside.x) / d.x);
            if (outside.y < 0f) t = Mathf.Min(t, -inside.y / d.y);
            if (outside.y > sizeY) t = Mathf.Min(t, (sizeY - inside.y) / d.y);
            crossings.Add((PerimeterOf(inside + d * t, sizeX, sizeY), e, leaves));
        }
        if (crossings.Count == 0) return mouths;

        // Two crossings belong to one route when a node of one edge is the bank partner of a node of the other
        Dictionary<int, MapNode> nodes = graph.NodesById();
        bool Partners(MapEdge a, MapEdge b)
        {
            foreach (int id in new[] { a.fromNodeId, a.toNodeId })
            {
                if (!nodes.TryGetValue(id, out MapNode n) || n.bankPartnerId < 0) continue;
                if (n.bankPartnerId == b.fromNodeId || n.bankPartnerId == b.toNodeId) return true;
            }
            return false;
        }

        crossings.Sort((a, b) => a.at.CompareTo(b.at));
        float L = mouths.length;
        foreach (var c in crossings)
        {
            if (c.leaves) mouths.open.Add(((c.at - 1f + L) % L, (c.at + 1f) % L));
        }
        // The two banks of one route: open between them when at least one of them really leaves the map
        for (int i = 0; i < crossings.Count && crossings.Count > 1; i++)
        {
            var a = crossings[i];
            var b = crossings[(i + 1) % crossings.Count];
            float gap = (b.at - a.at + L) % L;
            if (gap <= maxGap && (a.leaves || b.leaves) && (Partners(a.edge, b.edge) || Partners(b.edge, a.edge)))
                mouths.open.Add((a.at, b.at));
        }
        return mouths;
    }

    /// <summary>Is the off-map position (x, y), next to the map edge, beyond a stretch where the route leaves the map?</summary>
    private static bool IsMouth(BorderMouths mouths, int x, int y, int sizeX, int sizeY)
    {
        // The point on the edge between the cell at the border and the position beyond it
        float px = x < 0 ? 0f : x >= sizeX ? sizeX : x + 0.5f;
        float py = y < 0 ? 0f : y >= sizeY ? sizeY : y + 0.5f;
        return mouths.Contains(PerimeterOf(new Vector2(px, py), sizeX, sizeY));
    }

    /// <summary>
    /// Joins pieces of the area that belong to one route in the graph (bank nodes in both pieces are
    /// connected by edges of this type or through a bridge) with a channel three cells wide along the
    /// shortest path through free cells. Returns true when anything was added.
    /// </summary>
    private static bool ConnectRoutePieces(bool[,] region, string type, GraphData graph, Dictionary<int, Vector2> nodeGridPositions,
        bool[,] footprint, int sizeX, int sizeY, System.Func<int, int, bool> canAdd)
    {
        const int MaxChannel = 12;
        bool changedAny = false;

        // Connections in the graph: edges of the type plus bridge edges (the prefab corners)
        DisjointSet routes = new DisjointSet();
        HashSet<string> bridgeTypes = new HashSet<string>();
        if (SettingsService.Current.intersectionNodes != null)
            foreach (var d in SettingsService.Current.intersectionNodes) bridgeTypes.Add(d.name);
        List<int> typeNodes = new List<int>();
        foreach (var e in graph.edges)
        {
            if (e == null || (e.edgeType != type && !bridgeTypes.Contains(e.edgeType))) continue;
            routes.Union(e.fromNodeId, e.toNodeId);
            if (e.edgeType == type) { typeNodes.Add(e.fromNodeId); typeNodes.Add(e.toNodeId); }
        }

        for (int attempt = 0; attempt < 8; attempt++)
        {
            // Pieces of the area; a bridge of this type joins the pieces on its sides
            int[,] piece = new int[sizeX, sizeY];
            int pieces = 0;
            for (int x = 0; x < sizeX; x++)
            {
                for (int y = 0; y < sizeY; y++)
                {
                    if (piece[x, y] != 0 || !(region[x, y] || footprint[x, y])) continue;
                    pieces++;
                    Queue<Vector2Int> q = new Queue<Vector2Int>();
                    q.Enqueue(new Vector2Int(x, y));
                    piece[x, y] = pieces;
                    while (q.Count > 0)
                    {
                        Vector2Int c = q.Dequeue();
                        foreach (var d in DirsNESW)
                        {
                            Vector2Int n = c + StepOf(d);
                            if (!OnGrid(n, sizeX, sizeY) || piece[n.x, n.y] != 0 || !(region[n.x, n.y] || footprint[n.x, n.y])) continue;
                            piece[n.x, n.y] = pieces;
                            q.Enqueue(n);
                        }
                    }
                }
            }
            if (pieces < 2) return changedAny;

            // The piece of every bank node (the node's cell or the nearest area cell next to it)
            Dictionary<int, HashSet<int>> piecesOfGroup = new Dictionary<int, HashSet<int>>();
            foreach (int id in typeNodes)
            {
                if (!nodeGridPositions.TryGetValue(id, out Vector2 p)) continue;
                int cx = Mathf.Clamp(Mathf.FloorToInt(p.x), 0, sizeX - 1);
                int cy = Mathf.Clamp(Mathf.FloorToInt(p.y), 0, sizeY - 1);
                int pc = 0;
                for (int r = 0; r <= 1 && pc == 0; r++)
                    for (int dx = -r; dx <= r && pc == 0; dx++)
                        for (int dy = -r; dy <= r && pc == 0; dy++)
                            if (OnGrid(new Vector2Int(cx + dx, cy + dy), sizeX, sizeY)) pc = piece[cx + dx, cy + dy];
                if (pc == 0) continue;
                int g = routes.Find(id);
                if (!piecesOfGroup.ContainsKey(g)) piecesOfGroup[g] = new HashSet<int>();
                piecesOfGroup[g].Add(pc);
            }

            // Pairs of pieces to join
            HashSet<long> wantJoin = new HashSet<long>();
            foreach (var set in piecesOfGroup.Values)
            {
                List<int> l = new List<int>(set);
                for (int i = 0; i < l.Count; i++)
                    for (int j = 0; j < l.Count; j++)
                        if (i != j) wantJoin.Add(((long)l[i] << 32) | (uint)l[j]);
            }
            if (wantJoin.Count == 0) return changedAny;

            // The shortest channel from any piece to a piece it has to be joined with
            int[,] dist = new int[sizeX, sizeY];
            int[,] from = new int[sizeX, sizeY];
            Vector2Int[,] prev = new Vector2Int[sizeX, sizeY];
            Queue<Vector2Int> bfs = new Queue<Vector2Int>();
            for (int x = 0; x < sizeX; x++)
                for (int y = 0; y < sizeY; y++)
                {
                    dist[x, y] = -1;
                    if (piece[x, y] != 0) { dist[x, y] = 0; from[x, y] = piece[x, y]; bfs.Enqueue(new Vector2Int(x, y)); }
                }

            bool joined = false;
            while (bfs.Count > 0 && !joined)
            {
                Vector2Int c = bfs.Dequeue();
                if (dist[c.x, c.y] >= MaxChannel) continue;
                foreach (var d in DirsNESW)
                {
                    Vector2Int n = c + StepOf(d);
                    if (!OnGrid(n, sizeX, sizeY)) continue;

                    // Two waves meet, coming from pieces that belong together
                    if (dist[n.x, n.y] >= 0 && from[n.x, n.y] != from[c.x, c.y] &&
                        wantJoin.Contains(((long)from[c.x, c.y] << 32) | (uint)from[n.x, n.y]))
                    {
                        foreach (var end in new[] { c, n })
                        {
                            Vector2Int w = end;
                            while (dist[w.x, w.y] > 0)
                            {
                                for (int dx = -1; dx <= 1; dx++)
                                    for (int dy = -1; dy <= 1; dy++)
                                        if (canAdd(w.x + dx, w.y + dy)) region[w.x + dx, w.y + dy] = true;
                                w = prev[w.x, w.y];
                            }
                        }
                        joined = true;
                        break;
                    }

                    if (dist[n.x, n.y] >= 0 || !canAdd(n.x, n.y)) continue;
                    dist[n.x, n.y] = dist[c.x, c.y] + 1;
                    from[n.x, n.y] = from[c.x, c.y];
                    prev[n.x, n.y] = c;
                    bfs.Enqueue(n);
                }
            }

            if (!joined) return changedAny;
            changedAny = true;
        }
        return changedAny;
    }

    private static bool IsSplittingType(string typeName)
    {
        if (SettingsService.Current == null || SettingsService.Current.edgeTypes == null) return false;
        foreach (var def in SettingsService.Current.edgeTypes)
        {
            if (def.name == typeName) return def.splitting;
        }
        return false;
    }

    private static Vector2Int Diag(int a, int b) => StepOf(DirsNESW[a]) + StepOf(DirsNESW[b]);

    /// <summary>
    /// The shape of an area cell from its neighbours. Returns false for the interior (a fill tile).
    /// The direction is chosen so the water is on the left of the heading:
    /// straight - a line along the bank; outer corner - a left turn (water inside the turn);
    /// inner corner - a right turn (land inside the turn).
    /// </summary>
    private static bool TryBankShape(int x, int y, System.Func<int, int, bool> inside, out Dir enter, out Dir exit)
    {
        enter = Dir.None;
        exit = Dir.None;

        bool Out(int d) { Vector2Int s = StepOf(DirsNESW[d]); return !inside(x + s.x, y + s.y); }

        List<int> out4 = new List<int>();
        for (int d = 0; d < 4; d++) if (Out(d)) out4.Add(d);

        if (out4.Count == 1)
        {
            int a = out4[0];
            int heading = (a + 3) % 4;
            enter = DirsNESW[(heading + 2) % 4];
            exit = DirsNESW[heading];
            return true;
        }

        if (out4.Count == 2 && (out4[1] - out4[0]) % 2 == 1)
        {
            // a and b = a + 1 (clockwise)
            int a = (out4[0] == 0 && out4[1] == 3) ? 3 : out4[0];
            enter = DirsNESW[(a + 2) % 4];
            exit = DirsNESW[(a + 3) % 4];
            return true;
        }

        if (out4.Count == 0)
        {
            for (int a = 0; a < 4; a++)
            {
                int b = (a + 1) % 4;
                Vector2Int dg = Diag(a, b);
                if (inside(x + dg.x, y + dg.y)) continue;
                enter = DirsNESW[b];
                exit = DirsNESW[a];
                return true;
            }
        }

        return false;
    }

    /// <summary>Small pockets of ground closed in entirely by the area are holes in the bed.</summary>
    private static void FillRegionHoles(bool[,] region, CellData[,] grid, int sizeX, int sizeY, System.Func<int, int, bool> canAdd)
    {
        const int MaxHole = 12;
        bool[,] seen = new bool[sizeX, sizeY];
        Vector2Int[] steps = { new Vector2Int(1, 0), new Vector2Int(-1, 0), new Vector2Int(0, 1), new Vector2Int(0, -1) };

        for (int x = 0; x < sizeX; x++)
        {
            for (int y = 0; y < sizeY; y++)
            {
                if (seen[x, y] || region[x, y] || grid[x, y].inBridgeFootprint) continue;

                List<Vector2Int> pocket = new List<Vector2Int>();
                Queue<Vector2Int> queue = new Queue<Vector2Int>();
                queue.Enqueue(new Vector2Int(x, y));
                seen[x, y] = true;
                bool open = false;

                while (queue.Count > 0)
                {
                    Vector2Int c = queue.Dequeue();
                    pocket.Add(c);
                    foreach (var s in steps)
                    {
                        int nx = c.x + s.x, ny = c.y + s.y;
                        if (nx < 0 || ny < 0 || nx >= sizeX || ny >= sizeY) { open = true; continue; }
                        if (region[nx, ny]) continue;
                        if (grid[nx, ny].inBridgeFootprint) { open = true; continue; }
                        if (!seen[nx, ny]) { seen[nx, ny] = true; queue.Enqueue(new Vector2Int(nx, ny)); }
                    }
                }

                if (open || pocket.Count > MaxHole) continue;
                foreach (var c in pocket) if (canAdd(c.x, c.y)) region[c.x, c.y] = true;
            }
        }
    }

    /// <summary>
    /// Brings the area into a form that bank tiles can draw: every cell is interior, a straight bank
    /// or a corner, and there is bed between the banks.
    /// First cells are only added (narrowings, notches, missing corners), then only what still cannot
    /// be drawn is removed. Keeping the phases apart guarantees an end - adding and removing in turn
    /// could loop and leave cells without a shape.
    /// Cells forced by bridges are never removed.
    /// </summary>
    private static void TidyRegion(bool[,] region, bool[,] keep, int sizeX, int sizeY,
        System.Func<int, int, bool> inside, System.Func<int, int, bool> canAdd, CellData[,] grid)
    {
        const int MaxAddPasses = 40;

        // 1. Adding
        for (int pass = 0; pass < MaxAddPasses; pass++)
        {
            bool changed = false;

            for (int x = 0; x < sizeX; x++)
            {
                for (int y = 0; y < sizeY; y++)
                {
                    Vector2Int here = new Vector2Int(x, y);

                    if (!region[x, y])
                    {
                        // A notch or a gap one cell wide
                        if (!canAdd(x, y)) continue;
                        int n = 0;
                        bool[] inDir = new bool[4];
                        for (int d = 0; d < 4; d++)
                        {
                            Vector2Int s = here + StepOf(DirsNESW[d]);
                            inDir[d] = OnGrid(s, sizeX, sizeY) && inside(s.x, s.y);
                            if (inDir[d]) n++;
                        }
                        if (n >= 3 || (inDir[0] && inDir[2]) || (inDir[1] && inDir[3]))
                        {
                            region[x, y] = true;
                            changed = true;
                        }
                        continue;
                    }

                    foreach (var c in CellsNeededForShape(here, inside, true))
                    {
                        if (inside(c.x, c.y) || !canAdd(c.x, c.y)) continue;
                        region[c.x, c.y] = true;
                        changed = true;
                    }
                }
            }

            if (!changed) break;
        }

        // 2. Removing cells without a shape. The shape alone is enough here (no bed required between
        // the banks) - otherwise a narrow stretch that could not be widened would vanish entirely.
        bool removed = true;
        while (removed)
        {
            removed = false;
            for (int x = 0; x < sizeX; x++)
            {
                for (int y = 0; y < sizeY; y++)
                {
                    if (!region[x, y] || keep[x, y]) continue;
                    Vector2Int here = new Vector2Int(x, y);

                    bool ok = true;
                    foreach (var c in CellsNeededForShape(here, inside, false))
                    {
                        if (!inside(c.x, c.y)) { ok = false; break; }
                    }
                    if (ok) continue;

                    region[x, y] = false;
                    removed = true;
                }
            }
        }
    }

    /// <summary>
    /// The cells that must belong to the area for cell <paramref name="here"/> to have the shape of a
    /// bank tile. For a spur (three sides outside) it returns its neighbours outside the area, which
    /// always ends with the spur being removed.
    /// </summary>
    private static List<Vector2Int> CellsNeededForShape(Vector2Int here, System.Func<int, int, bool> inside, bool withBed)
    {
        List<Vector2Int> need = new List<Vector2Int>();
        List<int> out4 = new List<int>();
        for (int d = 0; d < 4; d++)
        {
            Vector2Int s = here + StepOf(DirsNESW[d]);
            if (!inside(s.x, s.y)) out4.Add(d);
        }

        if (out4.Count >= 3)
        {
            // A spur - adding cells will not fix it
            if (!withBed) foreach (int d in out4) need.Add(here + StepOf(DirsNESW[d]));
        }
        else if (out4.Count == 2 && (out4[1] - out4[0]) == 2)
        {
            foreach (int d in out4) need.Add(here + StepOf(DirsNESW[d]));
        }
        else if (out4.Count == 2)
        {
            need.Add(here - StepOf(DirsNESW[out4[0]]) - StepOf(DirsNESW[out4[1]]));
        }
        else if (out4.Count == 1)
        {
            int a = out4[0];
            Vector2Int back = here - StepOf(DirsNESW[a]);
            need.Add(back + StepOf(DirsNESW[(a + 1) % 4]));
            need.Add(back + StepOf(DirsNESW[(a + 3) % 4]));
            // Bank | bed | bank: behind the cell behind the bank there must be bed as well
            if (withBed) need.Add(back - StepOf(DirsNESW[a]));
        }
        else
        {
            List<Vector2Int> outDiag = new List<Vector2Int>();
            for (int a = 0; a < 4; a++)
            {
                Vector2Int dg = here + Diag(a, (a + 1) % 4);
                if (!inside(dg.x, dg.y)) outDiag.Add(dg);
            }
            if (outDiag.Count >= 2) need.AddRange(outDiag);
        }
        return need;
    }

    /// <summary>The area plus the cells (meeting the condition) touching it, diagonally too.</summary>
    private static bool[,] Dilate(bool[,] src, int sizeX, int sizeY, System.Func<int, int, bool> allowed)
    {
        bool[,] result = new bool[sizeX, sizeY];
        for (int x = 0; x < sizeX; x++)
        {
            for (int y = 0; y < sizeY; y++)
            {
                if (src[x, y]) { result[x, y] = true; continue; }
                if (!allowed(x, y)) continue;

                for (int dx = -1; dx <= 1 && !result[x, y]; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                        if (OnGrid(new Vector2Int(x + dx, y + dy), sizeX, sizeY) && src[x + dx, y + dy]) { result[x, y] = true; break; }
            }
        }
        return result;
    }

    /// <summary>Keeps the cells whose whole 3x3 neighbourhood is inside (forced cells always stay).</summary>
    private static void Erode(bool[,] region, bool[,] keep, int sizeX, int sizeY, System.Func<int, int, bool> inside)
    {
        bool[,] result = new bool[sizeX, sizeY];
        for (int x = 0; x < sizeX; x++)
        {
            for (int y = 0; y < sizeY; y++)
            {
                if (!region[x, y]) continue;
                bool all = true;
                for (int dx = -1; dx <= 1 && all; dx++)
                    for (int dy = -1; dy <= 1 && all; dy++)
                        if (!inside(x + dx, y + dy)) all = false;
                result[x, y] = all || keep[x, y];
            }
        }
        for (int x = 0; x < sizeX; x++)
            for (int y = 0; y < sizeY; y++)
                region[x, y] = result[x, y];
    }

    private static bool OnGrid(Vector2Int c, int sizeX, int sizeY) => c.x >= 0 && c.y >= 0 && c.x < sizeX && c.y < sizeY;

    private static void MarkBridgeFootprints(CellData[,] grid, int sizeX, int sizeY)
    {
        int half = GraphRules.BridgeFootprintHalf;

        for (int x = 0; x < sizeX; x++)
        {
            for (int y = 0; y < sizeY; y++)
            {
                if (!grid[x, y].isBridge) continue;

                for (int dx = -half; dx <= half; dx++)
                {
                    for (int dy = -half; dy <= half; dy++)
                    {
                        int nx = x + dx;
                        int ny = y + dy;
                        if (nx < 0 || ny < 0 || nx >= sizeX || ny >= sizeY) continue;
                        grid[nx, ny].inBridgeFootprint = true;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Bridge prefab rotation before offsets: 0° when the crossing's edgeType1 runs north-south,
    /// 90° when it runs east-west. EdgeSplitting stores the direction on the bridge node.
    /// </summary>
    private static float BridgeBaseAngle(CellData cell, CrossingTileSet crossingSet)
    {
        MapNode bridgeNode = cell.nodes.Find(n => GraphRules.IsBridgeNode(n));
        if (bridgeNode != null && crossingSet != null && !string.IsNullOrEmpty(bridgeNode.bridgeHorizontalType))
        {
            return (crossingSet.edgeType1 == bridgeNode.bridgeHorizontalType) ? 90f : 0f;
        }

        // Fallback for bridges without an author node: orient by the first mask in the cell
        Dir mask = Dir.None;
        foreach (var k in cell.masks.Keys) { mask = cell.masks[k]; break; }
        return (mask.HasFlag(Dir.East) || mask.HasFlag(Dir.West)) ? 90f : 0f;
    }

    /// <summary>
    /// Whether the builder can draw this asset: a prefab, a sprite, a Tile from a Tile Palette or,
    /// in the editor, a texture imported as a single sprite.
    /// </summary>
    public static bool CanSpawn(UnityEngine.Object asset)
    {
        return asset is GameObject || SpriteOf(asset, out _) != null;
    }

    /// <summary>
    /// The sprite to draw for an asset that is not a prefab, or null when there is none.
    /// Tiles are read through their "sprite" and "color" properties (or a rule tile's default
    /// sprite), so the package does not depend on the Tilemap module.
    /// </summary>
    private static Sprite SpriteOf(UnityEngine.Object asset, out Color color)
    {
        color = Color.white;
        if (asset == null) return null;
        if (asset is Sprite sprite) return sprite;

        if (asset is ScriptableObject)
        {
            const BindingFlags Flags = BindingFlags.Public | BindingFlags.Instance;
            System.Type type = asset.GetType();

            PropertyInfo spriteProperty = type.GetProperty("sprite", Flags);
            if (spriteProperty != null && spriteProperty.PropertyType == typeof(Sprite) && spriteProperty.CanRead)
            {
                PropertyInfo colorProperty = type.GetProperty("color", Flags);
                if (colorProperty != null && colorProperty.PropertyType == typeof(Color) && colorProperty.CanRead)
                    color = (Color)colorProperty.GetValue(asset);
                return spriteProperty.GetValue(asset) as Sprite;
            }

            FieldInfo defaultSprite = type.GetField("m_DefaultSprite", Flags);
            if (defaultSprite != null && defaultSprite.FieldType == typeof(Sprite))
                return defaultSprite.GetValue(asset) as Sprite;
        }

#if UNITY_EDITOR
        // A texture dragged in whole: fine when it holds exactly one sprite, but a sprite sheet
        // has many and there is no telling which one was meant
        if (asset is Texture2D texture)
        {
            Sprite only = null;
            int count = 0;
            foreach (var sub in UnityEditor.AssetDatabase.LoadAllAssetRepresentationsAtPath(UnityEditor.AssetDatabase.GetAssetPath(texture)))
            {
                if (sub is Sprite s) { only = s; count++; }
            }
            if (count == 1) return only;
        }
#endif
        return null;
    }

    // Assets the current build could not draw, reported once at the end of Generate
    private static readonly HashSet<UnityEngine.Object> unspawnable = new HashSet<UnityEngine.Object>();

    private static void ReportUnspawnable()
    {
        if (unspawnable.Count == 0) return;

        List<string> names = new List<string>();
        foreach (var asset in unspawnable)
        {
            if (asset == null) continue;
            string kind = asset is Texture2D ? "a texture with several sprites (a sprite sheet)" : $"a {asset.GetType().Name}";
            names.Add($"\"{asset.name}\" ({kind})");
        }
        unspawnable.Clear();

        PcgLog.Warning(PcgLog.TileBuilder,
            $"Nothing was drawn for {string.Join(", ", names)}. Use a Sprite, a Tile or a prefab: " +
            "for a sprite sheet, expand the texture in the Project window and drag in one of its sprites.");
    }

    internal static GameObject SpawnAsset(UnityEngine.Object asset, Vector3 position, float angleY, string name = null, int sortingOrder = 0)
    {
        if (asset is GameObject prefab)
        {
            return UnityEngine.Object.Instantiate(prefab, position, Quaternion.Euler(90f, angleY, 0f));
        }

        Sprite sprite = SpriteOf(asset, out Color color);
        if (sprite == null)
        {
            if (asset != null) unspawnable.Add(asset);
            return null;
        }

        GameObject spriteObj = new GameObject(name ?? $"Tile_{sprite.name}");
        spriteObj.transform.position = position;

        // Rotation:
        // 1. Lay the sprite flat on the ground: Quaternion.Euler(90f, 0f, 0f)
        // 2. Turn it around the world's vertical Y axis: Quaternion.Euler(0f, angleY, 0f)
        Quaternion flatOnGround = Quaternion.Euler(90f, 0f, 0f);
        Quaternion worldRotation = Quaternion.Euler(0f, angleY, 0f);
        spriteObj.transform.rotation = worldRotation * flatOnGround;

        var sr = spriteObj.AddComponent<SpriteRenderer>();
        sr.sprite = sprite;
        sr.color = color;
        sr.sortingOrder = sortingOrder;
        return spriteObj;
    }
}