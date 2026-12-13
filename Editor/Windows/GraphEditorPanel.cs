using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

public class GraphEditorPanel : GraphPanelBase
{
    private enum EditorMode { Hand, Brush, Eraser }

    private DropdownField typeDropdown;

    // --- GRID & ZOOM FIELDS ---
    private IntegerField gridXField;
    private IntegerField gridYField;
    private Label gridWarningLabel;
    private const int MaxGridSize = 1000;

    private MapNode selectedNode = null;
    private MapNode linkingSourceNode = null;
    // A spawn / exit marker not attached to a node, being dragged with the Hand tool
    private GraphMarker draggedMarker = null;

    private bool isDraggingNode = false;
    private bool hasDragged = false;
    private bool isSelectedNodeNew = false;
    private bool asymmetricDragWarned = false;

    // --- TOOL MODES ---
    private EditorMode currentMode = EditorMode.Hand;
    private Button handBtn;
    private Button brushBtn;
    private Button eraserBtn;

    public override string Title => "Graph Editor";

    // Types may have been added or renamed in the Settings tab since the dropdown was built
    protected override void Shown()
    {
        if (typeDropdown == null) return;

        var allowedTypes = new List<string>();
        foreach (var def in SettingsService.Current.edgeTypes)
            allowedTypes.Add(def.name);

        typeDropdown.choices = allowedTypes;
        if (!allowedTypes.Contains(typeDropdown.value) && allowedTypes.Count > 0)
            typeDropdown.value = allowedTypes[0];
    }


    protected override void CreateTopPanel()
    {
        var topPanel = PcgStyles.Bar(PcgStyles.PanelBg, 10, 8);

        // EXTRA TOOLS - BRUSH / HAND

        handBtn = new Button(() => SetMode(EditorMode.Hand));
        EditorIcons.Apply(handBtn, EditorIcons.Hand, "Hand", "Hand (pan / move nodes)");
        handBtn.style.width = 60;
        topPanel.Add(handBtn);

        brushBtn = new Button(() => SetMode(EditorMode.Brush));
        EditorIcons.Apply(brushBtn, EditorIcons.Brush, "Brush", "Brush (add nodes and edges)");
        brushBtn.style.width = 60;
        brushBtn.style.marginLeft = 5;
        topPanel.Add(brushBtn);

        eraserBtn = new Button(() => SetMode(EditorMode.Eraser));
        EditorIcons.Apply(eraserBtn, EditorIcons.Eraser, "Erase", "Eraser (delete nodes and edges)");
        eraserBtn.style.width = 60;
        eraserBtn.style.marginLeft = 5;
        topPanel.Add(eraserBtn);

        var toolSpacer = new VisualElement();
        toolSpacer.style.width = 15;
        topPanel.Add(toolSpacer);

        // TYPE

        var typeLabel = new Label("Type: ");
        typeLabel.style.color = new StyleColor(Color.lightGray);
        topPanel.Add(typeLabel);

        var allowedTypes = new List<string>();
        foreach (var def in SettingsService.Current.edgeTypes)
            allowedTypes.Add(def.name);

        typeDropdown = new DropdownField(allowedTypes, 0);
        typeDropdown.style.width = 90;
        typeDropdown.RegisterValueChangedCallback(evt =>
        {
            if (graphData != null)
            {
                graphData.defaultTypeName = evt.newValue;
            }
        });
        topPanel.Add(typeDropdown);

        var spacer1 = new VisualElement();
        spacer1.style.width = 20;
        topPanel.Add(spacer1);

        // GRID

        var gridLabel = new Label("Grid Area: ");
        gridLabel.style.color = new StyleColor(Color.lightGray);
        topPanel.Add(gridLabel);

        gridXField = new IntegerField { value = graphData.gridSizeX };
        gridXField.style.width = 40;
        gridXField.RegisterValueChangedCallback(evt =>
        {
            if (graphData != null)
            {
                int newGridX = Mathf.Clamp(evt.newValue, 1, MaxGridSize);
                if (evt.newValue != newGridX)
                {
                    gridXField.SetValueWithoutNotify(newGridX);
                }
                graphData.gridSizeX = newGridX;
                UpdateGridWarning();
            }
            canvas.MarkDirtyRepaint();
        });
        topPanel.Add(gridXField);

        var crossLabel = new Label(" x ");
        crossLabel.style.color = new StyleColor(Color.lightGray);
        topPanel.Add(crossLabel);

        gridYField = new IntegerField { value = graphData.gridSizeY };
        gridYField.style.width = 40;
        gridYField.RegisterValueChangedCallback(evt =>
        {
            if (graphData != null)
            {
                int newGridY = Mathf.Clamp(evt.newValue, 1, MaxGridSize);
                if (evt.newValue != newGridY)
                {
                    gridYField.SetValueWithoutNotify(newGridY);
                }
                graphData.gridSizeY = newGridY;
                UpdateGridWarning();
            }
            canvas.MarkDirtyRepaint();
        });
        topPanel.Add(gridYField);

        gridWarningLabel = new Label("Recommended minimal size is 30x30");
        gridWarningLabel.style.color = new StyleColor(PcgStyles.Warning);
        gridWarningLabel.style.marginLeft = 10;
        gridWarningLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
        topPanel.Add(gridWarningLabel);
        UpdateGridWarning();

        var spacerEnd = new VisualElement();
        spacerEnd.style.flexGrow = 1;
        topPanel.Add(spacerEnd);

        // SAVE / LOAD

        var saveBtn = new Button(SaveGraphToFile) { text = "Save Graph" };
        saveBtn.style.width = 90;
        PcgStyles.ColorButton(saveBtn, PcgStyles.SaveButton);
        topPanel.Add(saveBtn);

        var loadBtn = new Button(LoadGraphFromFile) { text = "Load Graph" };
        loadBtn.style.width = 90;
        loadBtn.style.marginLeft = 5;
        PcgStyles.ColorButton(loadBtn, PcgStyles.LoadButton);
        topPanel.Add(loadBtn);

        Root.Add(topPanel);

        // DEFAULT TOOL TYPE
        SetMode(EditorMode.Hand);
    }

