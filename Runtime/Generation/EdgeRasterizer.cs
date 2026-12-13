using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Exact (continuous) clipping of a segment against the cell grid, Liang-Barsky style.
/// The single source of truth for which cells an edge occupies: the tile builder
/// (SimpleTileGenerator) and edge separation (CellDisambiguation) have to agree on it,
/// otherwise one separates edges based on different data than the other later draws.
/// Coordinates are given in cell units (position / cellSize).
/// </summary>
public static class EdgeRasterizer
{
    [System.Flags]
    public enum Dir { None = 0, North = 1, East = 2, South = 4, West = 8 }

    public struct CellHit
    {
        public int cx;
        public int cy;
        public Dir enter;
        public Dir exit;
    }

    private struct TraversedCell
    {
        public int cx;
        public int cy;
        public float tEnter;
        public Dir enterDir;
        public Dir exitDir;
    }

    public static Dir Opposite(Dir d)
    {
        if (d == Dir.North) return Dir.South;
        if (d == Dir.South) return Dir.North;
        if (d == Dir.East) return Dir.West;
        if (d == Dir.West) return Dir.East;
        return Dir.None;
    }

    /// <summary>
    /// Returns the cells crossed by the segment in order along it, with their entry and exit
    /// faces. Where the segment jumps diagonally between cells, the cell in between is added
    /// so the result stays 4-connected.
    /// </summary>
    public static List<CellHit> Trace(Vector2 p0, Vector2 p1, int width, int height)
    {
        List<CellHit> result = new List<CellHit>();
        if (width <= 0 || height <= 0) return result;

        int minCX = Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(p0.x, p1.x)), 0, width - 1);
        int maxCX = Mathf.Clamp(Mathf.FloorToInt(Mathf.Max(p0.x, p1.x)), 0, width - 1);
        int minCY = Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(p0.y, p1.y)), 0, height - 1);
        int maxCY = Mathf.Clamp(Mathf.FloorToInt(Mathf.Max(p0.y, p1.y)), 0, height - 1);

        float dx = p1.x - p0.x;
        float dy = p1.y - p0.y;

        List<TraversedCell> traversed = new List<TraversedCell>();

        for (int cy = minCY; cy <= maxCY; cy++)
        {
            for (int cx = minCX; cx <= maxCX; cx++)
            {
                float tEnter = 0f;
                float tExit = 1f;
                Dir enterDir = Dir.None;
                Dir exitDir = Dir.None;
                bool miss = false;

                // 1. Left side of the cell (West): gx = cx
                if (dx > 0.0001f)
                {
                    float t = (cx - p0.x) / dx;
                    if (t > tEnter) { tEnter = t; enterDir = Dir.West; }
                }
                else if (dx < -0.0001f)
                {
                    float t = (cx - p0.x) / dx;
                    if (t < tExit) { tExit = t; exitDir = Dir.West; }
                }
                else if (p0.x < cx || p0.x > cx + 1) miss = true;

                // 2. Right side of the cell (East): gx = cx + 1
                if (dx > 0.0001f)
                {
                    float t = (cx + 1 - p0.x) / dx;
                    if (t < tExit) { tExit = t; exitDir = Dir.East; }
                }
                else if (dx < -0.0001f)
                {
                    float t = (cx + 1 - p0.x) / dx;
                    if (t > tEnter) { tEnter = t; enterDir = Dir.East; }
                }

                // 3. Bottom side of the cell (South): gy = cy
                if (dy > 0.0001f)
                {
                    float t = (cy - p0.y) / dy;
                    if (t > tEnter) { tEnter = t; enterDir = Dir.South; }
                }
                else if (dy < -0.0001f)
                {
                    float t = (cy - p0.y) / dy;
                    if (t < tExit) { tExit = t; exitDir = Dir.South; }
                }
                else if (p0.y < cy || p0.y > cy + 1) miss = true;

                // 4. Top side of the cell (North): gy = cy + 1
                if (dy > 0.0001f)
                {
                    float t = (cy + 1 - p0.y) / dy;
                    if (t < tExit) { tExit = t; exitDir = Dir.North; }
                }
                else if (dy < -0.0001f)
                {
                    float t = (cy + 1 - p0.y) / dy;
                    if (t > tEnter) { tEnter = t; enterDir = Dir.North; }
                }

                if (miss || tEnter > tExit || tExit < 0f || tEnter > 1f) continue;
                float actualEnter = Mathf.Max(0f, tEnter);
                float actualExit = Mathf.Min(1f, tExit);
                if (actualExit - actualEnter < 0.001f) continue;

                traversed.Add(new TraversedCell
                {
                    cx = cx,
                    cy = cy,
                    tEnter = actualEnter,
                    enterDir = (tEnter > 0.0001f) ? enterDir : Dir.None,
                    exitDir = (tExit < 0.9999f) ? exitDir : Dir.None
                });
            }
        }

        if (traversed.Count == 0) return result;

        // Order along the ray from p0 to p1
        traversed.Sort((a, b) => a.tEnter.CompareTo(b.tEnter));

        for (int i = 0; i < traversed.Count; i++)
        {
            var tc = traversed[i];

            // 4-connectivity: a diagonal jump is closed with the cell in between - the one whose
            // centre lies closer to the segment
            if (i > 0)
            {
                var prev = traversed[i - 1];
                if (Mathf.Abs(tc.cx - prev.cx) == 1 && Mathf.Abs(tc.cy - prev.cy) == 1)
                {
                    int midX = tc.cx;
                    int midY = prev.cy;
                    if (DistanceToLine(new Vector2(prev.cx + 0.5f, tc.cy + 0.5f), p0, p1) <
                        DistanceToLine(new Vector2(tc.cx + 0.5f, prev.cy + 0.5f), p0, p1))
                    {
                        midX = prev.cx;
                        midY = tc.cy;
                    }

                    if (midX >= 0 && midX < width && midY >= 0 && midY < height)
                    {
                        result.Add(new CellHit { cx = midX, cy = midY });
                    }
                }
            }

            Dir enter = tc.enterDir;
            Dir exit = tc.exitDir;

            // Segment entirely inside one cell: take the direction from the dominant axis
            if (enter == Dir.None && exit == Dir.None && traversed.Count == 1)
            {
                if (Mathf.Abs(dx) >= Mathf.Abs(dy)) exit = (dx >= 0f) ? Dir.East : Dir.West;
                else exit = (dy >= 0f) ? Dir.North : Dir.South;
                enter = Opposite(exit);
            }

            result.Add(new CellHit { cx = tc.cx, cy = tc.cy, enter = enter, exit = exit });
        }

        // The faces between consecutive cells are taken from their order. Computed per cell they
        // could disagree when the segment passes right next to a grid corner (exit to the north,
        // but the next cell lies to the west).
        List<CellHit> path = new List<CellHit>();
        foreach (var hit in result)
        {
            if (path.Count > 0 && path[path.Count - 1].cx == hit.cx && path[path.Count - 1].cy == hit.cy) continue;
            path.Add(hit);
        }
        for (int i = 0; i < path.Count; i++)
        {
            CellHit h = path[i];
            if (i > 0)
            {
                Dir toPrev = DirBetween(h, path[i - 1]);
                if (toPrev != Dir.None) h.enter = toPrev;
            }
            if (i < path.Count - 1)
            {
                Dir toNext = DirBetween(h, path[i + 1]);
                if (toNext != Dir.None) h.exit = toNext;
            }
            path[i] = h;
        }

        return path;
    }

    private static Dir DirBetween(CellHit a, CellHit b)
    {
        int dx = b.cx - a.cx, dy = b.cy - a.cy;
        if (dx == 1 && dy == 0) return Dir.East;
        if (dx == -1 && dy == 0) return Dir.West;
        if (dx == 0 && dy == 1) return Dir.North;
        if (dx == 0 && dy == -1) return Dir.South;
        return Dir.None;
    }

    private static float DistanceToLine(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float len = ab.magnitude;
        if (len < 0.0001f) return Vector2.Distance(p, a);
        return Mathf.Abs(ab.x * (p.y - a.y) - ab.y * (p.x - a.x)) / len;
    }

    /// <summary>
    /// Just the cells occupied by a segment given in world units (divided by cellSize here).
    /// </summary>
    public static HashSet<Vector2Int> TraceCells(Vector2 a, Vector2 b, float cellSize, int width, int height)
    {
        HashSet<Vector2Int> cells = new HashSet<Vector2Int>();
        foreach (var hit in Trace(a / cellSize, b / cellSize, width, height))
        {
            cells.Add(new Vector2Int(hit.cx, hit.cy));
        }
        return cells;
    }
}
