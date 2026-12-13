using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The generation stages that turn an authored graph into one ready for the tile builder, in
/// order. The Debug tab runs them one at a time; <see cref="RunAll"/> runs them in one go, which
/// is what the runtime level loader does.
/// </summary>
public static class LevelPipeline
{
    public static readonly string[] StageNames =
    {
        "Voronoi diagram",
        "Node randomisation",
        "A* smoothing",
        "Bezier smoothing",
        "Edge splitting",
        "Cell disambiguation",
    };

    public static int StageCount => StageNames.Length;

    private const int MaxDisambiguationPasses = 3;

    /// <summary>
    /// Runs stage <paramref name="stage"/> (0-based) on the graph. The Voronoi diagram built by
    /// stage 0 is needed by stage 1, so the caller keeps it between calls in <paramref name="voronoi"/>.
    /// <paramref name="suggestedWidths"/> are the widths of splitting types from the tile set, or
    /// null for the defaults.
    /// </summary>
    public static void RunStage(int stage, GraphData graph, float cellSize, IDictionary<string, int> suggestedWidths, ref Voronoi voronoi)
    {
        switch (stage)
        {
            case 0:
                voronoi = new Voronoi(graph, cellSize);
                voronoi.Build();
                break;
            case 1:
                if (voronoi != null) voronoi.RandomizeNodesAndResolveCrossings(graph, cellSize * 1.5f);
                break;
            case 2:
                AStarSmoothing.SmoothEdges(graph, cellSize, suggestedWidths);
                break;
            case 3:
                BezierSmoothing.SmoothEdges(graph);
                break;
            case 4:
                EdgeSplitting.SplitEdges(graph, cellSize, suggestedWidths);
                break;
            case 5:
                int pass = 0;
                while (CellDisambiguation.EnforceOnePerCell(graph, cellSize) && pass < MaxDisambiguationPasses)
                {
                    pass++;
                }
                BorderExtension.PushBorderNodesOutward(graph, cellSize);
                break;
        }

        // Spawn / exit markers follow their nodes for as long as the nodes exist
        graph.SyncMarkers();
    }

    /// <summary>Runs every stage on the graph, from the first to the last.</summary>
    public static void RunAll(GraphData graph, float cellSize, IDictionary<string, int> suggestedWidths)
    {
        if (graph == null || graph.nodes == null || graph.nodes.Count == 0) return;

        Voronoi voronoi = null;
        for (int stage = 0; stage < StageCount; stage++)
        {
            RunStage(stage, graph, cellSize, suggestedWidths, ref voronoi);
        }
    }

    /// <summary>
    /// Reads a graph saved by the Graph Editor. Returns null, with an error logged, when the JSON
    /// cannot be read or the graph has an intersection with an asymmetric type (the editor
    /// refuses to load those too). Nodes and edges of types that are not defined in the settings
    /// are removed, as when the editor loads a graph.
    /// </summary>
    public static GraphData LoadGraph(string json, string sourceName)
    {
        if (string.IsNullOrEmpty(json))
        {
            PcgLog.Error(PcgLog.Level, $"\"{sourceName}\" is empty.");
            return null;
        }

        GraphData graph = ScriptableObject.CreateInstance<GraphData>();
        graph.name = sourceName;
        try
        {
            JsonUtility.FromJsonOverwrite(json, graph);
        }
        catch (System.ArgumentException ex)
        {
            PcgLog.Error(PcgLog.Level, $"\"{sourceName}\" is not a graph file: {ex.Message}");
            DestroyGraph(graph);
            return null;
        }

        if (graph.nodes == null || graph.nodes.Count == 0)
        {
            PcgLog.Error(PcgLog.Level, $"\"{sourceName}\" has no nodes.");
            DestroyGraph(graph);
            return null;
        }

        List<string> problems = GraphRules.FindAsymmetricCrossings(graph);
        if (problems.Count > 0)
        {
            PcgLog.Error(PcgLog.Level, $"\"{sourceName}\" was not loaded: asymmetric types cannot have intersections. {string.Join("; ", problems)}");
            DestroyGraph(graph);
            return null;
        }

        HashSet<string> undefined = GraphRules.StripUndefinedTypes(graph);
        if (undefined.Count > 0)
            PcgLog.Warning(PcgLog.Level, $"\"{sourceName}\": excluded nodes/edges with undefined types: {string.Join(", ", undefined)}");

        graph.SyncMarkers();
        return graph;
    }

    private static void DestroyGraph(GraphData graph)
    {
        if (Application.isPlaying) Object.Destroy(graph);
        else Object.DestroyImmediate(graph);
    }
}
