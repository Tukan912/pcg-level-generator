using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// One tab of the PCG Level Generator window. Builds its UI into <see cref="Root"/> and gets the
/// window's lifecycle forwarded by the host instead of being an EditorWindow of its own.
/// </summary>
public abstract class PcgPanel
{
    public VisualElement Root { get; } = new VisualElement();

    /// <summary>Text shown on the panel's tab.</summary>
    public abstract string Title { get; }

    protected PcgLevelGeneratorWindow Host { get; private set; }

    /// <summary>True while this panel's tab is the selected one.</summary>
    protected bool IsShown { get; private set; }

    protected PcgPanel()
    {
        Root.style.flexGrow      = 1;
        Root.style.flexDirection = FlexDirection.Column;
    }

    public void Attach(PcgLevelGeneratorWindow host) => Host = host;

    /// <summary>Called once when the window is enabled (opened or after a script reload).</summary>
    public virtual void Enable() { }

    /// <summary>Called when the window is disabled or closed.</summary>
    public virtual void Disable() { }

    /// <summary>Called when the window gains focus while this panel is shown.</summary>
    public virtual void Focus() { }

    public void SetShown(bool shown)
    {
        if (shown == IsShown) return;
        IsShown = shown;
        if (shown) Shown();
        else Hidden();
    }

    /// <summary>Called when this panel's tab becomes the selected one.</summary>
    protected virtual void Shown() { }

    /// <summary>Called when another tab is selected.</summary>
    protected virtual void Hidden() { }

    protected void Notify(string message)
    {
        if (Host != null) Host.ShowNotification(new GUIContent(message));
    }
}
