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
}
