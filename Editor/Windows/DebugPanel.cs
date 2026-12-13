using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using System.Collections.Generic;

public class DebugPanel : GraphPanelBase
{
    private SimpleTileSetSO selectedTileSet;
    private Button simulateBtn;
    private Button simulateAllBtn;
    private Button exportBtn;

    // The map made by the last Build Tiles, for Export Map
    private GameObject builtMap;

    // Stages run by SimulateGraph, in order (LevelPipeline); the graph is ready for Build Tiles after the last one
    private bool IsSimulationComplete => simulationStage >= LevelPipeline.StageCount;

    private static string[] StageNames => LevelPipeline.StageNames;

    private Label stageLabel;

    public override string Title => "Debug";

    protected override void CreateTopPanel()
    {
        var topPanel = PcgStyles.Bar(PcgStyles.PanelBg, 10, 8);

        var loadBtn = new Button(LoadGraphFromFile) { text = "Load Graph" };
        loadBtn.style.width = 120;
        PcgStyles.ColorButton(loadBtn, PcgStyles.LoadButton);
        topPanel.Add(loadBtn);

        var resetBtn = new Button(ResetGraph) { text = "Reset" };
        resetBtn.style.width = 100;
        PcgStyles.ColorButton(resetBtn, PcgStyles.ResetButton);
        resetBtn.style.marginLeft = 8;
        topPanel.Add(resetBtn);

        var spacer = new VisualElement();
        spacer.style.flexGrow = 1;
        topPanel.Add(spacer);

        simulateBtn = new Button(SimulateGraph) { text = "Simulate" };
        simulateBtn.style.width = 120;
        PcgStyles.ColorButton(simulateBtn, PcgStyles.SimulateButton);
        topPanel.Add(simulateBtn);

        var tileSetField = new UnityEditor.UIElements.ObjectField("Tile Set:")
        {
            objectType = typeof(SimpleTileSetSO),
            value = selectedTileSet
        };
        tileSetField.style.width = 220;
        tileSetField.RegisterValueChangedCallback(evt => selectedTileSet = evt.newValue as SimpleTileSetSO);
        topPanel.Add(tileSetField);

        var buildBtn = new Button(() => {
            if (graphData == null || selectedTileSet == null)
            {
                PcgLog.Error(Title, "Load a graph and assign a tile set first.");
                return;
            }

            // Pass the panel's cell size and the tile set's spacing
            float spacing = selectedTileSet.worldTileSpacing > 0f ? selectedTileSet.worldTileSpacing : 1f;
            builtMap = SimpleTileGenerator.Generate(graphData, selectedTileSet, CellSize, spacing);
            RefreshExportButton();
        })
        { text = "Build Tiles" };
        PcgStyles.ColorButton(buildBtn, PcgStyles.RunButton);
        topPanel.Add(buildBtn);

        exportBtn = new Button(ExportMap) { text = "Export Map" };
        exportBtn.tooltip = "Save the map made by Build Tiles as a prefab, e.g. to use it as a fixed level in PcgLevelManager.";
        exportBtn.style.marginLeft = 4;
        PcgStyles.ColorButton(exportBtn, PcgStyles.LoadButton);
        topPanel.Add(exportBtn);

        simulateAllBtn = new Button(SimulateAll) { text = "Simulate All" };
        simulateAllBtn.style.width = 120;
        PcgStyles.ColorButton(simulateAllBtn, PcgStyles.RunButton);
        simulateAllBtn.style.marginLeft = 8;
        topPanel.Add(simulateAllBtn);

        stageLabel = new Label();
        stageLabel.style.color = new StyleColor(PcgStyles.SubText);
        stageLabel.style.marginLeft = 10;
        stageLabel.style.minWidth = 170;
        topPanel.Add(stageLabel);

        Root.Add(topPanel);
        RefreshSimulationButtons();
        RefreshExportButton();
    }

    protected override void Shown()
    {
        RefreshExportButton();
    }

    public override void Focus()
    {
        RefreshExportButton();
    }

