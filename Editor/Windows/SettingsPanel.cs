using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

public class SettingsPanel : PcgPanel
{
    private ScrollView     scrollView;
    private VisualElement  rowContainer;
    private VisualElement  intersectionRowContainer;
    private Label          statusLabel;

    private List<EdgeTypeDef>         workingTypes         = new List<EdgeTypeDef>();
    private List<IntersectionNodeDef> workingIntersections = new List<IntersectionNodeDef>();

    public override string Title => "Settings";

    public override void Enable()
    {
        SettingsService.ReloadIfChanged();
        RefreshWorkingCopy();
        BuildUI();
    }

    private void BuildUI()
    {
        Root.Clear();
        Root.style.flexDirection   = FlexDirection.Column;
        Root.style.backgroundColor = new StyleColor(PcgStyles.RootBg);

        Root.Add(BuildTopPanel());
        Root.Add(BuildEdgeColumnHeaders());
        Root.Add(BuildScrollArea());
        Root.Add(BuildBottomBar());
    }

    private VisualElement BuildTopPanel()
    {
        var panel = PcgStyles.Bar(PcgStyles.PanelBg, 14, 10);

        var title = new Label("Edge Type Definitions");
        title.style.color                   = new StyleColor(PcgStyles.Text);
        title.style.unityFontStyleAndWeight = FontStyle.Bold;
        title.style.fontSize                = 14;
        title.style.flexGrow                = 1;
        panel.Add(title);

        var addBtn = new Button(AddNewType) { text = "+ Add Type" };
        PcgStyles.StyleButton(addBtn, PcgStyles.Accent, 100);
        panel.Add(addBtn);

        return panel;
    }

    private VisualElement BuildEdgeColumnHeaders()
    {
        var header = PcgStyles.Bar(PcgStyles.HeaderBg, 14, 4);

        header.Add(PcgStyles.HeaderLabel("Type Name",  168));
        header.Add(PcgStyles.HeaderLabel("Color",        98));
        header.Add(PcgStyles.HeaderLabel("Preview",       48));
        header.Add(PcgStyles.HeaderLabel("Asymmetric",    82));
        header.Add(PcgStyles.HeaderLabel("Splitting",     68));
        header.Add(PcgStyles.HeaderLabel("",              36));
        return header;
    }

    private VisualElement BuildScrollArea()
    {
        scrollView = new ScrollView(ScrollViewMode.Vertical);
        scrollView.style.flexGrow = 1;

        rowContainer = new VisualElement();
        rowContainer.style.flexDirection = FlexDirection.Column;
        scrollView.Add(rowContainer);

        RebuildRows();

        scrollView.Add(BuildIntersectionSection());

        return scrollView;
    }

    private VisualElement BuildIntersectionSection()
    {
        var section = new VisualElement();
        section.style.flexDirection = FlexDirection.Column;
        section.style.marginTop     = 10;

        var header = PcgStyles.Bar(PcgStyles.SectionBg, 14, 8);

        var title = new Label("Intersection Node Settings");
        title.style.color                   = new StyleColor(PcgStyles.Text);
        title.style.unityFontStyleAndWeight = FontStyle.Bold;
        title.style.fontSize                = 13;
        title.style.flexGrow                = 1;
        header.Add(title);

        var addBtn = new Button(AddNewIntersection) { text = "+ Add Intersection" };
        PcgStyles.StyleButton(addBtn, PcgStyles.Accent, 135);
        header.Add(addBtn);
        section.Add(header);

        var colHeaders = PcgStyles.Bar(PcgStyles.HeaderBg, 14, 4);

        colHeaders.Add(PcgStyles.HeaderLabel("Node Name",   118));
        colHeaders.Add(PcgStyles.HeaderLabel("Edge Type 1",  98));
        colHeaders.Add(PcgStyles.HeaderLabel("Edge Type 2",  98));
        colHeaders.Add(PcgStyles.HeaderLabel("Color",        78));
        colHeaders.Add(PcgStyles.HeaderLabel("Preview",      48));
        colHeaders.Add(PcgStyles.HeaderLabel("",             36));
        section.Add(colHeaders);

        intersectionRowContainer = new VisualElement();
        intersectionRowContainer.style.flexDirection = FlexDirection.Column;
        section.Add(intersectionRowContainer);

        RebuildIntersectionRows();
        return section;
    }

