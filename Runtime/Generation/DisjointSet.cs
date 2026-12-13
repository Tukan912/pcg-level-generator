using System.Collections.Generic;

/// <summary>Union-find over integer ids, with path halving. Ids are added on first use.</summary>
public class DisjointSet
{
    private readonly Dictionary<int, int> parent = new Dictionary<int, int>();

    public void Add(int x)
    {
        if (!parent.ContainsKey(x)) parent[x] = x;
    }

    public bool Contains(int x) => parent.ContainsKey(x);

    public int Find(int x)
    {
        Add(x);
        while (parent[x] != x)
        {
            parent[x] = parent[parent[x]];
            x = parent[x];
        }
        return x;
    }

    public void Union(int a, int b)
    {
        int ra = Find(a);
        int rb = Find(b);
        if (ra != rb) parent[ra] = rb;
    }
}