    /// <summary>The map made by the last Build Tiles, or one already in the open scene.</summary>
    private GameObject FindBuiltMap()
    {
        if (builtMap == null)
        {
            PcgMap map = Object.FindAnyObjectByType<PcgMap>();
            if (map != null) builtMap = map.gameObject;
        }
        return builtMap;
    }

    private void RefreshExportButton()
    {
        exportBtn?.SetEnabled(FindBuiltMap() != null);
    }

    /// <summary>Saves the built map as a prefab asset the user picks a path for.</summary>
    private void ExportMap()
    {
        GameObject map = FindBuiltMap();
        if (map == null)
        {
            PcgLog.Error(Title, "Nothing to export: press Build Tiles first.");
            RefreshExportButton();
            return;
        }

        string defaultName = !string.IsNullOrEmpty(loadedFilePath)
            ? System.IO.Path.GetFileNameWithoutExtension(loadedFilePath) + "_map"
            : "GeneratedMap";
        string path = EditorUtility.SaveFilePanelInProject("Export Map", defaultName, "prefab",
            "Save the built map as a prefab");
        if (string.IsNullOrEmpty(path)) return;

        GameObject prefab = PcgMapExporter.SaveAsPrefab(map, path);
        if (prefab == null)
        {
            PcgLog.Error(Title, $"Could not save the map to {path}.");
            return;
        }

        PcgLog.Info(Title, $"Map exported to {path}.");
        Notify("Map exported");
        EditorGUIUtility.PingObject(prefab);
    }

    protected override void OnSimulationReset()
    {
        RefreshSimulationButtons();
    }

    private void RefreshSimulationButtons()
    {
        // Re-running stages on an already transformed graph breaks it, so both buttons stay off until Reset/Load
        simulateBtn?.SetEnabled(!IsSimulationComplete);
        simulateAllBtn?.SetEnabled(!IsSimulationComplete);

        if (stageLabel == null) return;
        if (IsSimulationComplete)
            stageLabel.text = "Simulation complete";
        else if (simulationStage == 0)
            stageLabel.text = $"Next: step 1/{StageNames.Length} - {StageNames[0]}";
        else
            stageLabel.text = $"Done: step {simulationStage}/{StageNames.Length} - {StageNames[simulationStage - 1]}";
    }

    private void SimulateGraph() => RunStage(false);

    private void RunStage(bool quiet)
    {
        if (graphData == null || graphData.nodes.Count == 0) return;
        if (IsSimulationComplete)
        {
            PcgLog.Info(Title, "Simulation already complete. Press Reset to run it again.");
            return;
        }

        if (!quiet)
            PcgLog.Info(Title, $"Step {simulationStage + 1}/{StageNames.Length}: {StageNames[simulationStage]}");

        // Suggested widths of splitting types come from the tile set picked in this window
        Dictionary<string, int> widths = (selectedTileSet != null) ? selectedTileSet.GetSuggestedWidths() : null;
        if (selectedTileSet == null && (simulationStage == 2 || simulationStage == 4))
            PcgLog.Info(Title, "No tile set selected - using default widths for splitting types.");

        LevelPipeline.RunStage(simulationStage, graphData, CellSize, widths, ref voronoi);

        EditorUtility.SetDirty(graphData);
        canvas.MarkDirtyRepaint();
        simulationStage++;
        RefreshSimulationButtons();

        if (!quiet && IsSimulationComplete) LogSimulationComplete();
    }

    private void LogSimulationComplete()
    {
        PcgLog.Info(Title, "Simulation complete. Use Build Tiles to generate the level, or Reset to start over.");
    }

    private void SimulateAll()
    {
        if (graphData == null || graphData.nodes.Count == 0) return;

        if (IsSimulationComplete)
        {
            PcgLog.Info(Title, "Simulation already complete. Press Reset to run it again.");
            return;
        }

        // Continue from the current stage: earlier stages have already transformed the graph
        while (!IsSimulationComplete)
        {
            RunStage(true);
        }

        LogSimulationComplete();
    }
}