    private VisualElement BuildBottomBar()
    {
        var bar = PcgStyles.Bar(PcgStyles.PanelBg, 14, 8);

        var reloadBtn = new Button(ReloadFromDisk) { text = "Reload" };
        PcgStyles.StyleButton(reloadBtn, PcgStyles.ReloadButton, 70);
        reloadBtn.style.marginRight = 6;
        bar.Add(reloadBtn);

        var saveBtn = new Button(SaveToDisk) { text = "Save Settings" };
        PcgStyles.StyleButton(saveBtn, PcgStyles.SaveButton, 110);
        saveBtn.style.marginRight = 10;
        bar.Add(saveBtn);

        statusLabel = new Label(GetSettingsFileSummary());
        statusLabel.style.color        = new StyleColor(PcgStyles.SubText);
        statusLabel.style.fontSize     = 10;
        statusLabel.style.flexGrow     = 1;
        statusLabel.style.minWidth     = 0;
        statusLabel.style.overflow     = Overflow.Hidden;
        statusLabel.style.textOverflow = TextOverflow.Ellipsis;
        statusLabel.style.whiteSpace   = WhiteSpace.NoWrap;
        statusLabel.tooltip            = SettingsService.SettingsFilePath;
        bar.Add(statusLabel);

        return bar;
    }

    private void RebuildRows()
    {
        rowContainer.Clear();

        for (int i = 0; i < workingTypes.Count; i++)
            rowContainer.Add(BuildEdgeRow(i));

        if (workingTypes.Count == 0)
        {
            var empty = new Label("No edge types defined. Click \"+ Add Type\" to add one.");
            empty.style.color          = new StyleColor(PcgStyles.SubText);
            empty.style.paddingTop     = 20;
            empty.style.paddingBottom  = 20;
            empty.style.unityTextAlign = TextAnchor.MiddleCenter;
            rowContainer.Add(empty);
        }
    }

    private void RebuildIntersectionRows()
    {
        if (intersectionRowContainer == null) return;
        intersectionRowContainer.Clear();

        for (int i = 0; i < workingIntersections.Count; i++)
            intersectionRowContainer.Add(BuildIntersectionRow(i));

        if (workingIntersections.Count == 0)
        {
            var empty = new Label("No intersection nodes defined. Click \"+ Add Intersection\" to add one.");
            empty.style.color          = new StyleColor(PcgStyles.SubText);
            empty.style.paddingTop     = 14;
            empty.style.paddingBottom  = 14;
            empty.style.unityTextAlign = TextAnchor.MiddleCenter;
            intersectionRowContainer.Add(empty);
        }
    }