    private void SetMode(EditorMode mode)
    {
        currentMode = mode;

        handBtn.style.backgroundColor = new StyleColor(mode == EditorMode.Hand ? PcgStyles.ToolActive : PcgStyles.ToolInactive);
        brushBtn.style.backgroundColor = new StyleColor(mode == EditorMode.Brush ? PcgStyles.ToolActive : PcgStyles.ToolInactive);
        eraserBtn.style.backgroundColor = new StyleColor(mode == EditorMode.Eraser ? PcgStyles.ToolActive : PcgStyles.ToolInactive);

        linkingSourceNode = null;
        selectedNode = null;
        if (canvas != null) canvas.MarkDirtyRepaint();
    }

    private void RefreshUIState()
    {
        if (graphData == null || gridXField == null || gridYField == null) return;

        bool hasNodes = graphData.nodes.Count > 0;
        gridXField.SetEnabled(!hasNodes);
        gridYField.SetEnabled(!hasNodes);
        UpdateGridWarning();
    }

    private void UpdateGridWarning()
    {
        if (gridWarningLabel == null || graphData == null) return;

        bool isUnderMin = (graphData.gridSizeX < 30 || graphData.gridSizeY < 30);
        gridWarningLabel.style.display = isUnderMin ? DisplayStyle.Flex : DisplayStyle.None;
    }

    private Vector2 ClampToGrid(Vector2 worldPos)
    {
        if (graphData == null) return worldPos;
        float maxX = graphData.gridSizeX * CellSize;
        float maxY = graphData.gridSizeY * CellSize;
        return new Vector2(Mathf.Clamp(worldPos.x, 0, maxX), Mathf.Clamp(worldPos.y, 0, maxY));
    }

    protected override void DrawGraph(MeshGenerationContext mgc)
    {
        base.DrawGraph(mgc);

        var painter = mgc.painter2D;

        // 2. Draw the active dragging line (Editor only feature)
        if (linkingSourceNode != null)
        {
            painter.strokeColor = GetColorForType(linkingSourceNode.typeName);
            painter.strokeColor = new Color(painter.strokeColor.r, painter.strokeColor.g, painter.strokeColor.b, 0.6f);
            painter.lineWidth = 2f;

            painter.BeginPath();
            painter.MoveTo(WorldToScreen(linkingSourceNode.position));
            painter.LineTo(currentMousePosition);
            painter.Stroke();
        }

        // 3. Highlight selected or linking nodes (Editor only feature)
        foreach (var node in graphData.nodes)
        {
            if (node == selectedNode || node == linkingSourceNode)
            {
                // We don't fill the circle again, we just draw a white outline over the existing node
                painter.strokeColor = Color.white;
                painter.lineWidth = 2f;

                painter.BeginPath();
                painter.Arc(WorldToScreen(node.position), node.isTempNode ? 5f : 7f, 0f, 360f);
                painter.Stroke();
            }
        }
    }


