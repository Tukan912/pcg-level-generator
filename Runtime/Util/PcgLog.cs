using UnityEngine;

/// <summary>
/// Console output of the tool, in one format: "[PCG area] message". Panels pass their tab title
/// as the area, generation stages their own name, so the console can be filtered by "[PCG".
/// </summary>
public static class PcgLog
{
    public const string Settings = "Settings";
    public const string EdgeSplitting = "Edge Splitting";
    public const string CellDisambiguation = "Cell Disambiguation";
    public const string TileBuilder = "Tile Builder";
    public const string TileSet = "Tile Set";
    public const string PrefabGenerator = "Prefab Generator";
    public const string Props = "Props";
    public const string Level = "Level";

    public static void Info(string area, string message) => Debug.Log(Format(area, message));
    public static void Warning(string area, string message) => Debug.LogWarning(Format(area, message));
    public static void Error(string area, string message) => Debug.LogError(Format(area, message));

    private static string Format(string area, string message) => $"[PCG {area}] {message}";
}
