using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.Tilemaps;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.Tilemaps;
using UnityEngine.UIElements;

/// <summary>
/// Authoring helper for the 3x3 crossing prefabs. Painting happens in the Scene view (Prefab Mode)
/// with the regular Tile Palette; this window manages the layers and enforces the prefab layout.
/// </summary>
public class PrefabGeneratorPanel : PcgPanel
{
    private const string DefaultFolder = "Assets";

    private string          selectedCrossing;
    private SimpleTileSetSO selectedTileSet;
    private GameObject      prefabToOpen;

    private DropdownField  crossingField;
    private Label          orientationLabel;
    private VisualElement  layerContainer;
    private Label          statusLabel;
    private string         layerSignature;

    private static readonly Color OutlineColor  = new Color(1f, 0.8f, 0.2f, 1f);
    private static GUIStyle labelStyle;
    private static GUIStyle LabelStyle
    {
        get
        {
            if (labelStyle == null)
            {
                labelStyle = new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleCenter };
                labelStyle.normal.textColor = OutlineColor;
            }
            return labelStyle;
        }
    }

    private static readonly Color CellLineColor = new Color(1f, 0.8f, 0.2f, 0.35f);

    public override string Title => "Prefab Generator";

    public override void Enable()
    {
        SettingsService.ReloadIfChanged();
        BuildUI();

        PrefabStage.prefabStageOpened  += OnPrefabStageOpened;
        PrefabStage.prefabStageClosing += OnPrefabStageClosing;
        EditorApplication.hierarchyChanged += OnHierarchyChanged;
        GridPaintingState.scenePaintTargetChanged += OnPaintTargetChanged;
        SceneView.duringSceneGui += OnSceneGUI;
    }

    public override void Disable()
    {
        PrefabStage.prefabStageOpened  -= OnPrefabStageOpened;
        PrefabStage.prefabStageClosing -= OnPrefabStageClosing;
        EditorApplication.hierarchyChanged -= OnHierarchyChanged;
        GridPaintingState.scenePaintTargetChanged -= OnPaintTargetChanged;
        SceneView.duringSceneGui -= OnSceneGUI;
        SceneView.RepaintAll();
    }

    public override void Focus() => RefreshFromSettings();

    protected override void Shown()
    {
        RefreshFromSettings();
        RebuildLayerRows(true);
        SceneView.RepaintAll();
    }

    // The 3x3 overlay belongs to this tab only
    protected override void Hidden() => SceneView.RepaintAll();

    private void RefreshFromSettings()
    {
        // Crossing types may have been edited in the Settings tab meanwhile
        if (crossingField == null) return;
        SettingsService.ReloadIfChanged();
        RefreshCrossingChoices();
    }

    // ---------- UI ----------

    private void BuildUI()
    {
        Root.Clear();
        Root.style.flexDirection   = FlexDirection.Column;
        Root.style.backgroundColor = new StyleColor(PcgStyles.RootBg);

        Root.Add(BuildTopPanel());
        Root.Add(BuildLayerSection());
        Root.Add(BuildBottomBar());

        RefreshCrossingChoices();
        RebuildLayerRows(true);
    }

    private VisualElement BuildTopPanel()
    {
        var panel = new VisualElement();
        panel.style.backgroundColor = new StyleColor(PcgStyles.PanelBg);
        panel.style.paddingLeft     = 14;
        panel.style.paddingRight    = 14;
        panel.style.paddingTop      = 10;
        panel.style.paddingBottom   = 10;
        panel.style.flexDirection   = FlexDirection.Column;

        var title = new Label("3x3 Crossing Prefab");
        title.style.color                   = new StyleColor(PcgStyles.Text);
        title.style.unityFontStyleAndWeight = FontStyle.Bold;
        title.style.fontSize                = 14;
        title.style.marginBottom            = 6;
        panel.Add(title);

        crossingField = new DropdownField("Crossing");
        crossingField.RegisterValueChangedCallback(evt =>
        {
            selectedCrossing = evt.newValue;
            UpdateOrientationLabel();
            SceneView.RepaintAll();
        });
        panel.Add(crossingField);

        orientationLabel = new Label();
        orientationLabel.style.color        = new StyleColor(PcgStyles.SubText);
        orientationLabel.style.fontSize     = 11;
        orientationLabel.style.marginLeft   = 3;
        orientationLabel.style.marginBottom = 4;
        panel.Add(orientationLabel);

        var tileSetField = new ObjectField("Tile Set (optional)")
        {
            objectType = typeof(SimpleTileSetSO),
            value      = selectedTileSet
        };
        tileSetField.tooltip = "On save, the prefab is assigned as this crossing's bridge in the tile set";
        tileSetField.RegisterValueChangedCallback(evt => selectedTileSet = evt.newValue as SimpleTileSetSO);
        panel.Add(tileSetField);

        var openRow = new VisualElement();
        openRow.style.flexDirection = FlexDirection.Row;
        openRow.style.alignItems    = Align.Center;
        openRow.style.marginTop     = 6;

        var prefabField = new ObjectField("Existing Prefab")
        {
            objectType        = typeof(GameObject),
            allowSceneObjects = false,
            value             = prefabToOpen
        };
        prefabField.style.flexGrow = 1;
        prefabField.RegisterValueChangedCallback(evt => prefabToOpen = evt.newValue as GameObject);
        openRow.Add(prefabField);

        var openBtn = new Button(OpenExistingPrefab) { text = "Open" };
        PcgStyles.StyleButton(openBtn, PcgStyles.Accent, 70);
        openBtn.style.marginLeft = 6;
        openRow.Add(openBtn);
        panel.Add(openRow);

        var actionRow = new VisualElement();
        actionRow.style.flexDirection = FlexDirection.Row;
        actionRow.style.marginTop     = 6;

        var newBtn = new Button(CreateNewPrefab) { text = "New Prefab…" };
        PcgStyles.StyleButton(newBtn, PcgStyles.Accent, 110);
        actionRow.Add(newBtn);

        var paletteBtn = new Button(() => EditorApplication.ExecuteMenuItem("Window/2D/Tile Palette")) { text = "Tile Palette" };
        PcgStyles.StyleButton(paletteBtn, PcgStyles.Accent, 100);
        paletteBtn.style.marginLeft = 6;
        actionRow.Add(paletteBtn);

        var spacer = new VisualElement();
        spacer.style.flexGrow = 1;
        actionRow.Add(spacer);

        var saveBtn = new Button(SavePrefab) { text = "Save Prefab" };
        PcgStyles.StyleButton(saveBtn, PcgStyles.SaveButton, 110);
        actionRow.Add(saveBtn);
        panel.Add(actionRow);

        return panel;
    }

    private VisualElement BuildLayerSection()
    {
        var section = new VisualElement();
        section.style.flexDirection = FlexDirection.Column;
        section.style.flexGrow      = 1;
        section.style.marginTop     = 10;

        var header = PcgStyles.Bar(PcgStyles.SectionBg, 14, 6);

        var title = new Label("Layers");
        title.style.color                   = new StyleColor(PcgStyles.Text);
        title.style.unityFontStyleAndWeight = FontStyle.Bold;
        title.style.flexGrow                = 1;
        header.Add(title);

        var addBtn = new Button(AddLayer) { text = "+ Add Layer" };
        PcgStyles.StyleButton(addBtn, PcgStyles.Accent, 100);
        header.Add(addBtn);
        section.Add(header);

        var columns = new VisualElement();
        columns.style.backgroundColor = new StyleColor(PcgStyles.HeaderBg);
        columns.style.paddingLeft     = 14;
        columns.style.paddingRight    = 14;
        columns.style.paddingTop      = 4;
        columns.style.paddingBottom   = 4;
        columns.style.flexDirection   = FlexDirection.Row;
        columns.Add(PcgStyles.HeaderLabel("Paint",          56));
        columns.Add(PcgStyles.HeaderLabel("Layer Name",    174));
        columns.Add(PcgStyles.HeaderLabel("Order in Layer", 96));
        section.Add(columns);

        var scroll = new ScrollView(ScrollViewMode.Vertical);
        scroll.style.flexGrow = 1;
        layerContainer = new VisualElement();
        layerContainer.style.flexDirection = FlexDirection.Column;
        scroll.Add(layerContainer);
        section.Add(scroll);

        return section;
    }

    private VisualElement BuildBottomBar()
    {
        var bar = new VisualElement();
        bar.style.backgroundColor = new StyleColor(PcgStyles.PanelBg);
        bar.style.paddingLeft     = 14;
        bar.style.paddingRight    = 14;
        bar.style.paddingTop      = 6;
        bar.style.paddingBottom   = 6;

        statusLabel = new Label("Pick a crossing, then create or open a prefab.");
        statusLabel.style.color        = new StyleColor(PcgStyles.SubText);
        statusLabel.style.fontSize     = 10;
        statusLabel.style.whiteSpace   = WhiteSpace.Normal;
        bar.Add(statusLabel);
        return bar;
    }

    private void RefreshCrossingChoices()
    {
        var names = new List<string>();
        foreach (var def in SettingsService.Current.intersectionNodes)
        {
            if (!string.IsNullOrWhiteSpace(def.name)) names.Add(def.name);
        }

        crossingField.choices = names;
        if (names.Count == 0)
        {
            selectedCrossing = null;
            crossingField.SetValueWithoutNotify("");
        }
        else if (!names.Contains(selectedCrossing))
        {
            selectedCrossing = names[0];
            crossingField.SetValueWithoutNotify(selectedCrossing);
        }
        else
        {
            crossingField.SetValueWithoutNotify(selectedCrossing);
        }
        UpdateOrientationLabel();
    }

    private void UpdateOrientationLabel()
    {
        IntersectionNodeDef def = GetSelectedCrossing();
        if (def == null)
        {
            orientationLabel.text = "No crossing types defined — add one in the Settings tab.";
            return;
        }
        orientationLabel.text = $"North–South: {Display(def.edgeType1)}   ·   East–West: {Display(def.edgeType2)}";
    }

    private void RebuildLayerRows(bool force = false)
    {
        if (layerContainer == null) return;

        GameObject root = GetGeneratorRoot();
        string signature = ComputeSignature(root);
        if (!force && signature == layerSignature) return;
        layerSignature = signature;

        layerContainer.Clear();

        if (root == null)
        {
            var hint = new Label("No 3x3 prefab is open. Use \"New Prefab…\" or \"Open\" to edit one in Prefab Mode.");
            hint.style.color       = new StyleColor(PcgStyles.SubText);
            hint.style.paddingLeft = 14;
            hint.style.paddingTop  = 8;
            hint.style.whiteSpace  = WhiteSpace.Normal;
            layerContainer.Add(hint);
            return;
        }

        List<Tilemap> layers = CrossingPrefabBuilder.GetLayers(root);
        for (int i = 0; i < layers.Count; i++)
        {
            layerContainer.Add(BuildLayerRow(layers[i], i, layers.Count));
        }
    }

    private VisualElement BuildLayerRow(Tilemap tilemap, int index, int count)
    {
        GameObject go = tilemap.gameObject;
        var renderer  = go.GetComponent<TilemapRenderer>();
        bool active   = GridPaintingState.scenePaintTarget == go;

        var row = PcgStyles.Bar(active ? PcgStyles.ActiveRowBg : (index % 2 == 0 ? PcgStyles.RowBg : PcgStyles.RowBgAlt), 14, 4);

        var paintBtn = new Button(() => SetPaintTarget(go));
        EditorIcons.Apply(paintBtn, EditorIcons.Brush, active ? "On" : "Paint");
        paintBtn.tooltip = "Paint on this layer with the Tile Palette";
        PcgStyles.StyleButton(paintBtn, active ? PcgStyles.SaveButton : PcgStyles.Accent, 44);
        paintBtn.style.marginRight = 12;
        row.Add(paintBtn);

        var nameField = new TextField { value = go.name, isDelayed = true };
        nameField.style.width = 170;
        nameField.RegisterValueChangedCallback(evt =>
        {
            if (string.IsNullOrWhiteSpace(evt.newValue)) { nameField.SetValueWithoutNotify(go.name); return; }
            Undo.RecordObject(go, "Rename Prefab Layer");
            go.name = evt.newValue.Trim();
            CrossingPrefabBuilder.NormalizeLayer(tilemap);
        });
        row.Add(nameField);

        var orderField = new IntegerField { value = renderer != null ? renderer.sortingOrder : 0, isDelayed = true };
        orderField.style.width      = 80;
        orderField.style.marginLeft = 8;
        orderField.SetEnabled(renderer != null);
        orderField.RegisterValueChangedCallback(evt =>
        {
            Undo.RecordObject(renderer, "Change Order in Layer");
            renderer.sortingOrder = evt.newValue;
        });
        row.Add(orderField);

        var spacer = new VisualElement();
        spacer.style.flexGrow = 1;
        row.Add(spacer);

        var upBtn = new Button(() => MoveLayer(tilemap, -1)) { text = "Up" };
        PcgStyles.StyleButton(upBtn, PcgStyles.Accent, 44);
        upBtn.SetEnabled(index > 0);
        row.Add(upBtn);

        var downBtn = new Button(() => MoveLayer(tilemap, 1)) { text = "Down" };
        PcgStyles.StyleButton(downBtn, PcgStyles.Accent, 44);
        downBtn.style.marginLeft = 2;
        downBtn.SetEnabled(index < count - 1);
        row.Add(downBtn);

        var delBtn = new Button(() => DeleteLayer(go));
        EditorIcons.Apply(delBtn, EditorIcons.Delete, "X", "Delete layer");
        PcgStyles.StyleButton(delBtn, PcgStyles.DeleteButton, 28);
        delBtn.style.marginLeft = 6;
        row.Add(delBtn);

        return row;
    }

    // ---------- Actions ----------

    private void CreateNewPrefab()
    {
        IntersectionNodeDef crossing = GetSelectedCrossing();
        string defaultName = crossing != null ? crossing.name : "CrossingPrefab";

        string path = EditorUtility.SaveFilePanelInProject("New 3x3 Prefab", defaultName, "prefab",
            "Choose where to save the crossing prefab", DefaultFolder);
        if (string.IsNullOrEmpty(path)) return;

        GameObject prefab = CrossingPrefabBuilder.CreateTemplate(path, crossing);
        if (prefab == null)
        {
            UpdateStatus($"Warning: Could not create prefab at {path}.");
            return;
        }

        prefabToOpen = prefab;
        PrefabStageUtility.OpenPrefab(path);
        UpdateStatus($"Created {path}. Select a layer and paint with the Tile Palette.");
    }

    private void OpenExistingPrefab()
    {
        if (prefabToOpen == null)
        {
            UpdateStatus("Warning: Assign an existing prefab first.");
            return;
        }

        string path = AssetDatabase.GetAssetPath(prefabToOpen);
        if (string.IsNullOrEmpty(path))
        {
            UpdateStatus("Warning: The selected object is not a prefab asset.");
            return;
        }

        PrefabStageUtility.OpenPrefab(path);
        if (prefabToOpen.GetComponent<Grid>() == null)
            UpdateStatus("Warning: This prefab has no Grid on its root — a Grid will be added on save.");
    }

    private void SavePrefab()
    {
        PrefabStage stage = PrefabStageUtility.GetCurrentPrefabStage();
        if (stage == null)
        {
            UpdateStatus("Warning: No prefab is open in Prefab Mode.");
            return;
        }

        GameObject root = stage.prefabContentsRoot;
        int trimmed = CrossingPrefabBuilder.Sanitize(root);

        GameObject saved = PrefabUtility.SaveAsPrefabAsset(root, stage.assetPath, out bool success);
        if (!success || saved == null)
        {
            UpdateStatus($"Warning: Saving {stage.assetPath} failed.");
            return;
        }
        stage.ClearDirtiness();
        prefabToOpen = saved;

        var message = new StringBuilder($"Saved {stage.assetPath}.");
        if (trimmed > 0) message.Append($" Removed {trimmed} tile(s) outside the 3x3.");

        if (selectedTileSet != null && !string.IsNullOrEmpty(selectedCrossing))
        {
            CrossingPrefabBuilder.AssignToTileSet(selectedTileSet, selectedCrossing, saved);
            message.Append($" Assigned to '{selectedCrossing}' in {selectedTileSet.name}.");
        }

        PcgLog.Info(PcgLog.PrefabGenerator, $"{message}");
        UpdateStatus(message.ToString());
        RebuildLayerRows(true);
    }

    private void AddLayer()
    {
        GameObject root = GetGeneratorRoot();
        if (root == null)
        {
            UpdateStatus("Warning: Open a 3x3 prefab first.");
            return;
        }

        int maxOrder = -1;
        List<Tilemap> layers = CrossingPrefabBuilder.GetLayers(root);
        foreach (var layer in layers)
        {
            var r = layer.GetComponent<TilemapRenderer>();
            if (r != null) maxOrder = Mathf.Max(maxOrder, r.sortingOrder);
        }

        Tilemap tilemap = CrossingPrefabBuilder.AddLayer(root, $"Layer {layers.Count + 1}", maxOrder + 1);
        SetPaintTarget(tilemap.gameObject);
    }

    private void MoveLayer(Tilemap tilemap, int delta)
    {
        Transform t = tilemap.transform;
        int target = Mathf.Clamp(t.GetSiblingIndex() + delta, 0, t.parent.childCount - 1);
        Undo.SetSiblingIndex(t, target, "Reorder Prefab Layer");
        RebuildLayerRows(true);
    }

    private void DeleteLayer(GameObject go)
    {
        if (GridPaintingState.scenePaintTarget == go) GridPaintingState.scenePaintTarget = null;
        Undo.DestroyObjectImmediate(go);
        RebuildLayerRows(true);
    }

    private void SetPaintTarget(GameObject go)
    {
        GridPaintingState.scenePaintTarget = go;
        Selection.activeGameObject = go;
        RebuildLayerRows(true);
    }

    // ---------- Events ----------

    private void OnPrefabStageOpened(PrefabStage stage)
    {
        RebuildLayerRows(true);
        if (stage.prefabContentsRoot.GetComponent<Grid>() == null) return;

        // The Scene view switches to the stage after this callback, so frame on the next tick
        EditorApplication.delayCall += () =>
        {
            SceneView view = SceneView.lastActiveSceneView;
            if (view == null || stage.prefabContentsRoot == null) return;

            view.in2DMode = true;
            float size = (GraphRules.BridgeFootprintHalf * 2 + 1) + 1f;
            view.Frame(new Bounds(stage.prefabContentsRoot.transform.position, new Vector3(size, size, 0.1f)), false);

            List<Tilemap> layers = CrossingPrefabBuilder.GetLayers(stage.prefabContentsRoot);
            if (layers.Count > 0) SetPaintTarget(layers[0].gameObject);
        };
    }

    private void OnPrefabStageClosing(PrefabStage stage)
    {
        EditorApplication.delayCall += () => RebuildLayerRows(true);
    }

    private void OnHierarchyChanged() => RebuildLayerRows();

    private void OnPaintTargetChanged(GameObject target) => RebuildLayerRows(true);

    private void OnSceneGUI(SceneView view)
    {
        if (!IsShown) return;

        GameObject root = GetGeneratorRoot();
        if (root == null) return;

        int half = GraphRules.BridgeFootprintHalf;
        float edge = half + 0.5f;

        using (new Handles.DrawingScope(root.transform.localToWorldMatrix))
        {
            Handles.color = CellLineColor;
            for (int i = -half; i < half; i++)
            {
                float c = i + 0.5f;
                Handles.DrawLine(new Vector3(c, -edge, 0f), new Vector3(c, edge, 0f));
                Handles.DrawLine(new Vector3(-edge, c, 0f), new Vector3(edge, c, 0f));
            }

            Handles.color = OutlineColor;
            Handles.DrawAAPolyLine(3f,
                new Vector3(-edge, -edge, 0f), new Vector3(edge, -edge, 0f),
                new Vector3(edge, edge, 0f), new Vector3(-edge, edge, 0f),
                new Vector3(-edge, -edge, 0f));

            IntersectionNodeDef def = GetSelectedCrossing();
            if (def != null)
            {
                GUIStyle style = LabelStyle;
                Handles.Label(new Vector3(0f, edge + 0.35f, 0f), $"N-S: {Display(def.edgeType1)}", style);
                Handles.Label(new Vector3(edge + 0.6f, 0f, 0f), $"E-W: {Display(def.edgeType2)}", style);
            }
        }
    }

    // ---------- Helpers ----------

    /// <summary>Root of the open Prefab Mode stage, if it is a Grid-based 3x3 prefab.</summary>
    private static GameObject GetGeneratorRoot()
    {
        PrefabStage stage = PrefabStageUtility.GetCurrentPrefabStage();
        if (stage == null || stage.prefabContentsRoot == null) return null;
        return stage.prefabContentsRoot.GetComponent<Grid>() != null ? stage.prefabContentsRoot : null;
    }

    private IntersectionNodeDef GetSelectedCrossing()
    {
        if (string.IsNullOrEmpty(selectedCrossing)) return null;
        foreach (var def in SettingsService.Current.intersectionNodes)
        {
            if (def.name == selectedCrossing) return def;
        }
        return null;
    }

    private static string ComputeSignature(GameObject root)
    {
        if (root == null) return "";

        var sb = new StringBuilder();
        sb.Append(root.GetInstanceID());
        foreach (var tilemap in CrossingPrefabBuilder.GetLayers(root))
        {
            var r = tilemap.GetComponent<TilemapRenderer>();
            sb.Append('|').Append(tilemap.GetInstanceID()).Append(':').Append(tilemap.name)
              .Append(':').Append(r != null ? r.sortingOrder : 0);
        }
        return sb.ToString();
    }

    private static string Display(string typeName) => string.IsNullOrEmpty(typeName) ? "(none)" : typeName;

    private void UpdateStatus(string message)
    {
        if (statusLabel != null)
            statusLabel.text = message;
    }

}