    protected override void OnMouseDown(MouseDownEvent evt)
    {
        asymmetricDragWarned = false;
        Vector2 worldPos = ScreenToWorld(evt.localMousePosition);
        MapNode targetNode = graphData.nodes.Find(n => Vector2.Distance(WorldToScreen(n.position), evt.localMousePosition) < 14f);

        if (targetNode != null && targetNode.isTempNode && (evt.button == 0 || evt.button == 1))
        {
            hasDragged = false;
            lastMousePosition = evt.localMousePosition;
            evt.StopPropagation();
            return;
        }

        if (evt.button == 0 && currentMode == EditorMode.Eraser)
        {
            if (targetNode != null && !targetNode.isTempNode)
            {
                DeleteNode(targetNode);
            }
            else if (targetNode == null && MarkerAt(evt.localMousePosition) is GraphMarker marker)
            {
                graphData.RemoveMarker(marker.role);
                canvas.MarkDirtyRepaint();
            }
            evt.StopPropagation();
            return;
        }

        if (evt.button == 0)
        {
            if (currentMode == EditorMode.Brush)
            {
                if (linkingSourceNode != null)
                {
                    // While drawing line
                    if (targetNode != null && targetNode != linkingSourceNode && !targetNode.isTempNode && CanConnectNodes(linkingSourceNode, targetNode))
                    {
                        if (BlockAsymmetricEdge(linkingSourceNode, targetNode.position, targetNode.id))
                        {
                            evt.StopPropagation();
                            return;
                        }

                        CreateEdge(linkingSourceNode, targetNode);
                        linkingSourceNode = null;

                        selectedNode = targetNode;
                        isDraggingNode = true;
                        hasDragged = false;
                        lastMousePosition = evt.localMousePosition;
                    }
                    else if (targetNode == null)
                    {
                        // Checked before the node exists, so a refused edge leaves no stray node
                        if (BlockAsymmetricEdge(linkingSourceNode, ClampToGrid(worldPos), -1))
                        {
                            evt.StopPropagation();
                            return;
                        }

                        // If clicked on empty space while drawing, place edge
                        MapNode newNode = CreateNewNode(worldPos);
                        CreateEdge(linkingSourceNode, newNode);

                        linkingSourceNode = null;
                        selectedNode = newNode;
                        isDraggingNode = true;
                        hasDragged = false;
                        isSelectedNodeNew = true;
                        lastMousePosition = evt.localMousePosition;
                    }
                    else
                    {
                        linkingSourceNode = null;
                    }
                }
                else
                {
                    if (targetNode != null && !targetNode.isTempNode)
                    {
                        selectedNode = targetNode;
                        isDraggingNode = true;
                        hasDragged = false;
                        isSelectedNodeNew = false;
                        lastMousePosition = evt.localMousePosition;
                    }
                    else if (targetNode == null)
                    {
                        MapNode newNode = CreateNewNode(worldPos);

                        selectedNode = newNode;
                        isDraggingNode = true;
                        hasDragged = false;
                        isSelectedNodeNew = true;
                        lastMousePosition = evt.localMousePosition;
                    }
                }
                canvas.MarkDirtyRepaint();
                evt.StopPropagation();
            }
            else if (currentMode == EditorMode.Hand)
            {
                hasDragged = false;
                lastMousePosition = evt.localMousePosition;

                GraphMarker freeMarker = (targetNode == null) ? MarkerAt(evt.localMousePosition) : null;
                if (targetNode != null)
                {
                    selectedNode = targetNode;
                    if (!targetNode.isTempNode) isDraggingNode = true;
                }
                else if (freeMarker != null && freeMarker.nodeId < 0)
                {
                    draggedMarker = freeMarker;
                }
                else
                {
                    if (selectedNode != null && !selectedNode.isTempNode) isDraggingNode = true;
                    else isPanning = true;
                }

                canvas.MarkDirtyRepaint();
                evt.StopPropagation();
            }
        }
    }

