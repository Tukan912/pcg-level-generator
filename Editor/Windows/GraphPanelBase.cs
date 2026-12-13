using UnityEngine;
using UnityEditor;
using UnityEngine.UIElements;
using System.Collections.Generic;
using System.IO;

public abstract class GraphPanelBase : PcgPanel
{
    protected GraphData graphData;
    protected VisualElement canvas;

    protected const float CellSize = GenerationDefaults.CellSize;
    protected float zoom = 1.0f;
    protected static readonly Vector2 DefaultPanOffset = new Vector2(50f, 50f);
    protected Vector2 panOffset = DefaultPanOffset;
    protected bool isPanning = false;
    protected Vector2 lastMousePosition;
    protected Vector2 currentMousePosition;
    protected Voronoi voronoi = null;
    protected int simulationStage = 0; // 0 = Voronoi Creation, 1 = Node Randomization, 2 = A* Smoothing, 3 = Bezier Smoothing, 4 = Edge Splitting, 5 = Cell Disambiguation
    protected string cachedJsonData = null;
    protected string loadedFilePath = null;

    public override void Enable()
    {

        if (graphData == null)
        {
            graphData = ScriptableObject.CreateInstance<GraphData>();
        }

        CreateTopPanel();

        canvas = new VisualElement();
        canvas.style.flexGrow = 1;
        canvas.style.backgroundColor = new StyleColor(PcgStyles.CanvasBg);
        canvas.style.overflow = Overflow.Hidden;
        Root.Add(canvas);

        canvas.generateVisualContent += DrawGraph;

        canvas.RegisterCallback<MouseDownEvent>(OnMouseDown);
        canvas.RegisterCallback<MouseMoveEvent>(OnMouseMove);
        canvas.RegisterCallback<MouseUpEvent>(OnMouseUp);
        canvas.RegisterCallback<WheelEvent>(OnScrollWheel);

        bool hasAutoFit = false;
        canvas.RegisterCallback<GeometryChangedEvent>(evt =>
        {
            if (!hasAutoFit && evt.newRect.width > 0 && evt.newRect.height > 0)
            {
                hasAutoFit = true;
                FitAndCenterGraph();
            }
        });
    }

    /// <summary>The graph shown in this panel, for checks made from other tabs.</summary>
    public GraphData CurrentGraph => graphData;

