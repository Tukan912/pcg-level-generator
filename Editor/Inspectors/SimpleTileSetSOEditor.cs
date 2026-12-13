using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Inspector for SimpleTileSetSO that mirrors the edge types defined in pcg_settings.json:
/// every defined type gets its own tile slots, and the bank-specific options only appear
/// for types actually marked as splitting.
/// </summary>
[CustomEditor(typeof(SimpleTileSetSO))]
public class SimpleTileSetSOEditor : Editor
{
    private readonly Dictionary<string, bool> foldouts = new Dictionary<string, bool>();

    private void OnEnable()
    {
        SyncTarget();
    }

    private void SyncTarget()
    {
        SimpleTileSetSO tileSet = target as SimpleTileSetSO;
        if (tileSet == null) return;

        int before = tileSet.edgeTiles.Count;
        tileSet.SyncWithSettings();
        if (tileSet.edgeTiles.Count != before) EditorUtility.SetDirty(tileSet);
    }

    public override void OnInspectorGUI()
    {
        SimpleTileSetSO tileSet = target as SimpleTileSetSO;
        if (tileSet == null) return;

        serializedObject.Update();

        EditorGUILayout.LabelField("Base Tiles", EditorStyles.boldLabel);
        DrawAssetField(serializedObject.FindProperty("ground"));
        EditorGUILayout.PropertyField(serializedObject.FindProperty("groundAlternatives"), true);
        WarnAboutList(serializedObject.FindProperty("groundAlternatives"));
        EditorGUILayout.PropertyField(serializedObject.FindProperty("groundAlternativeChance"));

        EditorGUILayout.Space();
        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUILayout.LabelField("Crossings / Bridges", EditorStyles.boldLabel);
            if (GUILayout.Button("Reload PCG Settings", GUILayout.Width(160)))
            {
                SettingsService.Reload();
                serializedObject.ApplyModifiedProperties();
                SyncTarget();
                serializedObject.Update();
            }
        }

        SerializedProperty crossingList = serializedObject.FindProperty("crossingTiles");
        if (crossingList.arraySize == 0)
        {
            EditorGUILayout.HelpBox(
                "No crossing/bridge types defined in PCG Settings. Add them in the Settings tab of Tools > PCG Level Generator.",
                MessageType.Info);
        }

        for (int i = 0; i < crossingList.arraySize; i++)
        {
            if (DrawCrossingSection(tileSet, crossingList, i)) break;
        }

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Global", EditorStyles.boldLabel);
        EditorGUILayout.PropertyField(serializedObject.FindProperty("baseRotationOffset"));
        EditorGUILayout.PropertyField(serializedObject.FindProperty("worldTileSpacing"));

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Edge Types", EditorStyles.boldLabel);

        SerializedProperty list = serializedObject.FindProperty("edgeTiles");
        if (list.arraySize == 0)
        {
            EditorGUILayout.HelpBox(
                "No edge types defined. Add them in the Settings tab of Tools > PCG Level Generator, then press Reload PCG Settings.",
                MessageType.Info);
        }

        for (int i = 0; i < list.arraySize; i++)
        {
            if (DrawTypeSection(tileSet, list, i)) break;
        }

        EditorGUILayout.Space();
        DrawProps(tileSet);

