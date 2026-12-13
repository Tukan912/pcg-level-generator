using System.Collections.Generic;
using UnityEngine;

[System.Serializable]
public class SettingsData
{
    public List<EdgeTypeDef>         edgeTypes         = new List<EdgeTypeDef>();
    public List<IntersectionNodeDef> intersectionNodes = new List<IntersectionNodeDef>();

    public static SettingsData CreateDefault()
    {
        var data = new SettingsData();
        data.edgeTypes.Add(new EdgeTypeDef("Path",  new Color(0.35f, 0.85f, 0.35f, 1f)));
        data.edgeTypes.Add(new EdgeTypeDef("River", new Color(0.20f, 0.55f, 0.95f, 1f)));
        data.edgeTypes.Add(new EdgeTypeDef("Cliff", new Color(0.80f, 0.45f, 0.25f, 1f)));
        return data;
    }
}
