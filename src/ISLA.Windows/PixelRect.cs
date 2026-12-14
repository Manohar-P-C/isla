namespace ISLA.Windows;

/// <summary>
/// Represents an integer physical-pixel rectangle in virtual desktop coordinates.
/// </summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;

    public bool Contains(int px, int py) =>
        px >= X && px < Right && py >= Y && py < Bottom;
}