    private VisualElement BuildEdgeRow(int index)
    {
        var def = workingTypes[index];

        var row = PcgStyles.Bar(index % 2 == 0 ? PcgStyles.RowBg : PcgStyles.RowBgAlt, 14, 6);

        var nameField = new TextField();
        nameField.value = def.name;
        nameField.style.width       = 160;
        nameField.style.marginRight = 8;
        nameField.style.color       = new StyleColor(PcgStyles.Text);
        nameField.RegisterValueChangedCallback(evt =>
        {
            workingTypes[index].name = evt.newValue;
            UpdateStatus("Unsaved changes.");
        });
        row.Add(nameField);

        var colorField = new ColorField();
        colorField.value     = def.color;
        colorField.showAlpha = false;
        colorField.style.width       = 90;
        colorField.style.marginRight = 8;
        colorField.RegisterValueChangedCallback(evt =>
        {
            workingTypes[index].color = evt.newValue;
            RefreshPreviewSwatch(row, evt.newValue);
            UpdateStatus("Unsaved changes.");
        });
        row.Add(colorField);

        var swatch = new VisualElement();
        swatch.name = "preview-swatch";
        swatch.style.width                   = 40;
        swatch.style.height                  = 20;
        swatch.style.backgroundColor         = new StyleColor(def.color);
        swatch.style.borderTopLeftRadius     = 3;
        swatch.style.borderTopRightRadius    = 3;
        swatch.style.borderBottomLeftRadius  = 3;
        swatch.style.borderBottomRightRadius = 3;
        swatch.style.marginRight             = 8;
        row.Add(swatch);

        var asymToggle = new Toggle { value = def.asymmetric };
        asymToggle.style.width       = 76;
        asymToggle.style.marginRight = 6;
        asymToggle.RegisterValueChangedCallback(evt =>
        {
            if (evt.newValue && !CanMakeAsymmetric(workingTypes[index].name, out string reason))
            {
                asymToggle.SetValueWithoutNotify(false);
                ShowRuleError(reason);
                return;
            }

            workingTypes[index].asymmetric = evt.newValue;
            UpdateStatus("Unsaved changes.");
        });
        row.Add(asymToggle);

        var splitToggle = new Toggle { value = def.splitting };
        splitToggle.style.width       = 68;
        splitToggle.style.marginRight = 0;
        splitToggle.RegisterValueChangedCallback(evt =>
        {
            workingTypes[index].splitting = evt.newValue;
            UpdateStatus("Unsaved changes.");
        });
        row.Add(splitToggle);

        int capturedIndex = index;
        var delBtn = new Button(() => DeleteType(capturedIndex));
        EditorIcons.Apply(delBtn, EditorIcons.Delete, "X", "Delete type");
        PcgStyles.StyleButton(delBtn, PcgStyles.DeleteButton, 36);
        delBtn.style.fontSize = 11;
        row.Add(delBtn);

        return row;
    }

    private VisualElement BuildIntersectionRow(int index)
    {
        var def = workingIntersections[index];

        var choices = new List<string>();
        foreach (var t in workingTypes)
            if (!string.IsNullOrWhiteSpace(t.name))
                choices.Add(t.name);
        if (choices.Count == 0) choices.Add("(none)");

        var row = PcgStyles.Bar(index % 2 == 0 ? PcgStyles.RowBg : PcgStyles.RowBgAlt, 14, 6);

        var nameField = new TextField();
        nameField.value = def.name;
        nameField.style.width       = 110;
        nameField.style.marginRight = 8;
        nameField.RegisterValueChangedCallback(evt =>
        {
            workingIntersections[index].name = evt.newValue;
            UpdateStatus("Unsaved changes.");
        });
        row.Add(nameField);

        string safe1 = choices.Contains(def.edgeType1) ? def.edgeType1 : choices[0];
        var dd1 = new DropdownField(choices, choices.IndexOf(safe1));
        dd1.style.width       = 90;
        dd1.style.marginRight = 8;
        dd1.RegisterValueChangedCallback(evt =>
        {
            if (SettingsService.IsAsymmetric(workingTypes, evt.newValue))
            {
                dd1.SetValueWithoutNotify(evt.previousValue);
                ShowRuleError(AsymmetricIntersectionMessage(evt.newValue));
                return;
            }

            workingIntersections[index].edgeType1 = evt.newValue;
            UpdateStatus("Unsaved changes.");
        });
        row.Add(dd1);

        string safe2 = choices.Contains(def.edgeType2) ? def.edgeType2 : choices[0];
        var dd2 = new DropdownField(choices, choices.IndexOf(safe2));
        dd2.style.width       = 90;
        dd2.style.marginRight = 8;
        dd2.RegisterValueChangedCallback(evt =>
        {
            if (SettingsService.IsAsymmetric(workingTypes, evt.newValue))
            {
                dd2.SetValueWithoutNotify(evt.previousValue);
                ShowRuleError(AsymmetricIntersectionMessage(evt.newValue));
                return;
            }

            workingIntersections[index].edgeType2 = evt.newValue;
            UpdateStatus("Unsaved changes.");
        });
        row.Add(dd2);

        var colorField = new ColorField();
        colorField.value     = def.color;
        colorField.showAlpha = false;
        colorField.style.width       = 70;
        colorField.style.marginRight = 8;
        colorField.RegisterValueChangedCallback(evt =>
        {
            workingIntersections[index].color = evt.newValue;
            RefreshPreviewSwatch(row, evt.newValue);
            UpdateStatus("Unsaved changes.");
        });
        row.Add(colorField);

        var swatch = new VisualElement();
        swatch.name = "preview-swatch";
        swatch.style.width                   = 40;
        swatch.style.height                  = 20;
        swatch.style.backgroundColor         = new StyleColor(def.color);
        swatch.style.borderTopLeftRadius     = 3;
        swatch.style.borderTopRightRadius    = 3;
        swatch.style.borderBottomLeftRadius  = 3;
        swatch.style.borderBottomRightRadius = 3;
        swatch.style.marginRight             = 8;
        row.Add(swatch);

        int capturedIndex = index;
        var delBtn = new Button(() => DeleteIntersection(capturedIndex));
        EditorIcons.Apply(delBtn, EditorIcons.Delete, "X", "Delete intersection");
        PcgStyles.StyleButton(delBtn, PcgStyles.DeleteButton, 36);
        delBtn.style.fontSize = 11;
        row.Add(delBtn);

        return row;
    }

