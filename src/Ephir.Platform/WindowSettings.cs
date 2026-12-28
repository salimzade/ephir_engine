namespace Ephir.Platform;

public sealed record WindowSettings
{
    public string Title { get; init; } = "Ephir";
    public int Width { get; init; } = 1280;
    public int Height { get; init; } = 720;
    public bool Resizable { get; init; } = true;
    public bool VSync { get; init; } = true;
}