    protected abstract void CreateTopPanel();
    protected virtual void DrawGraph(MeshGenerationContext mgc)
    {
        var painter = mgc.painter2D;
        if (graphData == null) return;

        // --- CULLING & GRID DRAWING ---
        float maxX = graphData.gridSizeX * CellSize;
        float maxY = graphData.gridSizeY * CellSize;

        Rect screenRect = mgc.visualElement.contentRect;
        Vector2 topLeftWorld = ScreenToWorld(new Vector2(0, 0));
        Vector2 bottomRightWorld = ScreenToWorld(new Vector2(screenRect.width, screenRect.height));

        int startX = Mathf.Max(0, Mathf.FloorToInt(topLeftWorld.x / CellSize));
        int endX = Mathf.Min(graphData.gridSizeX, Mathf.CeilToInt(bottomRightWorld.x / CellSize));

        int startY = Mathf.Max(0, Mathf.FloorToInt(topLeftWorld.y / CellSize));
        int endY = Mathf.Min(graphData.gridSizeY, Mathf.CeilToInt(bottomRightWorld.y / CellSize));

        float drawMinY = Mathf.Max(0, topLeftWorld.y);
        float drawMaxY = Mathf.Min(maxY, bottomRightWorld.y);
        float drawMinX = Mathf.Max(0, topLeftWorld.x);
        float drawMaxX = Mathf.Min(maxX, bottomRightWorld.x);

        painter.lineWidth = 1f;
        painter.strokeColor = new Color(0.3f, 0.3f, 0.3f, 0.3f);
        painter.BeginPath();

        for (int i = startX; i <= endX; i++)
        {
            painter.MoveTo(WorldToScreen(new Vector2(i * CellSize, drawMinY)));
            painter.LineTo(WorldToScreen(new Vector2(i * CellSize, drawMaxY)));
        }
        for (int i = startY; i <= endY; i++)
        {
            painter.MoveTo(WorldToScreen(new Vector2(drawMinX, i * CellSize)));
            painter.LineTo(WorldToScreen(new Vector2(drawMaxX, i * CellSize)));
        }
        painter.Stroke();

        // --- BORDER DRAWING ---
        painter.lineWidth = 3f;
        painter.strokeColor = new Color(0.5f, 0.5f, 0.5f, 0.8f);
        painter.BeginPath();
        painter.MoveTo(WorldToScreen(new Vector2(0, 0)));
        painter.LineTo(WorldToScreen(new Vector2(maxX, 0)));
        painter.LineTo(WorldToScreen(new Vector2(maxX, maxY)));
        painter.LineTo(WorldToScreen(new Vector2(0, maxY)));
        painter.LineTo(WorldToScreen(new Vector2(0, 0)));
        painter.Stroke();

        // --- EDGE DRAWING ---
        Dictionary<int, MapNode> nodeById = graphData.NodesById();
        foreach (var edge in graphData.edges)
        {
            if (nodeById.TryGetValue(edge.fromNodeId, out MapNode from) && nodeById.TryGetValue(edge.toNodeId, out MapNode to))
            {
                painter.strokeColor = GetColorForType(edge.edgeType);
                painter.lineWidth = 3f;
                painter.BeginPath();
                painter.MoveTo(WorldToScreen(from.position));
                painter.LineTo(WorldToScreen(to.position));
                painter.Stroke();
            }
        }

        // --- SPAWN / EXIT MARKERS (under the nodes, so a marked node stays visible) ---
        graphData.SyncMarkers();
        if (graphData.markers != null)
        {
            foreach (var marker in graphData.markers)
            {
                if (marker != null) DrawMarker(painter, marker);
            }
        }

        // --- NORMAL NODE DRAWING ---
        HashSet<string> intersectionNames = new HashSet<string>();
        foreach (var def in SettingsService.Current.intersectionNodes) intersectionNames.Add(def.name);

        foreach (var node in graphData.nodes)
        {
            bool isDefinedIntersection = node.typeName != null && intersectionNames.Contains(node.typeName);
            string colorType = (node.isTempNode && !isDefinedIntersection) ? node.priorityTypeName : node.typeName;

            painter.fillColor = GetColorForType(colorType);
            painter.strokeColor = new Color(0, 0, 0, 0.5f); // Base class only draws default dark borders
            painter.lineWidth = 1f;

            float radius = node.isBridgeCorner ? 4f : (node.isTempNode ? 5f : 7f);
            painter.BeginPath();
            painter.Arc(WorldToScreen(node.position), radius, 0f, 360f);
            painter.Fill();
            painter.Stroke();
        }

        if (voronoi != null)
        {
            foreach (var cell in voronoi.cells)
            {
                painter.strokeColor = new Color(0.2f, 0.2f, 0.2f, 1f);
                painter.lineWidth = 2f;
                painter.BeginPath();
                if (cell.points.Count > 0)
                {
                    painter.MoveTo(WorldToScreen(cell.points[0]));
                    for (int i = 1; i < cell.points.Count; i++)
                    {
                        painter.LineTo(WorldToScreen(cell.points[i]));
                    }
                    painter.LineTo(WorldToScreen(cell.points[0]));
                }
                painter.Stroke();
            }
        }
    }

    public static readonly Color SpawnColor = new Color(0.25f, 0.9f, 0.35f, 1f);
    public static readonly Color ExitColor = new Color(1f, 0.8f, 0.15f, 1f);

    /// <summary>Screen size of a marker's shape (half its width).</summary>
    protected const float MarkerSize = 13f;

