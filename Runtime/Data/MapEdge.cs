[System.Serializable]
public class MapEdge
{
    public int fromNodeId;
    public int toNodeId;
    public string edgeType;
    public BankSide bankSide = BankSide.None;
}
