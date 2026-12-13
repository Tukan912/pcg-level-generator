using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// Built-in editor icons for buttons. Emoji and many symbol glyphs are missing from the editor
/// font on some machines, so buttons use Unity's own icons and fall back to plain text.
/// </summary>
public static class EditorIcons
{
    public const string Hand   = "ViewToolMove";
    public const string Brush  = "Grid.PaintTool";
    public const string Eraser = "Grid.EraserTool";
    public const string Delete = "TreeEditor.Trash";

    /// <summary>Loads a built-in icon, preferring the dark-skin variant. Returns null when it does not exist.</summary>
    public static Texture2D Find(string iconName)
    {
        Texture2D tex = null;
        if (EditorGUIUtility.isProSkin) tex = EditorGUIUtility.FindTexture("d_" + iconName);
        if (tex == null) tex = EditorGUIUtility.FindTexture(iconName);
        return tex;
    }

    /// <summary>Shows the icon on the button, or the fallback text when the icon is not available.</summary>
    public static void Apply(Button button, string iconName, string fallbackText, string tooltip = null)
    {
        Texture2D tex = Find(iconName);
        if (tex != null)
        {
            button.text = "";
            button.iconImage = Background.FromTexture2D(tex);
        }
        else
        {
            button.text = fallbackText;
        }

        if (!string.IsNullOrEmpty(tooltip)) button.tooltip = tooltip;
    }
}
