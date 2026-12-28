using DeadlockTools.Core.Heroes;

namespace DeadlockTools.Core.Viewport;

/// <summary>What the viewport toolbar switches on and off.</summary>
/// <param name="Textures">Off shows the shading without colour textures.</param>
/// <param name="Weapon">Off hides the meshes and sections <see cref="HeroDetail.Weapon"/> names.</param>
/// <param name="HeldItems">Off hides the meshes and sections <see cref="HeroDetail.HeldItems"/> names.</param>
/// <param name="Transparent">
/// No background and no grid: empty pixels keep zero alpha, so the page behind shows through. Frames are then
/// premultiplied BGRA. Only for off-screen frames; a native window has nothing behind it.
/// </param>
public sealed record ViewportOptions(bool Grid, bool Wireframe, bool Skeleton, bool Textures, bool Weapon, bool HeldItems = true, bool Transparent = false)
{
    public static ViewportOptions Default { get; } = new(Grid: true, Wireframe: false, Skeleton: false, Textures: true, Weapon: true);
}

/// <summary>How the hero screen shows its viewport.</summary>
public enum ViewportStyle
{
    /// <summary>The hero alone over the page and its art: no background, grid or frame.</summary>
    Minimal,

    /// <summary>A framed viewport with the renderer's background and a floor grid.</summary>
    Studio,
}

/// <summary>The clip the viewport plays and where it is in it.</summary>
/// <param name="Frame">Zero-based frame shown, from 0 to <c>FrameCount - 1</c>.</param>
public sealed record PlaybackState(string? ClipPath, int Frame, int FrameCount, float Fps, bool Playing, bool Loop, float Speed)
{
    public static PlaybackState None { get; } = new(null, 0, 0, 0, Playing: false, Loop: true, Speed: 1);
}

/// <summary>
/// The 3D preview of one hero, drawn by the game's own renderer. Every call returns at once: the work happens on
/// the viewport's render thread, never on the caller's.
/// </summary>
public interface IModelViewport : IDisposable
{
    /// <summary>Loads the hero's model in its bind pose. A viewport shows one hero: call this once.</summary>
    Task LoadAsync(HeroDetail hero, CancellationToken ct);

    /// <summary>Decodes the clip the first time, then plays it from its first frame.</summary>
    Task PlayAsync(string clipPath, CancellationToken ct);

    /// <summary>Stops the clip and shows the model in its bind pose, an A pose for nearly every hero, until a clip plays.</summary>
    Task ShowRestPoseAsync(CancellationToken ct);

    /// <summary>Plays or pauses. Playing a clip that stopped at its end starts it over.</summary>
    void SetPlaying(bool playing);

    void SeekFrame(int frame);

    void SetSpeed(float speed);

    /// <summary>
    /// Whether clips start over at their end, from now on and for every clip played later. Off lets the current round
    /// finish and holds the last frame; on again sets a clip that had stopped there going.
    /// </summary>
    void SetLoop(bool loop);

    void SetOptions(ViewportOptions options);

    /// <summary>Frames the whole hero from the front.</summary>
    void ResetCamera();

    /// <summary>Turns the camera around the hero. Deltas are in pixels the pointer moved.</summary>
    void Orbit(float dx, float dy);

    /// <summary>Moves the camera and its target sideways, in pixels the pointer moved.</summary>
    void Pan(float dx, float dy);

    /// <summary>Moves the camera closer (positive) or further, in wheel notches.</summary>
    void Zoom(float notches);

    PlaybackState Playback { get; }

    /// <summary>Raised on the render thread when <see cref="Playback"/> changes frame, clip or state.</summary>
    event EventHandler<PlaybackState>? PlaybackChanged;
}
