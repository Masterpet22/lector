namespace NebulaReader.Services;

/// <summary>Decides whether a selection drag may scroll the library.</summary>
public sealed class LibraryDragScrollGesture
{
    public const double TravelThreshold = 24;
    public const double EdgeWidth = 64;

    private double _originY;

    public void Begin(double y) => _originY = y;

    public (int Direction, TimeSpan Interval) Update(double y, double height, double deltaX)
    {
        if (height <= 0 || Math.Abs(y - _originY) < TravelThreshold ||
            Math.Abs(y - _originY) <= Math.Abs(deltaX))
            return (0, TimeSpan.Zero);

        var edge = Math.Min(EdgeWidth, height / 3);
        var direction = y < edge && y < _originY ? -1
            : y > height - edge && y > _originY ? 1 : 0;
        if (direction == 0) return (0, TimeSpan.Zero);

        var penetration = direction < 0 ? (edge - y) / edge : (y - height + edge) / edge;
        var milliseconds = 180 - 130 * Math.Clamp(penetration, 0, 1);
        return (direction, TimeSpan.FromMilliseconds(milliseconds));
    }
}
