using System.Collections.Generic;
using System.IO;
using UnityEngine;

public static class SettingsService
{
    private static SettingsData current;
    // Write time of the settings file when it was last loaded or saved, so unchanged files are not re-read
    private static System.DateTime loadedWriteTime;

    public static string SettingsFilePath =>
        Path.Combine(Application.dataPath, "pcg_settings.json");

    public static SettingsData Current
    {
        get
        {
            if (current == null)
                Load();
            return current;
        }
    }

    public static void Load()
    {
        string path = SettingsFilePath;
        if (File.Exists(path))
        {
            string json = File.ReadAllText(path);
            loadedWriteTime = File.GetLastWriteTimeUtc(path);
            current = JsonUtility.FromJson<SettingsData>(json);

            if (current == null || current.edgeTypes == null || current.edgeTypes.Count == 0)
                current = SettingsData.CreateDefault();

            if (current.intersectionNodes == null)
                current.intersectionNodes = new List<IntersectionNodeDef>();

            PcgLog.Info(PcgLog.Settings, $"Loaded settings from: {path}");

            var conflicts = FindAsymmetricIntersectionDefs(current.edgeTypes, current.intersectionNodes);
            if (conflicts.Count > 0)
                PcgLog.Error(PcgLog.Settings, $"{DescribeAsymmetricIntersectionDefs(conflicts, current.edgeTypes)} " +
                               "Asymmetric types cannot have intersections - fix this in the Settings tab of Tools > PCG Level Generator.");
        }
        else
        {
            loadedWriteTime = default;
            current = SettingsData.CreateDefault();
            PcgLog.Info(PcgLog.Settings, "No settings file found — using defaults.");
        }
    }

    /// <summary>
    /// Uses settings read from JSON instead of the settings file, e.g. pcg_settings.json assigned
    /// to a component as a TextAsset. Needed at runtime: a build has no Assets folder to read from.
    /// </summary>
    public static void LoadFromJson(string json, string sourceName)
    {
        SettingsData data = null;
        try
        {
            if (!string.IsNullOrEmpty(json)) data = JsonUtility.FromJson<SettingsData>(json);
        }
        catch (System.ArgumentException ex)
        {
            PcgLog.Error(PcgLog.Settings, $"\"{sourceName}\" is not a settings file: {ex.Message}");
        }

        if (data == null || data.edgeTypes == null || data.edgeTypes.Count == 0)
        {
            PcgLog.Warning(PcgLog.Settings, $"\"{sourceName}\" defines no edge types - using defaults.");
            data = SettingsData.CreateDefault();
        }
        if (data.intersectionNodes == null)
            data.intersectionNodes = new List<IntersectionNodeDef>();

        current = data;
        // Not read from the settings file: the next ReloadIfChanged in the editor reads the file again
        loadedWriteTime = default;
        PcgLog.Info(PcgLog.Settings, $"Loaded settings from: {sourceName}");
    }

    public static void Save()
    {
        string path = SettingsFilePath;
        string json = JsonUtility.ToJson(Current, true);
        File.WriteAllText(path, json);
        loadedWriteTime = File.GetLastWriteTimeUtc(path);
        PcgLog.Info(PcgLog.Settings, $"Settings saved to: {path}");
    }

    /// <summary>Loads the settings again only when nothing is loaded yet or the file changed on disk since.</summary>
    public static void ReloadIfChanged()
    {
        string path = SettingsFilePath;
        System.DateTime writeTime = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : default;
        if (current == null || writeTime != loadedWriteTime) Load();
    }

    public static Color GetColorForTypeName(string typeName)
    {
        foreach (var def in Current.edgeTypes)
        {
            if (def.name == typeName)
                return def.color;
        }
        return Color.gray;
    }

    public static Color GetColorForIntersectionNode(string name)
    {
        foreach (var def in Current.intersectionNodes)
            if (def.name == name) return def.color;
        return Color.gray;
    }

    public static IntersectionNodeDef FindIntersectionForCrossing(string typeA, string typeB)
    {
        foreach (var def in Current.intersectionNodes)
            if (def.MatchesCrossing(typeA, typeB)) return def;
        return null;
    }

    public static bool IsAsymmetric(string typeName)
    {
        return Current != null && IsAsymmetric(Current.edgeTypes, typeName);
    }

    public static bool IsAsymmetric(List<EdgeTypeDef> types, string typeName)
    {
        if (types == null || string.IsNullOrEmpty(typeName)) return false;
        foreach (var def in types)
        {
            if (def.name == typeName) return def.asymmetric;
        }
        return false;
    }

    /// <summary>Intersection nodes that use an asymmetric edge type - which is never allowed.</summary>
    public static List<IntersectionNodeDef> FindAsymmetricIntersectionDefs(List<EdgeTypeDef> types, List<IntersectionNodeDef> intersections)
    {
        List<IntersectionNodeDef> found = new List<IntersectionNodeDef>();
        if (intersections == null) return found;

        foreach (var def in intersections)
        {
            if (IsAsymmetric(types, def.edgeType1) || IsAsymmetric(types, def.edgeType2)) found.Add(def);
        }
        return found;
    }

    public static string DescribeAsymmetricIntersectionDefs(List<IntersectionNodeDef> defs, List<EdgeTypeDef> types)
    {
        List<string> parts = new List<string>();
        foreach (var def in defs)
        {
            string asym = IsAsymmetric(types, def.edgeType1) ? def.edgeType1 : def.edgeType2;
            parts.Add($"\"{def.name}\" ({def.edgeType1} x {def.edgeType2}) uses asymmetric type \"{asym}\"");
        }
        return "Intersection node(s) " + string.Join(", ", parts) + ".";
    }

    public static void Reload()
    {
        current = null;
        Load();
    }
}