    protected override void OnMouseUp(MouseUpEvent evt)
    {
        if (evt.button == 0)
        {
            MapNode targetNode = graphData.nodes.Find(n => Vector2.Distance(WorldToScreen(n.position), evt.localMousePosition) < 14f);

            if (targetNode != null && targetNode.isTempNode)
            {
                selectedNode = null;
                isDraggingNode = false;
                hasDragged = false;
                canvas.MarkDirtyRepaint();
                return;
            }

            if (currentMode == EditorMode.Hand)
            {
                selectedNode = null;
                draggedMarker = null;
                isDraggingNode = false;
                isPanning = false;
                hasDragged = false;
                canvas.MarkDirtyRepaint();
            }
            else if (currentMode == EditorMode.Brush)
            {
                if (selectedNode != null && linkingSourceNode == null)
                {
                    if (!hasDragged || targetNode == selectedNode || isSelectedNodeNew)
                    {
                        linkingSourceNode = selectedNode;
                    }
                }

                selectedNode = null;
                isDraggingNode = false;
                hasDragged = false;
                isSelectedNodeNew = false;
                canvas.MarkDirtyRepaint();
            }
        }
        else if (evt.button == 1)
        {
            if (linkingSourceNode != null)
            {
                linkingSourceNode = null;
                canvas.MarkDirtyRepaint();
                return;
            }

            Vector2 worldPos = ScreenToWorld(evt.localMousePosition);
            MapNode targetNode = graphData.nodes.Find(n => Vector2.Distance(WorldToScreen(n.position), evt.localMousePosition) < 14f);

            if (targetNode != null)
            {
                if (targetNode.isTempNode)
                {
                    if (!hasDragged)
                    {
                        ShowIntersectionMenu(targetNode);
                    }
                    evt.StopPropagation();
                }
                else
                {
                    selectedNode = targetNode;

                    var menu = new GenericMenu();
                    menu.AddItem(new GUIContent("Delete Node"), false, () => { DeleteNode(targetNode); });
                    menu.AddSeparator("");
                    AddMarkerItems(menu, targetNode.position, targetNode.id);
                    menu.ShowAsContext();
                    evt.StopPropagation();
                }
            }
            else
            {
                // Empty canvas or a marker that is not on a node
                var menu = new GenericMenu();
                AddMarkerItems(menu, ClampToGrid(worldPos), -1);
                menu.ShowAsContext();
                evt.StopPropagation();
            }
        }
    }

    protected override void OnMouseMove(MouseMoveEvent evt)
    {
        currentMousePosition = evt.localMousePosition;

        if (evt.pressedButtons != 1)
        {
            if (isDraggingNode && currentMode == EditorMode.Brush && selectedNode != null && linkingSourceNode == null)
            {
                linkingSourceNode = selectedNode;
                selectedNode = null;
                hasDragged = false;
                isSelectedNodeNew = false;
                canvas.MarkDirtyRepaint();
            }
            isDraggingNode = false;
            isPanning = false;
            draggedMarker = null;
        }
        else if (currentMode == EditorMode.Hand || currentMode == EditorMode.Brush)
        {
            Vector2 deltaScreen = evt.localMousePosition - lastMousePosition;

            if (deltaScreen.sqrMagnitude > 0.1f)
            {
                hasDragged = true;
            }

            if (draggedMarker != null && currentMode == EditorMode.Hand)
            {
                draggedMarker.position = ClampToGrid(draggedMarker.position + deltaScreen / zoom);
                lastMousePosition = evt.localMousePosition;
                canvas.MarkDirtyRepaint();
            }
            else if (isDraggingNode && selectedNode != null)
            {
                Vector2 deltaWorld = deltaScreen / zoom;
                Vector2 candidate = ClampToGrid(selectedNode.position + deltaWorld);

                // Refused moves are not applied and the mouse delta keeps accumulating, so the
                // node catches up with the cursor as soon as it reaches a valid spot again
                if (MoveCrossesAsymmetric(selectedNode, candidate, out string blockedReason))
                {
                    if (!asymmetricDragWarned)
                    {
                        asymmetricDragWarned = true;
                        PcgLog.Error(Title, blockedReason);
                    }
                    Notify("Asymmetric types cannot have intersections");
                }
                else
                {
                    selectedNode.position = candidate;
                    lastMousePosition = evt.localMousePosition;

                    UpdateIntersections();
                    canvas.MarkDirtyRepaint();
                }
            }
            else if (isPanning && currentMode == EditorMode.Hand)
            {
                panOffset += deltaScreen;
                lastMousePosition = evt.localMousePosition;
                canvas.MarkDirtyRepaint();
            }
        }

        if (linkingSourceNode != null)
        {
            canvas.MarkDirtyRepaint();
        }
    }

