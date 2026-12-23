using System;
using Godot;

namespace WarmachineClient.Rules;

public static class Geometry
{
    public static bool SegmentIntersectsCircle(Vector2 a, Vector2 b, Vector2 center, float radius)
    {
        var ab = b - a;
        var lengthSq = ab.LengthSquared();
        var t = lengthSq > 0f ? Mathf.Clamp(ab.Dot(center - a) / lengthSq, 0f, 1f) : 0f;
        var closest = a + ab * t;

        return (closest - center).LengthSquared() <= radius * radius;
    }

    /// <summary>
    /// Length of the portion of segment a-b that lies within the circle, 0 if the segment never enters it.
    /// </summary>
    public static float SegmentIntersectionLengthCircle(Vector2 a, Vector2 b, Vector2 center, float radius)
    {
        var d = b - a;
        var lengthSq = d.LengthSquared();
        if (lengthSq <= 0f)
        {
            return 0f;
        }

        var f = a - center;
        var bCoef = 2f * d.Dot(f);
        var cCoef = f.LengthSquared() - radius * radius;
        var discriminant = bCoef * bCoef - 4f * lengthSq * cCoef;

        if (discriminant < 0f)
        {
            return 0f;
        }

        var sqrtDiscriminant = Mathf.Sqrt(discriminant);
        var t1 = (-bCoef - sqrtDiscriminant) / (2f * lengthSq);
        var t2 = (-bCoef + sqrtDiscriminant) / (2f * lengthSq);

        var clippedT1 = Mathf.Clamp(t1, 0f, 1f);
        var clippedT2 = Mathf.Clamp(t2, 0f, 1f);

        return clippedT2 > clippedT1 ? (clippedT2 - clippedT1) * Mathf.Sqrt(lengthSq) : 0f;
    }

    public static bool SegmentIntersectsRect(Vector2 a, Vector2 b, Vector2 center, float halfWidth, float halfHeight)
    {
        var topLeft = new Vector2(center.X - halfWidth, center.Y - halfHeight);
        var bottomRight = new Vector2(center.X + halfWidth, center.Y + halfHeight);
        var topRight = new Vector2(bottomRight.X, topLeft.Y);
        var bottomLeft = new Vector2(topLeft.X, bottomRight.Y);

        if (IsPointInRect(a, topLeft, bottomRight) || IsPointInRect(b, topLeft, bottomRight))
        {
            return true;
        }

        return SegmentsIntersect(a, b, topLeft, topRight) ||
               SegmentsIntersect(a, b, topRight, bottomRight) ||
               SegmentsIntersect(a, b, bottomRight, bottomLeft) ||
               SegmentsIntersect(a, b, bottomLeft, topLeft);
    }

    /// <summary>
    /// Length of the portion of segment a-b that lies within the axis-aligned rect, 0 if it never enters
    /// it, via the standard Liang-Barsky parametric clip.
    /// </summary>
    public static float SegmentIntersectionLengthRect(Vector2 a, Vector2 b, Vector2 center, float halfWidth, float halfHeight)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var xMin = center.X - halfWidth;
        var xMax = center.X + halfWidth;
        var yMin = center.Y - halfHeight;
        var yMax = center.Y + halfHeight;

        Span<float> p = stackalloc float[] { -dx, dx, -dy, dy };
        Span<float> q = stackalloc float[] { a.X - xMin, xMax - a.X, a.Y - yMin, yMax - a.Y };

        var t0 = 0f;
        var t1 = 1f;

        for (var i = 0; i < 4; i++)
        {
            if (Mathf.IsZeroApprox(p[i]))
            {
                if (q[i] < 0f)
                {
                    return 0f;
                }

                continue;
            }

            var r = q[i] / p[i];
            if (p[i] < 0f)
            {
                if (r > t1)
                {
                    return 0f;
                }

                if (r > t0)
                {
                    t0 = r;
                }
            }
            else
            {
                if (r < t0)
                {
                    return 0f;
                }

                if (r < t1)
                {
                    t1 = r;
                }
            }
        }

        if (t0 > t1)
        {
            return 0f;
        }

        var segmentLength = Mathf.Sqrt(dx * dx + dy * dy);
        return (t1 - t0) * segmentLength;
    }

    /// <summary>True if the inner circle lies entirely within the outer circle.</summary>
    public static bool CircleFullyInsideCircle(Vector2 innerCenter, float innerRadius, Vector2 outerCenter, float outerRadius)
    {
        var centerDistance = (innerCenter - outerCenter).Length();
        return centerDistance + innerRadius <= outerRadius;
    }

    /// <summary>True if the circle lies entirely within the axis-aligned rect.</summary>
    public static bool CircleFullyInsideRect(Vector2 center, float radius, Vector2 rectCenter, float halfWidth, float halfHeight)
    {
        return center.X - radius >= rectCenter.X - halfWidth &&
               center.X + radius <= rectCenter.X + halfWidth &&
               center.Y - radius >= rectCenter.Y - halfHeight &&
               center.Y + radius <= rectCenter.Y + halfHeight;
    }

    public static bool IsPointInCircle(Vector2 point, Vector2 center, float radius) =>
        (point - center).LengthSquared() <= radius * radius;

    public static bool IsPointInRect(Vector2 point, Vector2 center, float halfWidth, float halfHeight) =>
        point.X >= center.X - halfWidth && point.X <= center.X + halfWidth &&
        point.Y >= center.Y - halfHeight && point.Y <= center.Y + halfHeight;

    private static bool IsPointInRect(Vector2 p, Vector2 topLeft, Vector2 bottomRight) =>
        p.X >= topLeft.X && p.X <= bottomRight.X && p.Y >= topLeft.Y && p.Y <= bottomRight.Y;

    private static bool SegmentsIntersect(Vector2 p1, Vector2 p2, Vector2 p3, Vector2 p4)
    {
        var d1 = Cross(p4 - p3, p1 - p3);
        var d2 = Cross(p4 - p3, p2 - p3);
        var d3 = Cross(p2 - p1, p3 - p1);
        var d4 = Cross(p2 - p1, p4 - p1);

        return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) &&
               ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
    }

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
}