        serializedObject.ApplyModifiedProperties();
    }

    private void DrawProps(SimpleTileSetSO tileSet)
    {
        EditorGUILayout.LabelField("Props", EditorStyles.boldLabel);
        EditorGUILayout.HelpBox(
            "Objects scattered over empty ground after Build Tiles, e.g. trees, bushes, wells or barrels. " +
            "Each group has its own density: the chance that an empty cell starts one of its props (Trees 0.25 and " +
            "Barrels 0.02 give many trees and a few barrels). A prop covers as many cells as its sprite is big " +
            "(a 1x2 tree covers two) and props never share a cell. Props lower on the map are drawn in front.",
            MessageType.None);

        SerializedProperty groups = serializedObject.FindProperty("propGroups");
        for (int i = 0; i < groups.arraySize; i++)
        {
            if (DrawPropGroup(groups, i)) break;
        }

        if (GUILayout.Button("Add Prop Group"))
        {
            // Added through the object rather than the property, so the new group starts with its
            // field defaults (density, scale, random rotation) instead of zeros
            serializedObject.ApplyModifiedProperties();
            Undo.RecordObject(tileSet, "Add Prop Group");
            tileSet.propGroups.Add(new PropGroup { name = $"Group {tileSet.propGroups.Count + 1}" });
            EditorUtility.SetDirty(tileSet);
            serializedObject.Update();
        }

        float total = 0f;
        if (tileSet.propGroups != null)
        {
            foreach (var g in tileSet.propGroups)
            {
                if (g == null || !g.enabled) continue;
                total += g.density;
            }
        }
        if (total > 1f)
        {
            EditorGUILayout.HelpBox(
                $"The densities add up to {total:0.##}: there is at most one prop per cell, so every group is scaled down to share the empty cells.",
                MessageType.Info);
        }
    }

    private bool DrawCrossingSection(SimpleTileSetSO tileSet, SerializedProperty list, int index)
    {
        SerializedProperty element = list.GetArrayElementAtIndex(index);
        string typeName = element.FindPropertyRelative("typeName").stringValue;
        string edgeType1 = element.FindPropertyRelative("edgeType1").stringValue;
        string edgeType2 = element.FindPropertyRelative("edgeType2").stringValue;

        CrossingTileSet set = (index < tileSet.crossingTiles.Count) ? tileSet.crossingTiles[index] : null;
        bool orphan = SimpleTileSetSO.IsCrossingOrphan(set);

        string foldoutKey = "crossing_" + typeName;
        if (!foldouts.ContainsKey(foldoutKey)) foldouts[foldoutKey] = true;

        EditorGUILayout.BeginVertical(EditorStyles.helpBox);

        using (new EditorGUILayout.HorizontalScope())
        {
            string label = string.IsNullOrEmpty(typeName) ? "(unnamed)" : typeName;
            if (!string.IsNullOrEmpty(edgeType1) || !string.IsNullOrEmpty(edgeType2))
                label += $"   — {edgeType1} x {edgeType2}";

            foldouts[foldoutKey] = EditorGUILayout.Foldout(foldouts[foldoutKey], label, true);

            if (orphan && GUILayout.Button("Remove", GUILayout.Width(70)))
            {
                list.DeleteArrayElementAtIndex(index);
                EditorGUILayout.EndVertical();
                return true;
            }
        }

        if (orphan)
        {
            EditorGUILayout.HelpBox(
                $"\"{typeName}\" is no longer defined in PCG Settings.",
                MessageType.Warning);
        }

        if (foldouts[foldoutKey])
        {
            EditorGUI.indentLevel++;

            DrawAssetField(element.FindPropertyRelative("bridge"),
                new GUIContent("Bridge Prefab (3x3)", $"Covers 3x3 tiles centred on the crossing. Author it with {edgeType1} running North-South."));
            EditorGUILayout.PropertyField(element.FindPropertyRelative("bridgeRotationOffset"));
            DrawAssetField(element.FindPropertyRelative("bridgeUnderlay"));
            EditorGUILayout.PropertyField(element.FindPropertyRelative("bridgeUnderlayRotationOffset"));

            EditorGUI.indentLevel--;
        }

        EditorGUILayout.EndVertical();
        return false;
    }

    /// <summary>Returns true when the list was structurally changed and drawing must stop.</summary>
    private bool DrawTypeSection(SimpleTileSetSO tileSet, SerializedProperty list, int index)
    {
        SerializedProperty element = list.GetArrayElementAtIndex(index);
        string typeName = element.FindPropertyRelative("typeName").stringValue;

        EdgeTileSet set = (index < tileSet.edgeTiles.Count) ? tileSet.edgeTiles[index] : null;
        bool orphan = SimpleTileSetSO.IsOrphan(set);
        bool splitting = IsSplitting(typeName);
        bool asymmetric = SettingsService.IsAsymmetric(typeName);
        bool directional = splitting || asymmetric;

        if (!foldouts.ContainsKey(typeName)) foldouts[typeName] = true;

        EditorGUILayout.BeginVertical(EditorStyles.helpBox);

        using (new EditorGUILayout.HorizontalScope())
        {
            string label = string.IsNullOrEmpty(typeName) ? "(unnamed)" : typeName;
            if (splitting && asymmetric) label += "   — splitting, asymmetric";
            else if (splitting) label += "   — splitting";
            else if (asymmetric) label += "   — asymmetric";
            foldouts[typeName] = EditorGUILayout.Foldout(foldouts[typeName], label, true);

            if (orphan && GUILayout.Button("Remove", GUILayout.Width(70)))
            {
                list.DeleteArrayElementAtIndex(index);
                EditorGUILayout.EndVertical();
                return true;
            }
        }

        if (orphan)
        {
            EditorGUILayout.HelpBox(
                $"\"{typeName}\" is no longer defined in PCG Settings. Its tiles are kept so nothing is lost.",
                MessageType.Warning);
        }

        if (foldouts[typeName])
        {
            EditorGUI.indentLevel++;

            DrawAssetField(element.FindPropertyRelative("straight"));
            DrawAssetField(element.FindPropertyRelative("corner"));
            DrawAssetField(element.FindPropertyRelative("fill"));

            if (directional)
            {
                // Banks of splitting types and asymmetric edges both have an inside and an outside
                // on every turn, so both use the dot / corner pair
                DrawAssetField(element.FindPropertyRelative("dot"));
                EditorGUILayout.PropertyField(element.FindPropertyRelative("invertBankCorners"));
            }

            if (splitting)
            {
                SerializedProperty width = element.FindPropertyRelative("width");
                EditorGUILayout.PropertyField(width, new GUIContent("Suggested Width (tiles)",
                    "Tiles across, bank to bank. 0 = default. A suggestion: the generator narrows it near junctions and bridges and varies it slightly."));
                if (width.intValue < 0) width.intValue = 0;
                else if (width.intValue > 0 && width.intValue < SimpleTileSetSO.MinSuggestedWidth)
                    width.intValue = SimpleTileSetSO.MinSuggestedWidth;
                if (width.intValue == SimpleTileSetSO.MinSuggestedWidth)
                    EditorGUILayout.HelpBox($"{SimpleTileSetSO.MinSuggestedWidth} is the narrowest width that keeps both banks apart.", MessageType.None);
            }
            if (!directional)
            {
                EditorGUILayout.HelpBox(
                    "Tick Splitting (left/right banks) or Asymmetric (one-sided edge, no intersections) " +
                    "for this type in PCG Settings to get the dot corner variant and direction-aware edges.",
                    MessageType.None);
            }

            EditorGUILayout.Space(2);
            EditorGUILayout.PropertyField(element.FindPropertyRelative("straightRotationOffset"));
            EditorGUILayout.PropertyField(element.FindPropertyRelative("cornerRotationOffset"));
            if (directional) EditorGUILayout.PropertyField(element.FindPropertyRelative("dotRotationOffset"));

            EditorGUI.indentLevel--;
        }

        EditorGUILayout.EndVertical();
        return false;
    }

    /// <summary>Returns true when the list was structurally changed and drawing must stop.</summary>
    private bool DrawPropGroup(SerializedProperty list, int index)
    {
        SerializedProperty element = list.GetArrayElementAtIndex(index);
        SerializedProperty name = element.FindPropertyRelative("name");
        SerializedProperty enabled = element.FindPropertyRelative("enabled");
        SerializedProperty variants = element.FindPropertyRelative("variants");

        string foldoutKey = "prop_" + index;
        if (!foldouts.ContainsKey(foldoutKey)) foldouts[foldoutKey] = true;

        EditorGUILayout.BeginVertical(EditorStyles.helpBox);

        using (new EditorGUILayout.HorizontalScope())
        {
            string label = string.IsNullOrEmpty(name.stringValue) ? "(unnamed)" : name.stringValue;
            label += $"   — density {element.FindPropertyRelative("density").floatValue:0.###}";
            if (!enabled.boolValue) label += ", off";
            foldouts[foldoutKey] = EditorGUILayout.Foldout(foldouts[foldoutKey], label, true);

            enabled.boolValue = EditorGUILayout.ToggleLeft("On", enabled.boolValue, GUILayout.Width(40));
            if (GUILayout.Button("Remove", GUILayout.Width(70)))
            {
                list.DeleteArrayElementAtIndex(index);
                EditorGUILayout.EndVertical();
                return true;
            }
        }

        if (foldouts[foldoutKey])
        {
            EditorGUI.indentLevel++;

            EditorGUILayout.PropertyField(name);
            EditorGUILayout.PropertyField(variants, new GUIContent("Variants (prefabs / sprites)"), true);

            bool hasVariant = false;
            for (int i = 0; i < variants.arraySize; i++)
                if (variants.GetArrayElementAtIndex(i).objectReferenceValue != null) hasVariant = true;
            if (!hasVariant)
                EditorGUILayout.HelpBox("No variants assigned: this group places nothing.", MessageType.Warning);
            WarnAboutList(variants);

            EditorGUILayout.PropertyField(element.FindPropertyRelative("density"));
            EditorGUILayout.PropertyField(element.FindPropertyRelative("minDistanceFromEdges"), new GUIContent("Min Distance From Edges (cells)"));

            EditorGUILayout.PropertyField(element.FindPropertyRelative("randomFlipX"), new GUIContent("Random Flip X"));
            EditorGUILayout.PropertyField(element.FindPropertyRelative("randomFlipY"), new GUIContent("Random Flip Y"));

            EditorGUILayout.PropertyField(element.FindPropertyRelative("positionJitter"));
            EditorGUILayout.PropertyField(element.FindPropertyRelative("minScale"));
            EditorGUILayout.PropertyField(element.FindPropertyRelative("maxScale"));
            EditorGUILayout.PropertyField(element.FindPropertyRelative("footprint"), new GUIContent("Footprint (0 = sprite size)"));
            EditorGUILayout.PropertyField(element.FindPropertyRelative("sortingOrder"), new GUIContent("Order In Row"));
            EditorGUILayout.PropertyField(element.FindPropertyRelative("standUpInIsometric"));
            EditorGUILayout.PropertyField(element.FindPropertyRelative("blocksMovement"));

            EditorGUI.indentLevel--;
        }

        EditorGUILayout.EndVertical();
        return false;
    }

    private const string NotDrawable =
        "The tile builder cannot draw this. Use a Sprite, a Tile or a prefab: for a sprite sheet, " +
        "expand the texture in the Project window and drag in one of its sprites.";

    /// <summary>An object field with a warning when it holds something the tile builder cannot draw.</summary>
    private static void DrawAssetField(SerializedProperty property, GUIContent label = null)
    {
        if (label != null) EditorGUILayout.PropertyField(property, label);
        else EditorGUILayout.PropertyField(property);

        Object value = property.objectReferenceValue;
        if (value != null && !SimpleTileGenerator.CanSpawn(value))
            EditorGUILayout.HelpBox($"\"{value.name}\": {NotDrawable}", MessageType.Warning);
    }

    private static void WarnAboutList(SerializedProperty list)
    {
        List<string> names = new List<string>();
        for (int i = 0; i < list.arraySize; i++)
        {
            Object value = list.GetArrayElementAtIndex(i).objectReferenceValue;
            if (value != null && !SimpleTileGenerator.CanSpawn(value)) names.Add($"\"{value.name}\"");
        }
        if (names.Count > 0)
            EditorGUILayout.HelpBox($"{string.Join(", ", names)}: {NotDrawable}", MessageType.Warning);
    }

    private static bool IsSplitting(string typeName)
    {
        if (string.IsNullOrEmpty(typeName)) return false;
        if (SettingsService.Current == null || SettingsService.Current.edgeTypes == null) return false;

        foreach (var def in SettingsService.Current.edgeTypes)
        {
            if (def.name == typeName) return def.splitting;
        }
        return false;
    }
}