    //  HELPER METHODS FOR NODE/EDGE CREATION

    private MapNode CreateNewNode(Vector2 worldPos)
    {
        MapNode newNode = new MapNode
        {
            id = graphData.GetNextAvailableId(),
            position = ClampToGrid(worldPos),
            typeName = graphData.defaultTypeName
        };
        graphData.nodes.Add(newNode);
        RefreshUIState();
        UpdateIntersections();
        return newNode;
    }

    private void CreateEdge(MapNode from, MapNode to)
    {
        string edgeVisualType = from.typeName;

        bool connectionExists = false;
        foreach (var edge in graphData.edges)
        {
            if ((edge.fromNodeId == from.id && edge.toNodeId == to.id) ||
                (edge.fromNodeId == to.id && edge.toNodeId == from.id))
            {
                connectionExists = true;
                break;
            }
        }

        if (!connectionExists)
        {
            graphData.edges.Add(new MapEdge
            {
                fromNodeId = from.id,
                toNodeId = to.id,
                edgeType = edgeVisualType
            });
            UpdateIntersections();
        }
    }

    // INTERSECTION & MANAGEMENT LOGIC

    private void UpdateIntersections()
    {
        if (graphData == null) return;

        HashSet<MapNode> validTempNodes = new HashSet<MapNode>();
        Dictionary<int, MapNode> nodeById = graphData.NodesById();
        List<MapNode> tempNodes = graphData.nodes.FindAll(n => n.isTempNode);

        for (int i = 0; i < graphData.edges.Count; i++)
        {
            for (int j = i + 1; j < graphData.edges.Count; j++)
            {
                MapEdge e1 = graphData.edges[i];
                MapEdge e2 = graphData.edges[j];

                if (e1.fromNodeId == e2.fromNodeId || e1.fromNodeId == e2.toNodeId ||
                    e1.toNodeId == e2.fromNodeId || e1.toNodeId == e2.toNodeId)
                    continue;

                if (!nodeById.TryGetValue(e1.fromNodeId, out MapNode e1From) || !nodeById.TryGetValue(e1.toNodeId, out MapNode e1To) ||
                    !nodeById.TryGetValue(e2.fromNodeId, out MapNode e2From) || !nodeById.TryGetValue(e2.toNodeId, out MapNode e2To)) continue;

                if (GeometryUtil.SegmentIntersection(e1From.position, e1To.position, e2From.position, e2To.position, 0f, out Vector2 intersectPoint))
                {
                    MapNode tNode = tempNodes.Find(n => IsSameEdgePair(n, e1, e2));

                    if (tNode != null)
                    {
                        tNode.position = intersectPoint;
                        ApplyCrossingType(tNode);
                        validTempNodes.Add(tNode);
                    }
                    else
                    {
                        MapNode newTempNode = new MapNode
                        {
                            id = graphData.GetNextAvailableId(),
                            position = intersectPoint,
                            typeName = GraphRules.TempTypeName,
                            isTempNode = true,
                            edge1From = e1.fromNodeId,
                            edge1To = e1.toNodeId,
                            edge2From = e2.fromNodeId,
                            edge2To = e2.toNodeId,
                            priorityTypeName = e1.edgeType
                        };
                        ApplyCrossingType(newTempNode);
                        graphData.nodes.Add(newTempNode);
                        tempNodes.Add(newTempNode);
                        validTempNodes.Add(newTempNode);
                    }
                }
            }
        }

        graphData.nodes.RemoveAll(n => n.isTempNode && !validTempNodes.Contains(n));
    }

