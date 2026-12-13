using System.Collections.Generic;
using UnityEngine;

[CreateAssetMenu(fileName = "SimpleTileSet", menuName = "Procedural/Simple Tile Set")]
public class SimpleTileSetSO : ScriptableObject
{
    [Tooltip("Empty space / Background / Ground tile")]
    public Object ground;

    [Tooltip("List of alternative ground tiles (e.g. grass variants, flowers, pebbles)")]
    public List<Object> groundAlternatives = new List<Object>();

    [Range(0f, 1f)]
    [Tooltip("Chance to spawn an alternative ground tile instead of base ground (e.g. 0.30 = 30%)")]
    public float groundAlternativeChance = 0.30f;

    [Tooltip("List of crossing / bridge tile sets defined in PCG Settings")]
    public List<CrossingTileSet> crossingTiles = new List<CrossingTileSet>();

    [Tooltip("Tile set for each edge type defined in PCG Settings")]
    public List<EdgeTileSet> edgeTiles = new List<EdgeTileSet>();

    [Tooltip("Global rotation offset added to every tile (e.g. 0, 90, 180, 270)")]
    public float baseRotationOffset = 0f;

    [Tooltip("Spacing between tiles in Unity world space (default 1)")]
    public float worldTileSpacing = 1f;

    [Tooltip("Groups of decorative objects (trees, wells, barrels, ...) scattered over empty ground, each with its own density")]
    public List<PropGroup> propGroups = new List<PropGroup>();

    // Fields from before tiles were split per type. Hidden and kept only so existing assets can
    // move their assignments into edgeTiles once without losing anything.
    [HideInInspector] public bool legacyMigrated = false;
    [HideInInspector] public Object pathStraight;
    [HideInInspector] public Object pathCorner;
    [HideInInspector] public Object pathDot;
    [HideInInspector] public Object pathFill;
    [HideInInspector] public Object riverStraight;
    [HideInInspector] public Object riverCorner;
    [HideInInspector] public Object riverFill;
    [HideInInspector] public bool invertBankCorners;
    [HideInInspector] public float straightRotationOffset;
    [HideInInspector] public float cornerRotationOffset;
    [HideInInspector] public float dotRotationOffset;
    [HideInInspector] public float riverRotationOffset;

    public EdgeTileSet GetTiles(string typeName)
    {
        if (string.IsNullOrEmpty(typeName)) return null;

        foreach (var set in edgeTiles)
        {
            if (set != null && set.typeName == typeName) return set;
        }
        return null;
    }

    /// <summary>The narrowest width at which both banks never land in the same cell.</summary>
    public const int MinSuggestedWidth = 3;

    /// <summary>
    /// Suggested widths of splitting types (in tiles, bank to bank). Only types with a width set
    /// are included; the others keep the default.
    /// </summary>
    public Dictionary<string, int> GetSuggestedWidths()
    {
        Dictionary<string, int> widths = new Dictionary<string, int>();
        foreach (var set in edgeTiles)
        {
            if (set == null || string.IsNullOrEmpty(set.typeName) || set.width <= 0) continue;
            widths[set.typeName] = Mathf.Max(MinSuggestedWidth, set.width);
        }
        return widths;
    }

    public CrossingTileSet GetCrossingTiles(string typeName)
    {
        if (string.IsNullOrEmpty(typeName)) return null;

        foreach (var set in crossingTiles)
        {
            if (set != null && set.typeName == typeName) return set;
        }
        return null;
    }

    /// <summary>
    /// Adds missing tile sets for the types in pcg_settings and orders them like the settings.
    /// Sets for types removed from the settings are not deleted: they move to the end of the
    /// list, so an accidental settings change never deletes assigned assets.
    /// </summary>
    public void SyncWithSettings()
    {
        MigrateLegacy();

        if (SettingsService.Current == null) return;

        if (SettingsService.Current.edgeTypes != null)
        {
            List<EdgeTileSet> orderedEdges = new List<EdgeTileSet>();

            foreach (var def in SettingsService.Current.edgeTypes)
            {
                if (string.IsNullOrWhiteSpace(def.name)) continue;

                EdgeTileSet existing = GetTiles(def.name);
                orderedEdges.Add(existing ?? new EdgeTileSet(def.name));
            }

            foreach (var set in edgeTiles)
            {
                if (set != null && !orderedEdges.Contains(set)) orderedEdges.Add(set);
            }

            edgeTiles = orderedEdges;
        }

        if (SettingsService.Current.intersectionNodes != null)
        {
            List<CrossingTileSet> orderedCrossings = new List<CrossingTileSet>();

            foreach (var def in SettingsService.Current.intersectionNodes)
            {
                if (string.IsNullOrWhiteSpace(def.name)) continue;

                CrossingTileSet existing = GetCrossingTiles(def.name);
                if (existing != null)
                {
                    existing.edgeType1 = def.edgeType1;
                    existing.edgeType2 = def.edgeType2;
                    orderedCrossings.Add(existing);
                }
                else
                {
                    orderedCrossings.Add(new CrossingTileSet(def.name, def.edgeType1, def.edgeType2));
                }
            }

            foreach (var set in crossingTiles)
            {
                if (set != null && !orderedCrossings.Contains(set)) orderedCrossings.Add(set);
            }

            crossingTiles = orderedCrossings;
        }
    }

    /// <summary>True when the type is no longer defined in pcg_settings.</summary>
    public static bool IsOrphan(EdgeTileSet set)
    {
        if (set == null) return true;
        if (SettingsService.Current == null || SettingsService.Current.edgeTypes == null) return false;

        foreach (var def in SettingsService.Current.edgeTypes)
        {
            if (def.name == set.typeName) return false;
        }
        return true;
    }

    public static bool IsCrossingOrphan(CrossingTileSet set)
    {
        if (set == null) return true;
        if (SettingsService.Current == null || SettingsService.Current.intersectionNodes == null) return false;

        foreach (var def in SettingsService.Current.intersectionNodes)
        {
            if (def.name == set.typeName) return false;
        }
        return true;
    }

    private void MigrateLegacy()
    {
        if (legacyMigrated) return;
        legacyMigrated = true;

        bool hasLegacy = pathStraight != null || pathCorner != null || pathDot != null || pathFill != null ||
                         riverStraight != null || riverCorner != null || riverFill != null;
        if (!hasLegacy) return;

        if (GetTiles("Path") == null &&
            (pathStraight != null || pathCorner != null || pathDot != null || pathFill != null))
        {
            edgeTiles.Add(new EdgeTileSet("Path")
            {
                straight = pathStraight,
                corner = pathCorner,
                dot = pathDot,
                fill = pathFill,
                invertBankCorners = invertBankCorners,
                straightRotationOffset = straightRotationOffset,
                cornerRotationOffset = cornerRotationOffset,
                dotRotationOffset = dotRotationOffset
            });
        }

        if (GetTiles("River") == null &&
            (riverStraight != null || riverCorner != null || riverFill != null))
        {
            edgeTiles.Add(new EdgeTileSet("River")
            {
                straight = riverStraight,
                corner = riverCorner,
                fill = riverFill,
                straightRotationOffset = riverRotationOffset,
                cornerRotationOffset = riverRotationOffset,
                dotRotationOffset = riverRotationOffset
            });
        }

        PcgLog.Info(PcgLog.TileSet, "Moved the old tile assignments into the per-type list.");
    }
}
