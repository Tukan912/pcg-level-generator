using UnityEngine;

[System.Serializable]
public class EdgeTypeDef
{
    public string name;
    public Color  color;
    public bool   asymmetric;
    public bool   splitting;

    public EdgeTypeDef(string name, Color color)
    {
        this.name  = name;
        this.color = color;
    }
}