    private static void RefreshPreviewSwatch(VisualElement row, Color color)
    {
        var swatch = row.Q<VisualElement>("preview-swatch");
        if (swatch != null)
            swatch.style.backgroundColor = new StyleColor(color);
    }

    private void AddNewType()
    {
        float hue = (workingTypes.Count * 0.37f) % 1f;
        Color newColor = Color.HSVToRGB(hue, 0.70f, 0.90f);
        workingTypes.Add(new EdgeTypeDef("NewType", newColor));
        RebuildRows();
        UpdateStatus("Unsaved changes.");
    }

    private void DeleteType(int index)
    {
        if (index < 0 || index >= workingTypes.Count) return;
        workingTypes.RemoveAt(index);
        RebuildRows();
        UpdateStatus("Unsaved changes.");
    }

    private void AddNewIntersection()
    {
        // Asymmetric types can never be part of an intersection, so only offer the others
        List<string> allowed = new List<string>();
        foreach (var t in workingTypes)
            if (!t.asymmetric && !string.IsNullOrWhiteSpace(t.name)) allowed.Add(t.name);

        if (allowed.Count == 0)
        {
            ShowRuleError("An intersection needs at least one edge type that is not asymmetric. " +
                          "Asymmetric types cannot have intersections.");
            return;
        }

        string type1 = allowed[0];
        string type2 = allowed.Count > 1 ? allowed[1] : type1;
        float hue    = (workingIntersections.Count * 0.61f + 0.1f) % 1f;
        Color col    = Color.HSVToRGB(hue, 0.55f, 0.85f);
        workingIntersections.Add(new IntersectionNodeDef("NewIntersection", type1, type2, col));
        RebuildIntersectionRows();
        UpdateStatus("Unsaved changes.");
    }

    private void DeleteIntersection(int index)
    {
        if (index < 0 || index >= workingIntersections.Count) return;
        workingIntersections.RemoveAt(index);
        RebuildIntersectionRows();
        UpdateStatus("Unsaved changes.");
    }