    /// <summary>Spawn: a green triangle pointing up. Exit: a yellow diamond. A free marker gets a dot in the middle.</summary>
    private void DrawMarker(Painter2D painter, GraphMarker marker)
    {
        Vector2 c = WorldToScreen(marker.position);
        float s = MarkerSize;

        painter.fillColor = marker.role == GraphMarkerRole.Spawn ? SpawnColor : ExitColor;
        painter.strokeColor = Color.white;
        painter.lineWidth = 2f;
        painter.BeginPath();
        if (marker.role == GraphMarkerRole.Spawn)
        {
            painter.MoveTo(c + new Vector2(0f, -s * 1.15f));
            painter.LineTo(c + new Vector2(s, s * 0.75f));
            painter.LineTo(c + new Vector2(-s, s * 0.75f));
        }
        else
        {
            painter.MoveTo(c + new Vector2(0f, -s));
            painter.LineTo(c + new Vector2(s, 0f));
            painter.LineTo(c + new Vector2(0f, s));
            painter.LineTo(c + new Vector2(-s, 0f));
        }
        painter.ClosePath();
        painter.Fill();
        painter.Stroke();

        if (marker.nodeId < 0 || !graphData.nodes.Exists(n => n != null && n.id == marker.nodeId))
        {
            painter.fillColor = new Color(0f, 0f, 0f, 0.6f);
            painter.BeginPath();
            painter.Arc(c, 3f, 0f, 360f);
            painter.Fill();
        }
    }

    /// <summary>The marker under a screen position, or null.</summary>
    protected GraphMarker MarkerAt(Vector2 screenPos)
    {
        if (graphData == null || graphData.markers == null) return null;
        return graphData.markers.Find(m => m != null && Vector2.Distance(WorldToScreen(m.position), screenPos) < MarkerSize);
    }

    protected Color GetColorForType(string typeName)
    {
        if (typeName == GraphRules.TempTypeName) return new Color(0.9f, 0.2f, 0.6f, 1f);
        foreach (var def in SettingsService.Current.intersectionNodes)
            if (def.name == typeName) return def.color;
        return SettingsService.GetColorForTypeName(typeName);
    }

    protected Vector2 WorldToScreen(Vector2 worldPos) => (worldPos * zoom) + panOffset;
    protected Vector2 ScreenToWorld(Vector2 screenPos) => (screenPos - panOffset) / zoom;

    protected virtual void OnScrollWheel(WheelEvent evt)
    {
        Vector2 mousePos = evt.localMousePosition;
        Vector2 mouseWorldBeforeZoom = ScreenToWorld(mousePos);

        float zoomDelta = -evt.delta.y * 0.05f * zoom;
        zoom = Mathf.Clamp(zoom + zoomDelta, 0.02f, 500f);
        panOffset = mousePos - mouseWorldBeforeZoom * zoom;

        canvas.MarkDirtyRepaint();
        evt.StopPropagation();
    }

    protected virtual void OnMouseDown(MouseDownEvent evt)
    {
        if (evt.button == 0)
        {
            isPanning = true;
            lastMousePosition = evt.localMousePosition;
            evt.StopPropagation();
        }
    }

    protected virtual void OnMouseMove(MouseMoveEvent evt)
    {
        currentMousePosition = evt.localMousePosition;
        if (isPanning)
        {
            panOffset += (evt.localMousePosition - lastMousePosition);
            lastMousePosition = evt.localMousePosition;
            canvas.MarkDirtyRepaint();
        }
    }

    protected virtual void OnMouseUp(MouseUpEvent evt)
    {
        isPanning = false;
    }

