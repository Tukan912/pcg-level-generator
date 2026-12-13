using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// Colours and small style helpers shared by every tab, so the window looks the same throughout.
/// </summary>
public static class PcgStyles
{
    // Backgrounds, darkest to lightest
    public static readonly Color CanvasBg    = new Color(0.12f, 0.12f, 0.12f, 1f);
    public static readonly Color RootBg      = new Color(0.14f, 0.14f, 0.14f, 1f);
    public static readonly Color SectionBg   = new Color(0.15f, 0.15f, 0.20f, 1f);
    public static readonly Color HeaderBg    = new Color(0.16f, 0.16f, 0.16f, 1f);
    public static readonly Color PanelBg     = new Color(0.18f, 0.18f, 0.18f, 1f);
    public static readonly Color RowBgAlt    = new Color(0.20f, 0.20f, 0.20f, 1f);
    public static readonly Color RowBg       = new Color(0.22f, 0.22f, 0.22f, 1f);
    public static readonly Color ActiveRowBg = new Color(0.22f, 0.32f, 0.45f, 1f);

    // Buttons, by what they do
    public static readonly Color Accent         = new Color(0.25f, 0.25f, 0.40f, 1f);
    public static readonly Color SaveButton     = new Color(0.22f, 0.35f, 0.22f, 1f);
    public static readonly Color LoadButton     = new Color(0.25f, 0.25f, 0.35f, 1f);
    public static readonly Color DeleteButton   = new Color(0.40f, 0.22f, 0.22f, 1f);
    public static readonly Color ResetButton    = new Color(0.40f, 0.25f, 0.25f, 1f);
    public static readonly Color ReloadButton   = new Color(0.30f, 0.25f, 0.20f, 1f);
    public static readonly Color SimulateButton = new Color(0.60f, 0.30f, 0.10f, 1f);
    public static readonly Color RunButton      = new Color(0.20f, 0.50f, 0.20f, 1f);
    public static readonly Color ToolActive     = new Color(0.30f, 0.50f, 0.30f, 1f);
    public static readonly Color ToolInactive   = new Color(0.25f, 0.25f, 0.25f, 1f);

    // Text
    public static readonly Color Text    = Color.white;
    public static readonly Color SubText = new Color(0.75f, 0.75f, 0.75f, 1f);
    public static readonly Color Warning = new Color(1.0f, 0.75f, 0.2f, 1.0f);

    /// <summary>Background colour and white text, nothing else.</summary>
    public static void ColorButton(Button btn, Color bgColor)
    {
        btn.style.backgroundColor = new StyleColor(bgColor);
        btn.style.color           = new StyleColor(Text);
    }

    /// <summary>A fixed-width, rounded button that does not shrink.</summary>
    public static void StyleButton(Button btn, Color bgColor, float width)
    {
        ColorButton(btn, bgColor);
        btn.style.width                   = width;
        btn.style.flexShrink              = 0;
        btn.style.borderTopLeftRadius     = 3;
        btn.style.borderTopRightRadius    = 3;
        btn.style.borderBottomLeftRadius  = 3;
        btn.style.borderBottomRightRadius = 3;
    }

    /// <summary>A small bold column header.</summary>
    public static Label HeaderLabel(string text, float width)
    {
        var label = new Label(text);
        label.style.color                   = new StyleColor(SubText);
        label.style.fontSize                = 10;
        label.style.unityFontStyleAndWeight = FontStyle.Bold;
        label.style.width                   = width;
        return label;
    }

    /// <summary>A horizontal bar with the given padding, as used for toolbars and headers.</summary>
    public static VisualElement Bar(Color bgColor, float paddingX, float paddingY)
    {
        var bar = new VisualElement();
        bar.style.backgroundColor = new StyleColor(bgColor);
        bar.style.paddingLeft     = paddingX;
        bar.style.paddingRight    = paddingX;
        bar.style.paddingTop      = paddingY;
        bar.style.paddingBottom   = paddingY;
        bar.style.flexDirection   = FlexDirection.Row;
        bar.style.alignItems      = Align.Center;
        return bar;
    }
}
