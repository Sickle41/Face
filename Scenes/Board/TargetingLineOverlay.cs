using Godot;

namespace WarmachineClient.Scenes.Board;

/// <summary>
/// Draws the specific line-of-sight line found by an attack's targeting check, so the LOS check can be
/// visually confirmed rather than taken on faith.
/// </summary>
public partial class TargetingLineOverlay : Node2D
{
    private bool _visible;
    private Vector2 _fromWorld;
    private Vector2 _toWorld;

    public void ShowLine(Vector2 fromWorld, Vector2 toWorld)
    {
        _fromWorld = fromWorld;
        _toWorld = toWorld;
        _visible = true;
        QueueRedraw();
    }

    public void Clear()
    {
        _visible = false;
        QueueRedraw();
    }

    public override void _Draw()
    {
        if (!_visible)
        {
            return;
        }

        var fromPixel = _fromWorld * Board.PixelsPerUnit;
        var toPixel = _toWorld * Board.PixelsPerUnit;

        DrawLine(fromPixel, toPixel, Colors.LightGreen, 2f);
        DrawCircle(fromPixel, 4f, Colors.LightGreen);
        DrawCircle(toPixel, 4f, Colors.LightGreen);
    }
}