    protected void LoadGraphFromFile()
    {
        string fullPath = EditorUtility.OpenFilePanel("Load Map Graph layout", Application.dataPath, "json");
        if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath)) return;

        string jsonData = File.ReadAllText(fullPath);
        if (RejectAsymmetricCrossings(jsonData, fullPath)) return;

        cachedJsonData = jsonData;
        loadedFilePath = fullPath;

        panOffset = DefaultPanOffset;
        zoom = 1.0f;

        JsonUtility.FromJsonOverwrite(jsonData, graphData);
        ValidateAndStripUndefinedTypes();

        OnGraphLoaded(fullPath);
    }

    /// <summary>Called after a graph was loaded from <paramref name="path"/>. By default the simulation starts over and the view fits the graph.</summary>
    protected virtual void OnGraphLoaded(string path)
    {
        RestartSimulation();
        FitAndCenterGraph();
    }

    private void RestartSimulation()
    {
        voronoi = null;
        simulationStage = 0;
        OnSimulationReset();
    }

    /// <summary>
    /// Asymmetric types cannot have intersections. A graph that has one is not loaded at all:
    /// the error lists what is wrong and the window keeps its current graph. Returns true when
    /// the graph was rejected.
    /// </summary>
    protected bool RejectAsymmetricCrossings(string jsonData, string path)
    {
        GraphData parsed = ScriptableObject.CreateInstance<GraphData>();
        List<string> problems;
        try
        {
            JsonUtility.FromJsonOverwrite(jsonData, parsed);
            problems = GraphRules.FindAsymmetricCrossings(parsed);
        }
        finally
        {
            Object.DestroyImmediate(parsed);
        }

        if (problems.Count == 0) return false;

        const int MaxListed = 8;
        List<string> listed = problems.GetRange(0, Mathf.Min(MaxListed, problems.Count));
        string more = (problems.Count > MaxListed) ? $"\n...and {problems.Count - MaxListed} more." : "";
        string message = $"\"{Path.GetFileName(path)}\" was not loaded: asymmetric types cannot have intersections.\n\n" +
                         "- " + string.Join("\n- ", listed) + more;

        PcgLog.Error(Title, $"Graph not loaded ({path}): asymmetric types cannot have intersections. {string.Join("; ", problems)}");
        EditorUtility.DisplayDialog("Graph not loaded", message, "OK");
        return true;
    }

    protected void ValidateAndStripUndefinedTypes()
    {
        HashSet<string> undefinedTypes = GraphRules.StripUndefinedTypes(graphData);

        if (undefinedTypes.Count == 0) return;

        List<string> quotedTypes = new List<string>();
        foreach (string t in undefinedTypes)
            quotedTypes.Add($"\"{t}\"");

        bool single = undefinedTypes.Count == 1;
        string message = single
            ? $"Loaded graph contains an undefined edge {quotedTypes[0]}.\nNodes and edges using this type have been excluded."
            : $"Loaded graph contains undefined edges: {string.Join(", ", quotedTypes)}.\nNodes and edges using these types have been excluded.";

        EditorUtility.DisplayDialog("Undefined Edge Types", message, "OK");
        PcgLog.Warning(Title, $"Excluded nodes/edges with undefined edge types: {string.Join(", ", quotedTypes)}");
    }

    protected virtual void ResetGraph()
    {
        string message;
        if (!string.IsNullOrEmpty(cachedJsonData))
        {
            message = "Graph reset to initial loaded state.";
        }
        else if (!string.IsNullOrEmpty(loadedFilePath) && File.Exists(loadedFilePath))
        {
            cachedJsonData = File.ReadAllText(loadedFilePath);
            message = "Graph reset from file: " + loadedFilePath;
        }
        else
        {
            PcgLog.Warning(Title, "No graph has been loaded yet to reset.");
            return;
        }

        JsonUtility.FromJsonOverwrite(cachedJsonData, graphData);
        RestartSimulation();
        FitAndCenterGraph();
        PcgLog.Info(Title, message);
    }

    /// <summary>Called whenever the simulation goes back to its first stage (graph loaded or reset).</summary>
    protected virtual void OnSimulationReset() { }

    protected virtual void FitAndCenterGraph()
    {
        if (canvas == null || graphData == null) return;

        float width = canvas.contentRect.width;
        float height = canvas.contentRect.height;

        if (width <= 0 || height <= 0) return;

        float worldWidth = graphData.gridSizeX * CellSize;
        float worldHeight = graphData.gridSizeY * CellSize;

        float padding = 40f;
        float zoomX = (width - padding * 2f) / worldWidth;
        float zoomY = (height - padding * 2f) / worldHeight;

        zoom = Mathf.Clamp(Mathf.Min(zoomX, zoomY), 0.05f, 5.0f);

        panOffset.x = (width - worldWidth * zoom) * 0.5f;
        panOffset.y = (height - worldHeight * zoom) * 0.5f;

        canvas.MarkDirtyRepaint();
    }
}
