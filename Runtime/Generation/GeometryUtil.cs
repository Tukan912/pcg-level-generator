using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 2D geometry shared by the editor and the generation stages.
/// </summary>
public static class GeometryUtil
{
    /// <summary>Below this the two segments count as parallel and never intersect.</summary>
    public const float ParallelEpsilon = 0.0001f;

    /// <summary>
    /// Intersection of segments p1-p2 and p3-p4. With <paramref name="endMargin"/> 0 the ends are
    /// included (a touch counts); with a margin, a hit within that fraction of either segment's
    /// length from one of its ends is ignored. The margin is relative to each segment's length.
    /// </summary>
    public static bool SegmentIntersection(Vector2 p1, Vector2 p2, Vector2 p3, Vector2 p4, float endMargin,
                                           out Vector2 intersection, float parallelEpsilon = ParallelEpsilon)
    {
        intersection = Vector2.zero;

        float d = (p2.x - p1.x) * (p4.y - p3.y) - (p2.y - p1.y) * (p4.x - p3.x);
        if (d == 0f || Mathf.Abs(d) < parallelEpsilon) return false;

        float u = ((p3.x - p1.x) * (p4.y - p3.y) - (p3.y - p1.y) * (p4.x - p3.x)) / d;
        float v = ((p3.x - p1.x) * (p2.y - p1.y) - (p3.y - p1.y) * (p2.x - p1.x)) / d;

        bool hit = (endMargin > 0f)
            ? u > endMargin && u < 1f - endMargin && v > endMargin && v < 1f - endMargin
            : u >= 0f && u <= 1f && v >= 0f && v <= 1f;
        if (!hit) return false;

        intersection = p1 + u * (p2 - p1);
        return true;
    }

    public static bool SegmentsIntersect(Vector2 p1, Vector2 p2, Vector2 p3, Vector2 p4, float endMargin = 0f)
    {
        return SegmentIntersection(p1, p2, p3, p4, endMargin, out _);
    }

    public static Vector2 ClosestPointOnSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float sqrLen = ab.sqrMagnitude;
        if (sqrLen < 0.0001f) return a;
        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / sqrLen);
        return a + t * ab;
    }

    public static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        return Vector2.Distance(p, ClosestPointOnSegment(p, a, b));
    }

    /// <summary>Even-odd point-in-polygon test.</summary>
    public static bool PointInPolygon(Vector2 p, IReadOnlyList<Vector2> poly)
    {
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            if ((poly[i].y > p.y) != (poly[j].y > p.y) &&
                p.x < (poly[j].x - poly[i].x) * (p.y - poly[i].y) / (poly[j].y - poly[i].y) + poly[i].x)
                inside = !inside;
        }
        return inside;
    }

    /// <summary>The grid cell containing a world position.</summary>
    public static Vector2Int CellOf(Vector2 pos, float cellSize)
    {
        return new Vector2Int(Mathf.FloorToInt(pos.x / cellSize), Mathf.FloorToInt(pos.y / cellSize));
    }
}
