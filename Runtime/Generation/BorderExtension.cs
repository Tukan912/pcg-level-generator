using UnityEngine;

public static class BorderExtension
{
    /// <summary>
    /// Pushes nodes lying on the graph border slightly outside it. A route ending exactly on the
    /// border ends inside its last cell, so the tile builder only sees it entering that cell;
    /// once the endpoint is outside, the edge crosses the border and the cell gets an exit too.
    /// </summary>
    public static void PushBorderNodesOutward(GraphData graphData, float cellSize)
    {
        if (graphData == null || graphData.nodes == null) return;

        float maxX = GenerationDefaults.GridWidth(graphData) * cellSize;
        float maxY = GenerationDefaults.GridHeight(graphData) * cellSize;

        // Disambiguation keeps the nodes it moves BorderInset inside the border, so allow a bit of slack
        float tolerance = CellDisambiguation.BorderInset + 1f;
        float push = cellSize * 0.25f;

        foreach (var node in graphData.nodes)
        {
            if (node == null) continue;

            Vector2 pos = node.position;

            if (Mathf.Abs(pos.x) <= tolerance) pos.x = -push;
            else if (Mathf.Abs(pos.x - maxX) <= tolerance) pos.x = maxX + push;

            if (Mathf.Abs(pos.y) <= tolerance) pos.y = -push;
            else if (Mathf.Abs(pos.y - maxY) <= tolerance) pos.y = maxY + push;

            node.position = pos;
        }
    }
}