    private void SaveToDisk()
    {
        foreach (var def in workingTypes)
        {
            if (string.IsNullOrWhiteSpace(def.name))
            {
                UpdateStatus("Warning: Cannot save: all edge types must have a name.");
                return;
            }
        }

        foreach (var def in workingIntersections)
        {
            if (string.IsNullOrWhiteSpace(def.name))
            {
                UpdateStatus("Warning: Cannot save: all intersection nodes must have a name.");
                return;
            }
        }

        var conflicts = SettingsService.FindAsymmetricIntersectionDefs(workingTypes, workingIntersections);
        if (conflicts.Count > 0)
        {
            UpdateStatus("Warning: Cannot save: an intersection uses an asymmetric type.");
            ShowRuleError(SettingsService.DescribeAsymmetricIntersectionDefs(conflicts, workingTypes) +
                          "\n\nAsymmetric types cannot have intersections. Change the intersection or untick Asymmetric, then save again.");
            return;
        }

        SettingsService.Current.edgeTypes.Clear();
        SettingsService.Current.edgeTypes.AddRange(workingTypes);
        SettingsService.Current.intersectionNodes.Clear();
        SettingsService.Current.intersectionNodes.AddRange(workingIntersections);
        SettingsService.Save();
        UpdateStatus(GetSettingsFileSummary() + " — Saved.");
    }

    private void ReloadFromDisk()
    {
        SettingsService.Reload();
        RefreshWorkingCopy();
        RebuildRows();
        RebuildIntersectionRows();
        UpdateStatus(GetSettingsFileSummary() + " — Reloaded.");
    }

    private void RefreshWorkingCopy()
    {
        workingTypes.Clear();
        foreach (var def in SettingsService.Current.edgeTypes)
        {
            var copy = new EdgeTypeDef(def.name, def.color);
            copy.asymmetric = def.asymmetric;
            copy.splitting  = def.splitting;
            workingTypes.Add(copy);
        }

        workingIntersections.Clear();
        foreach (var def in SettingsService.Current.intersectionNodes)
            workingIntersections.Add(new IntersectionNodeDef(def.name, def.edgeType1, def.edgeType2, def.color));
    }

    // ---------- asymmetric types: no intersections, ever ----------

    private static string AsymmetricIntersectionMessage(string type) =>
        $"\"{type}\" is asymmetric. Asymmetric types cannot have intersections.";

    private void ShowRuleError(string message)
    {
        PcgLog.Error(PcgLog.Settings, message.Replace("\n\n", " "));
        EditorUtility.DisplayDialog("Not allowed", message, "OK");
    }

    /// <summary>
    /// A type may only become asymmetric while it has no intersections at all: none defined in
    /// these settings, and no crossings in a graph open in the Graph Editor or Debug tab.
    /// </summary>
    private bool CanMakeAsymmetric(string type, out string reason)
    {
        reason = null;

        List<string> defs = new List<string>();
        foreach (var def in workingIntersections)
            if (def.edgeType1 == type || def.edgeType2 == type) defs.Add($"\"{def.name}\"");

        if (defs.Count > 0)
        {
            reason = $"\"{type}\" cannot be asymmetric: it is used by intersection node(s) {string.Join(", ", defs)}.\n\n" +
                     "Asymmetric types cannot have intersections. Remove or change those intersections first.";
            return false;
        }

        foreach (var host in Resources.FindObjectsOfTypeAll<PcgLevelGeneratorWindow>())
        foreach (var panel in host.GraphPanels)
        {
            if (!GraphRules.HasIntersectionsOfType(panel.CurrentGraph, type)) continue;

            reason = $"\"{type}\" cannot be asymmetric: the graph open in the \"{panel.Title}\" tab has intersections with it.\n\n" +
                     "Asymmetric types cannot have intersections. Remove those crossings first.";
            return false;
        }

        return true;
    }

    private void UpdateStatus(string message)
    {
        if (statusLabel != null)
            statusLabel.text = message;
    }

    private string GetSettingsFileSummary() =>
        $"Settings file: {SettingsService.SettingsFilePath}";

}
