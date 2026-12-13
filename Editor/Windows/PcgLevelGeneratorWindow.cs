using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// The tool's single editor window: a tab bar over the Graph Editor, Debug, Settings and Prefab
/// Generator panels. Panels are created once and kept alive while hidden, so switching tabs keeps
/// a loaded graph or a half-run simulation.
/// </summary>
public class PcgLevelGeneratorWindow : EditorWindow
{
    private const string LastTabPrefKey = "PcgLevelGenerator.LastTab";

    [SerializeField] private int activeTab = -1;

    private readonly List<PcgPanel> panels = new List<PcgPanel>();
    private readonly List<ToolbarToggle> tabs = new List<ToolbarToggle>();

    private GraphEditorPanel graphEditor;
    private DebugPanel debug;

    [MenuItem("Tools/PCG Level Generator")]
    public static void OpenWindow()
    {
        var window = GetWindow<PcgLevelGeneratorWindow>();
        window.titleContent = new GUIContent("PCG Level Generator");
        window.minSize = new Vector2(620f, 420f);
    }

    /// <summary>The panels that show a graph, for checks made from the Settings tab.</summary>
    public IEnumerable<GraphPanelBase> GraphPanels
    {
        get
        {
            if (graphEditor != null) yield return graphEditor;
            if (debug != null) yield return debug;
        }
    }

    private void OnEnable()
    {
        graphEditor = new GraphEditorPanel();
        debug = new DebugPanel();

        panels.Clear();
        panels.Add(graphEditor);
        panels.Add(debug);
        panels.Add(new SettingsPanel());
        panels.Add(new PrefabGeneratorPanel());

        rootVisualElement.Clear();
        rootVisualElement.style.flexDirection = FlexDirection.Column;
        rootVisualElement.style.backgroundColor = new StyleColor(PcgStyles.RootBg);

        var tabBar = new Toolbar();
        tabBar.style.backgroundColor = new StyleColor(PcgStyles.HeaderBg);
        tabBar.style.height = 26;
        rootVisualElement.Add(tabBar);

        var content = new VisualElement();
        content.style.flexGrow = 1;
        rootVisualElement.Add(content);

        tabs.Clear();
        for (int i = 0; i < panels.Count; i++)
        {
            int index = i;
            PcgPanel panel = panels[i];
            panel.Attach(this);

            var tab = new ToolbarToggle { text = panel.Title };
            tab.style.flexGrow = 1;
            tab.style.unityTextAlign = TextAnchor.MiddleCenter;
            tab.style.unityFontStyleAndWeight = FontStyle.Bold;
            tab.style.color = new StyleColor(PcgStyles.Text);
            tab.RegisterValueChangedCallback(evt =>
            {
                // A tab cannot be switched off by clicking it again
                if (evt.newValue) SelectTab(index);
                else if (index == activeTab) tab.SetValueWithoutNotify(true);
            });
            tabBar.Add(tab);
            tabs.Add(tab);

            panel.Root.style.display = DisplayStyle.None;
            content.Add(panel.Root);
            panel.Enable();
        }

        int start = (activeTab >= 0) ? activeTab : EditorPrefs.GetInt(LastTabPrefKey, 0);
        activeTab = -1;
        SelectTab(Mathf.Clamp(start, 0, panels.Count - 1));
    }

    private void OnDisable()
    {
        foreach (var panel in panels)
        {
            panel.SetShown(false);
            panel.Disable();
        }
    }

    private void OnFocus()
    {
        if (activeTab >= 0 && activeTab < panels.Count) panels[activeTab].Focus();
    }

    private void SelectTab(int index)
    {
        if (index == activeTab) return;

        if (activeTab >= 0 && activeTab < panels.Count)
        {
            panels[activeTab].Root.style.display = DisplayStyle.None;
            panels[activeTab].SetShown(false);
        }

        activeTab = index;
        EditorPrefs.SetInt(LastTabPrefKey, index);

        for (int i = 0; i < tabs.Count; i++)
        {
            tabs[i].SetValueWithoutNotify(i == index);
            tabs[i].style.backgroundColor = new StyleColor(i == index ? PcgStyles.Accent : PcgStyles.RowBgAlt);
        }

        panels[index].Root.style.display = DisplayStyle.Flex;
        panels[index].SetShown(true);
    }
}
