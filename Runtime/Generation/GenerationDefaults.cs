/// <summary>
/// Defaults shared by the editor and every generation stage, so a fallback is defined in one place.
/// </summary>
public static class GenerationDefaults
{
    /// <summary>World units per grid cell.</summary>
    public const float CellSize = 50f;

    /// <summary>Grid size used when a graph has none set.</summary>
    public const int GridSize = 30;

    public static int GridWidth(GraphData graph) => (graph != null && graph.gridSizeX > 0) ? graph.gridSizeX : GridSize;
    public static int GridHeight(GraphData graph) => (graph != null && graph.gridSizeY > 0) ? graph.gridSizeY : GridSize;
}