    /// <summary>
    /// Crossings are always built from the user's 3x3 intersection prefabs: a crossing gets the
    /// intersection node defined for its two edge types, keeping the user's pick when several
    /// match. Only a pair with no intersection node at all (e.g. path x path) stays a plain
    /// junction ("Temp"), which the simulation resolves to the first edge's type.
    /// </summary>
    private void ApplyCrossingType(MapNode tempNode)
    {
        if (tempNode == null || !tempNode.isTempNode) return;

        string type1 = GetEdgeType(tempNode.edge1From, tempNode.edge1To);
        string type2 = GetEdgeType(tempNode.edge2From, tempNode.edge2To);

        var matching = SettingsService.Current.intersectionNodes.FindAll(d => d.MatchesCrossing(type1, type2));
        if (matching.Count == 0)
        {
            tempNode.typeName = GraphRules.TempTypeName;
            return;
        }

        if (!matching.Exists(d => d.name == tempNode.typeName))
            tempNode.typeName = matching[0].name;
    }

    private void ShowIntersectionMenu(MapNode targetNode)
    {
        if (targetNode == null || !targetNode.isTempNode) return;

        selectedNode = targetNode;
        var menu = new GenericMenu();

        string type1 = GetEdgeType(targetNode.edge1From, targetNode.edge1To);
        string type2 = GetEdgeType(targetNode.edge2From, targetNode.edge2To);

        var matchingIntersections = SettingsService.Current.intersectionNodes.FindAll(d => d.MatchesCrossing(type1, type2));
        if (matchingIntersections.Count > 0)
        {
            foreach (var def in matchingIntersections)
            {
                string defName = def.name;
                bool isSelected = targetNode.typeName == defName;
                menu.AddItem(new GUIContent($"Intersection Node: {defName}"), isSelected, () => {
                    targetNode.typeName = defName;
                    canvas.MarkDirtyRepaint();
                });
            }
        }
        else
        {
            menu.AddDisabledItem(new GUIContent($"No intersection node defined for {type1 ?? "?"} x {type2 ?? "?"} (add one in the Settings tab)"));
        }

        menu.ShowAsContext();
    }

    /// <summary>
    /// Spawn / Exit items of a right-click menu: on a node they attach the marker to it (it then
    /// follows the node), on the empty canvas they place a free marker. Placing one again moves it.
    /// </summary>
    private void AddMarkerItems(GenericMenu menu, Vector2 position, int nodeId)
    {
        foreach (GraphMarkerRole role in new[] { GraphMarkerRole.Spawn, GraphMarkerRole.Exit })
        {
            GraphMarker current = graphData.GetMarker(role);
            bool here = current != null && (nodeId >= 0 ? current.nodeId == nodeId
                                                        : current.nodeId < 0 && Vector2.Distance(WorldToScreen(current.position), WorldToScreen(position)) < MarkerSize);
            string label = nodeId >= 0 ? $"Set as {role}" : $"Place {role} Here";
            if (current != null && !here) label += " (moves it)";

            GraphMarkerRole r = role;
            menu.AddItem(new GUIContent(label), here, () =>
            {
                graphData.SetMarker(r, position, nodeId);
                canvas.MarkDirtyRepaint();
            });
        }

        foreach (GraphMarkerRole role in new[] { GraphMarkerRole.Spawn, GraphMarkerRole.Exit })
        {
            if (graphData.GetMarker(role) == null) continue;
            GraphMarkerRole r = role;
            menu.AddItem(new GUIContent($"Remove {role}"), false, () =>
            {
                graphData.RemoveMarker(r);
                canvas.MarkDirtyRepaint();
            });
        }
    }

    private bool IsSameEdgePair(MapNode tNode, MapEdge e1, MapEdge e2)
    {
        bool matchE1 = (tNode.edge1From == e1.fromNodeId && tNode.edge1To == e1.toNodeId) || (tNode.edge1From == e1.toNodeId && tNode.edge1To == e1.fromNodeId);
        bool matchE2 = (tNode.edge2From == e2.fromNodeId && tNode.edge2To == e2.toNodeId) || (tNode.edge2From == e2.toNodeId && tNode.edge2To == e2.fromNodeId);

        bool swapMatchE1 = (tNode.edge1From == e2.fromNodeId && tNode.edge1To == e2.toNodeId) || (tNode.edge1From == e2.toNodeId && tNode.edge1To == e2.fromNodeId);
        bool swapMatchE2 = (tNode.edge2From == e1.fromNodeId && tNode.edge2To == e1.toNodeId) || (tNode.edge2From == e1.toNodeId && tNode.edge2To == e1.fromNodeId);

        return (matchE1 && matchE2) || (swapMatchE1 && swapMatchE2);
    }

