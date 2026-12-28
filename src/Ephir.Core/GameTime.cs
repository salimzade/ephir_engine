namespace Ephir;

/// <summary>Timing information for the current frame.</summary>
/// <param name="DeltaTime">Seconds since the previous frame (clamped to avoid huge steps).</param>
/// <param name="TotalTime">Seconds since the game started.</param>
/// <param name="FrameCount">Number of frames rendered so far.</param>
/// <param name="Fps">Frames per second, averaged over the last second.</param>
public readonly record struct GameTime(float DeltaTime, double TotalTime, long FrameCount, float Fps);
