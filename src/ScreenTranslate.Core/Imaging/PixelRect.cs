namespace ScreenTranslate.Core.Imaging;

/// <summary>Axis-aligned rectangle in physical screen pixels.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public double CenterX => X + Width / 2.0;
    public double CenterY => Y + Height / 2.0;

    public static PixelRect FromEdges(int left, int top, int right, int bottom) =>
        new(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));

    public PixelRect Union(PixelRect o) => FromEdges(
        Math.Min(X, o.X), Math.Min(Y, o.Y), Math.Max(Right, o.Right), Math.Max(Bottom, o.Bottom));

    public PixelRect Clamp(int width, int height) => FromEdges(
        Math.Clamp(X, 0, width), Math.Clamp(Y, 0, height),
        Math.Clamp(Right, 0, width), Math.Clamp(Bottom, 0, height));

    public int HorizontalOverlap(PixelRect o) => Math.Max(0, Math.Min(Right, o.Right) - Math.Max(X, o.X));
    public int VerticalOverlap(PixelRect o) => Math.Max(0, Math.Min(Bottom, o.Bottom) - Math.Max(Y, o.Y));

    public bool Overlaps(PixelRect o) => X < o.Right && o.X < Right && Y < o.Bottom && o.Y < Bottom;

    public PixelRect Offset(int dx, int dy) => this with { X = X + dx, Y = Y + dy };

    public bool IsNear(PixelRect o, int tolerance) =>
        Math.Abs(X - o.X) <= tolerance && Math.Abs(Y - o.Y) <= tolerance
        && Math.Abs(Right - o.Right) <= tolerance && Math.Abs(Bottom - o.Bottom) <= tolerance;

    /// <summary>Squared distance from a point, 0 inside.</summary>
    public double DistanceTo((double X, double Y) p)
    {
        double dx = Math.Max(0, Math.Max(X - p.X, p.X - Right)), dy = Math.Max(0, Math.Max(Y - p.Y, p.Y - Bottom));
        return dx * dx + dy * dy;
    }

    public bool Contains(double x, double y) => x >= X && x < Right && y >= Y && y < Bottom;
}