    private string GetEdgeType(int nodeA, int nodeB)
    {
        return GraphRules.EdgeTypeBetween(graphData, nodeA, nodeB);
    }

    /// <summary>
    /// Refuses an edge from <paramref name="from"/> to <paramref name="toPos"/> that would cross
    /// another edge where an asymmetric type is involved - asymmetric types never get intersections.
    /// </summary>
    private bool BlockAsymmetricEdge(MapNode from, Vector2 toPos, int toId)
    {
        if (!GraphRules.CrossesAsymmetric(graphData, from.position, toPos, from.typeName, from.id, toId, null, out MapEdge crossed))
            return false;

        string message = $"This {from.typeName} edge would cross a {crossed.edgeType} edge. " +
                         "Asymmetric types cannot have intersections, so the edge was not created.";
        PcgLog.Error(Title, message);
        EditorUtility.DisplayDialog("Not allowed", message, "OK");
        return true;
    }

    /// <summary>Would moving <paramref name="node"/> to <paramref name="newPos"/> make one of its edges cross an asymmetric one (or vice versa)?</summary>
    private bool MoveCrossesAsymmetric(MapNode node, Vector2 newPos, out string reason)
    {
        reason = null;
        List<MapEdge> own = graphData.edges.FindAll(e => e.fromNodeId == node.id || e.toNodeId == node.id);

        foreach (var edge in own)
        {
            int otherId = (edge.fromNodeId == node.id) ? edge.toNodeId : edge.fromNodeId;
            MapNode other = graphData.nodes.Find(n => n.id == otherId);
            if (other == null) continue;

            if (GraphRules.CrossesAsymmetric(graphData, newPos, other.position, edge.edgeType, node.id, otherId, own, out MapEdge crossed))
            {
                reason = $"Cannot move the node there: its {edge.edgeType} edge would cross a {crossed.edgeType} edge, " +
                         "and asymmetric types cannot have intersections.";
                return true;
            }
        }
        return false;
    }

    private bool CanConnectNodes(MapNode a, MapNode b)
    {
        return !a.isTempNode && !b.isTempNode;
    }

    private void DeleteNode(MapNode nodeToDelete)
    {
        if (nodeToDelete == null) return;

        graphData.edges.RemoveAll(edge => edge.fromNodeId == nodeToDelete.id || edge.toNodeId == nodeToDelete.id);
        graphData.nodes.Remove(nodeToDelete);
        if (graphData.markers != null) graphData.markers.RemoveAll(m => m != null && m.nodeId == nodeToDelete.id);

        if (selectedNode == nodeToDelete) selectedNode = null;
        if (linkingSourceNode == nodeToDelete) linkingSourceNode = null;

        RefreshUIState();
        UpdateIntersections();
        canvas.MarkDirtyRepaint();
    }

    private void SaveGraphToFile()
    {
        if (graphData == null) return;
        string initialPath = Application.dataPath;
        string fullPath = EditorUtility.SaveFilePanel("Save Map Graph layout", initialPath, "map_graph_data", "json");

        if (!string.IsNullOrEmpty(fullPath))
        {
            string jsonData = JsonUtility.ToJson(graphData, true);
            File.WriteAllText(fullPath, jsonData);
            if (Path.GetFullPath(fullPath).StartsWith(Path.GetFullPath(Application.dataPath)))
                AssetDatabase.Refresh();
            PcgLog.Info(Title, $"Saved graph to: {fullPath}");
        }
    }

    // The editor keeps the default view after loading instead of fitting the graph
    protected override void OnGraphLoaded(string path)
    {
        selectedNode = null;
        linkingSourceNode = null;

        if (!SettingsService.Current.edgeTypes.Exists(d => d.name == graphData.defaultTypeName))
            graphData.defaultTypeName = SettingsService.Current.edgeTypes.Count > 0
                ? SettingsService.Current.edgeTypes[0].name : "";

        gridXField.value = graphData.gridSizeX;
        gridYField.value = graphData.gridSizeY;

        // Keep the type dropdown in sync with the loaded graph
        typeDropdown.value = graphData.defaultTypeName;

        RefreshUIState();
        UpdateIntersections();

        canvas.MarkDirtyRepaint();
        PcgLog.Info(Title, $"Loaded graph: {path}");
    }

}