using UnityEditor;
using UnityEngine;

/// <summary>
/// Saves a map built by Build Tiles as a prefab asset. The prefab keeps its <see cref="PcgMap"/>,
/// so it can be used as a fixed level by <see cref="PcgLevelManager"/>.
/// </summary>
public static class PcgMapExporter
{
    /// <summary>
    /// Saves <paramref name="map"/> to <paramref name="assetPath"/> (under Assets/, ending in
    /// .prefab), replacing an existing prefab there. The object in the scene is left as it is.
    /// Returns the saved prefab, or null when saving failed.
    /// </summary>
    public static GameObject SaveAsPrefab(GameObject map, string assetPath)
    {
        if (map == null || string.IsNullOrEmpty(assetPath)) return null;

        // Save a copy, so the map in the scene does not become a prefab instance and Build Tiles
        // can still replace it freely
        GameObject copy = Object.Instantiate(map);
        copy.name = System.IO.Path.GetFileNameWithoutExtension(assetPath);
        try
        {
            GameObject prefab = PrefabUtility.SaveAsPrefabAsset(copy, assetPath, out bool success);
            return success ? prefab : null;
        }
        finally
        {
            Object.DestroyImmediate(copy);
        }
    }
}
