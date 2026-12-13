using UnityEngine;

[System.Serializable]
public class IntersectionNodeDef
{
    public string name;
    public string edgeType1;
    public string edgeType2;
    public Color color;

    public IntersectionNodeDef(string name, string edgeType1, string edgeType2, Color color)
    {
        this.name     = name;
        this.edgeType1 = edgeType1;
        this.edgeType2 = edgeType2;
        this.color    = color;
    }

    public bool MatchesCrossing(string typeA, string typeB)
    {
        return (edgeType1 == typeA && edgeType2 == typeB) ||
               (edgeType1 == typeB && edgeType2 == typeA);
    }
}
