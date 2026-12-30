using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using DeadlockTools.Core;
using DeadlockTools.Core.Game;
using DeadlockTools.Core.Heroes;
using DeadlockTools.Core.Viewport;
using DeadlockTools.Core.Weapons;
using Microsoft.Extensions.Logging;
using OpenTK.Graphics.OpenGL;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.GraphicsLibraryFramework;
using SkiaSharp;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.IO;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Renderer.Editor;
using ValveResourceFormat.Renderer.Editor.Entities;
using ValveResourceFormat.Renderer.Editor.Selection;
using ValveResourceFormat.Renderer.Editor.ToolRender;
using ValveResourceFormat.Renderer.Materials;
using ValveResourceFormat.Renderer.SceneNodes;
using ValveResourceFormat.CompiledShader;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.ResourceTypes.ModelAnimation;
using ValveResourceFormat.ResourceTypes.ModelAnimation2;

namespace DeadlockTools.Viewport;

/// <summary>How the rendered frames reach the screen.</summary>
public enum ViewportPresentation
{
    /// <summary>Rendered into an off-screen buffer and handed out as <see cref="ViewportFrame"/>s.</summary>
    Offscreen,

    /// <summary>Rendered into a GLFW window that the caller hosts as a native child window.</summary>
    NativeChild,
}

/// <summary>One rendered image, 32-bit BGRA, rows bottom-up as OpenGL reads them. Call <see cref="Release"/> when copied.</summary>
public sealed class ViewportFrame
{
    private readonly HeroViewport owner;

    internal ViewportFrame(HeroViewport owner, byte[] pixels)
    {
        this.owner = owner;
        Pixels = pixels;
    }

    public byte[] Pixels { get; }
    public int Width { get; internal set; }
    public int Height { get; internal set; }
    public int Stride => Width * 4;

    /// <summary>Hands the buffer back to the render thread.</summary>
    public void Release() => owner.ReleaseFrame(this);
}

/// <summary>
/// The hero preview, drawn by ValveResourceFormat's renderer on a thread of its own. Nothing here runs on the
/// caller's thread except queueing: model loading, clip decoding and drawing all happen on the render thread.
/// </summary>
public sealed class HeroViewport : IModelViewport
{
    private const string LightingResource = "DeadlockTools.Viewport.industrial_sunset_puresky.vtex_c";
    private const int Samples = 4;
    private const float FieldOfView = 40f;

    private static readonly Lock GlfwLock = new();
    private static bool bindingsLoaded;

    private readonly GameInstall install;
    private readonly ILogger logger;
    private readonly ConcurrentQueue<Action> commands = new();
    private readonly AutoResetEvent wake = new(false);
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread thread;
    private readonly int maxTextureSize;
    private volatile bool stopping;

    // Render thread state.
    private NativeWindow? window;
    private Package? package;
    private GameFileLoader? loader;
    private RendererContext? rendererContext;
    private GraphicsContext? graphicsContext;
    private Renderer? renderer;
    private TextRenderer? textRenderer;
    private Framebuffer? mainFramebuffer;
    private Framebuffer? outputFramebuffer;
    private ToolsPass? toolsPass;
    private SelectionVisuals? selectionVisuals;
    private readonly ToolGeometry overlayShapes = new();
    private ModelSceneNode? modelNode;
    private SkeletonSceneNode? skeletonNode;
    private HeroDetail? hero;
    private readonly List<(List<DrawCall> List, DrawCall Call)> hiddenCalls = [];
    private readonly List<RenderableMesh> hiddenMeshes = [];
    private IReadOnlyList<WeaponPart> hiddenParts = [];

    /// <summary>Set for a thing cut out of a hero: the only parts of the model that show, and where they are.</summary>
    private IReadOnlyList<WeaponPart>? onlyParts;
    private PartBounds? partBounds;
    private ViewportOptions options = ViewportOptions.Default;
    private (int Width, int Height) size = (0, 0);
    private (int Width, int Height) requestedSize = (640, 480);
    private bool dirty = true;
    private long lastFrame;
    private int lastReportedFrame = -1;
    private bool loop = true;

    // Orbit camera, in game units and degrees. Heroes face +X.
    private Vector3 target;
    private float yaw = 20f;
    private float pitch = 8f;
    private float distance = 200f;
    private float framedDistance = 200f;
    private Vector3 framedTarget;
    private Vector3 framedExtent;

    /// <summary>True until the user moves the camera: a framed camera follows the viewport's shape.</summary>
    private bool framed = true;

    /// <summary>Set when a prop's clip starts, until its first frame is drawn (<see cref="FramePose"/>).</summary>
    private bool framePose;

    /// <summary>
    /// Half the vertical view angle's tangent. VRF's <c>FieldOfView</c> is horizontal at 4:3, and the projection
    /// uses the matching vertical angle at every aspect (Camera.Calculate4By3Fov).
    /// </summary>
    private static readonly float TanHalfVertical = MathF.Tan(FieldOfView * MathF.PI / 360f) / (4f / 3f);

    // Off-screen frames: two buffers, one being drawn while the other is shown.
    private readonly ViewportFrame?[] frames = new ViewportFrame?[2];
    private readonly bool[] framesInUse = new bool[2];
    private readonly Lock frameLock = new();

    private PlaybackState playback = PlaybackState.None;

    public HeroViewport(GameInstall install, ViewportPresentation presentation, ILogger logger)
        : this(install, presentation, logger, int.MaxValue, ThreadPriority.AboveNormal)
    {
    }

    private HeroViewport(GameInstall install, ViewportPresentation presentation, ILogger logger, int maxTextureSize, ThreadPriority priority)
    {
        this.install = install;
        this.logger = logger;
        this.maxTextureSize = maxTextureSize;
        Presentation = presentation;
        thread = new Thread(RenderLoop)
        {
            Name = "Viewport render",
            IsBackground = true,
            Priority = priority,
        };
    }

    /// <summary>
    /// A viewport for <see cref="TakePictureAsync"/> alone. It gives way to everything else the app does, and loads no
    /// more of a texture than a small picture can show: most are 2048 pixels wide, a card is a few hundred.
    /// </summary>
    public static HeroViewport ForPictures(GameInstall install, ILogger logger, int maxTextureSize = 512) =>
        new(install, ViewportPresentation.Offscreen, logger, maxTextureSize, ThreadPriority.BelowNormal);

    public ViewportPresentation Presentation { get; }

    /// <summary>
    /// Sets up GLFW. Call once from the process's main thread before creating a viewport: GLFW initialises there,
    /// as in VRF's own viewer, and windows can then be made on the render threads.
    /// </summary>
    public static void InitializeOnMainThread()
    {
        lock (GlfwLock)
        {
            GLFWProvider.CheckForMainThread = false;
            GLFWProvider.EnsureInitialized();
        }
    }

    public PlaybackState Playback => playback;

    public event EventHandler<PlaybackState>? PlaybackChanged;

    /// <summary>Raised on the render thread with each new image (<see cref="ViewportPresentation.Offscreen"/>).</summary>
    public event EventHandler<ViewportFrame>? FrameReady;

    /// <summary>Raised on the render thread when setting up or drawing fails; the viewport stops drawing.</summary>
    public event EventHandler<Exception>? Failed;

    /// <summary>Completes when the renderer is set up, or faults with the reason it could not be.</summary>
    public Task Ready => ready.Task;

    /// <summary>Starts the render thread. For <see cref="ViewportPresentation.NativeChild"/>, call <see cref="CreateChildWindow"/> first.</summary>
    public void Start()
    {
        if (Presentation == ViewportPresentation.NativeChild && window is null)
        {
            throw new InvalidOperationException("Create the child window before starting a native viewport.");
        }

        thread.Start();
    }

    /// <summary>
    /// Creates the GLFW window as a child of <paramref name="parent"/> and returns its HWND. Call on the thread that
    /// owns <paramref name="parent"/>: Win32 lets only that thread reparent and size the window.
    /// </summary>
    public unsafe nint CreateChildWindow(nint parent)
    {
        window = CreateWindow(visible: false);
        var hwnd = GLFW.GetWin32Window(window.WindowPtr);
        Win32.MakeChild(hwnd, parent);
        window.IsVisible = true;

        // The render thread takes the context over.
        window.Context.MakeNoneCurrent();

        window.MouseDown += e => nativeButtons |= 1 << (int)e.Button;
        window.MouseUp += e => nativeButtons &= ~(1 << (int)e.Button);
        window.MouseMove += OnNativeMouseMove;
        window.MouseWheel += e => Zoom(e.OffsetY);
        return hwnd;
    }

    private int nativeButtons;

    private void OnNativeMouseMove(MouseMoveEventArgs e)
    {
        if ((nativeButtons & (1 << (int)MouseButton.Left)) != 0)
        {
            Orbit(e.DeltaX, e.DeltaY);
        }
        else if ((nativeButtons & ((1 << (int)MouseButton.Middle) | (1 << (int)MouseButton.Right))) != 0)
        {
            Pan(e.DeltaX, e.DeltaY);
        }
    }

    /// <summary>The size to draw at, in pixels (<see cref="ViewportPresentation.Offscreen"/>).</summary>
    public void Resize(int pixelWidth, int pixelHeight) =>
        Post(() =>
        {
            requestedSize = (Math.Max(1, pixelWidth), Math.Max(1, pixelHeight));
            dirty = true;
        });

    public Task LoadAsync(HeroDetail hero, CancellationToken ct) => Invoke(() =>
    {
        if (this.hero is not null)
        {
            throw new InvalidOperationException("This viewport already shows a hero.");
        }

        ct.ThrowIfCancellationRequested();
        LoadModel(hero.Hero.ModelPath ?? throw new InvalidOperationException($"{hero.Hero.Name} has no model."), hero.OnlyParts);
        this.hero = hero;
        distance = framedDistance = FramedDistance();
        ApplyOptions(options);
        dirty = true;
    });

    /// <summary>
    /// From where a picture is taken, as yaw and pitch: a little from the side and above, so a box reads as a box. The
    /// others are for flat pieces that have one side only, such as end caps and ceilings, and turn it away.
    /// </summary>
    private static readonly (float Yaw, float Pitch)[] PictureViews = [(30f, 14f), (210f, 14f), (30f, -40f), (210f, -40f)];

    /// <summary>
    /// Draws one model alone on a clear background and returns it as WebP, or null when nothing of it shows: the
    /// pictures of the Props page, a fifth of their size as PNG. A viewport that takes pictures shows no hero, and holds
    /// on to every model it drew until it is disposed.
    /// </summary>
    /// <param name="clipPath">The clip whose first frame to stand in, or null for the model as it is.</param>
    /// <param name="only">The parts of the model to show. Null: what it shows by default.</param>
    public async Task<byte[]?> TakePictureAsync(string modelPath, string? clipPath, int pixels, CancellationToken ct, IReadOnlyList<WeaponPart>? only = null)
    {
        byte[]? picture = null;
        await Invoke(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (hero is not null)
            {
                throw new InvalidOperationException("This viewport shows a hero.");
            }

            // Textures arrive over several frames otherwise, and this is the only frame.
            rendererContext!.TextureStreaming.Mode = TextureStreamingMode.Immediate;
            requestedSize = (pixels, pixels);
            RemoveModel();
            try
            {
                LoadModel(modelPath, only);
                ApplyOptions(ViewportOptions.Default with { Grid = false, Transparent = true });
                if (clipPath is not null)
                {
                    PlayClip(clipPath);
                    modelNode!.AnimationController.IsPaused = true;
                }

                UseRequestedSize();
                foreach (var view in PictureViews)
                {
                    (yaw, pitch) = view;
                    distance = FittedDistance();
                    lastFrame = 0;
                    RenderScene();
                    if (clipPath is not null)
                    {
                        FramePose();
                        RenderScene();
                    }

                    if (FramePixels(pixels))
                    {
                        RenderScene();
                        picture = Encode(pixels, pixels, SKEncodedImageFormat.Webp, 90);
                        break;
                    }
                }
            }
            finally
            {
                RemoveModel();
            }
        }).ConfigureAwait(false);
        return picture;
    }

    public Task PlayAsync(string clipPath, CancellationToken ct) => Invoke(() =>
    {
        ct.ThrowIfCancellationRequested();
        PlayClip(clipPath);
    });

    public Task ShowRestPoseAsync(CancellationToken ct) => Invoke(() =>
    {
        ct.ThrowIfCancellationRequested();
        if (modelNode is null)
        {
            throw new InvalidOperationException("Load a hero before showing its rest pose.");
        }

        modelNode.SetAnimation(null);
        playback = playback with { ClipPath = null };
        dirty = true;
        ReportPlayback(force: true);
    });

    public void SetPlaying(bool playing) => Post(() =>
    {
        if (modelNode?.AnimationController is not { } controller)
        {
            return;
        }

        if (playing && controller.ActiveAnimation is { } animation)
        {
            // A clip that ran to its end without looping holds itself paused, apart from the controller: setting its
            // time lets it move again. From the end it starts over.
            var ended = !loop && controller.Frame >= animation.FrameCount - 1;
            controller.SetAnimationProperties(animation.Name, time: ended ? 0f : TimeInCycle(controller, animation));
        }

        controller.IsPaused = !playing;
        ReportPlayback(force: true);
    });

    public void SeekFrame(int frame) => Post(() =>
    {
        if (modelNode?.AnimationController is { ActiveAnimation: not null } controller)
        {
            controller.Frame = Math.Clamp(frame, 0, Math.Max(0, controller.ActiveAnimation.FrameCount - 1));
            dirty = true;
            ReportPlayback(force: true);
        }
    });

    public void SetSpeed(float speed) => Post(() =>
    {
        if (modelNode is not null)
        {
            modelNode.AnimationController.FrametimeMultiplier = Math.Clamp(speed, 0.05f, 4f);
            ReportPlayback(force: true);
        }
    });

    public void SetLoop(bool loop) => Post(() =>
    {
        this.loop = loop;
        if (modelNode?.AnimationController is not { } controller)
        {
            return;
        }

        // The controller's own flag is only read when a clip starts, so the clip that is playing is told as well.
        controller.Looping = loop;
        if (controller.ActiveAnimation is { } animation)
        {
            // The clip's time runs on over every loop: bring it back into one cycle, or turning the loop off would
            // jump to the last frame at once. A clip that had stopped at its end plays on.
            var resume = loop && controller.ActiveClipFinished;
            var paused = controller.IsPaused && !resume;
            controller.SetAnimationProperties(animation.Name, time: TimeInCycle(controller, animation), looping: loop);
            controller.IsPaused = paused;
        }

        ReportPlayback(force: true);
    });

    private static float TimeInCycle(AnimationController controller, AnimationBase animation) =>
        controller.Time - animation.GetCyclePosition(controller.Time).Cycle * animation.CycleDuration;

    public void SetOptions(ViewportOptions options) => Post(() => ApplyOptions(options));

    public void ResetCamera() => Post(() =>
    {
        yaw = 20f;
        pitch = 8f;
        framed = true;
        distance = framedDistance = FramedDistance();
        target = framedTarget;
        dirty = true;
    });

    public void Orbit(float dx, float dy) => Post(() =>
    {
        yaw -= dx * 0.4f;
        pitch = Math.Clamp(pitch + dy * 0.4f, -85f, 85f);
        framed = false;
        dirty = true;
    });

    public void Pan(float dx, float dy) => Post(() =>
    {
        if (renderer is null)
        {
            return;
        }

        // Move the target in the camera's plane, scaled so the hero follows the pointer.
        var scale = distance * TanHalfVertical * 2f / Math.Max(1, size.Height);
        target += (-renderer.Camera.Right * dx + renderer.Camera.Up * dy) * scale;
        framed = false;
        dirty = true;
    });

    public void Zoom(float notches) => Post(() =>
    {
        distance = Math.Clamp(distance * MathF.Pow(0.85f, notches), framedDistance * 0.1f, framedDistance * 6f);
        framed = false;
        dirty = true;
    });

    private void Post(Action action)
    {
        commands.Enqueue(action);
        wake.Set();
    }

    private Task Invoke(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try
            {
                action();
                done.SetResult();
            }
            catch (Exception e)
            {
                done.SetException(e);
            }
        });
        return done.Task;
    }

    private static readonly TimeSpan OffscreenFrameInterval = TimeSpan.FromSeconds(1.0 / 60);
    private long framesDrawn;
    private readonly FrameTimer frameTimer = new();

    /// <summary>Frames drawn since the viewport started, to measure the frame rate.</summary>
    public long FramesDrawn => Interlocked.Read(ref framesDrawn);

    private void RenderLoop()
    {
        try
        {
            SetUp();
            ready.SetResult();
        }
        catch (Exception e)
        {
            logger.LogError(e, "The viewport could not start");
            ready.TrySetException(e);
            Failed?.Invoke(this, e);
            FailPendingCommands(e);
            return;
        }

        try
        {
            while (!stopping)
            {
                while (commands.TryDequeue(out var command))
                {
                    command();
                }

                if (stopping)
                {
                    break;
                }

                // The scene is set up when the hero loads; there is nothing to draw before that.
                var animating = modelNode is { AnimationController: { IsPaused: false, ActiveAnimation: not null } };
                if (hero is null || (!animating && !dirty && !SizeChanged()))
                {
                    lastFrame = 0;
                    wake.WaitOne(250);
                    continue;
                }

                // Off-screen frames have no swap chain to wait on: hold them to the display rate.
                if (Presentation == ViewportPresentation.Offscreen && lastFrame != 0)
                {
                    var since = Stopwatch.GetElapsedTime(lastFrame);
                    if (since < OffscreenFrameInterval)
                    {
                        frameTimer.Start(OffscreenFrameInterval - since);
                        WaitHandle.WaitAny([frameTimer, wake]);
                        continue;
                    }
                }

                if (DrawFrame())
                {
                    Interlocked.Increment(ref framesDrawn);
                }
                else
                {
                    // Nothing to draw into yet (zero size or no free buffer); try again shortly.
                    wake.WaitOne(8);
                }
            }
        }
        catch (Exception e)
        {
            logger.LogError(e, "The viewport stopped drawing");
            Failed?.Invoke(this, e);
            FailPendingCommands(e);
        }
        finally
        {
            TearDown();
        }
    }

    private void FailPendingCommands(Exception e)
    {
        // Commands are closures that complete their own tasks; run them so callers do not wait forever. Each one
        // touches state that no longer works, which throws into its own task.
        while (commands.TryDequeue(out var command))
        {
            try
            {
                command();
            }
            catch (Exception)
            {
                // Ignored: the command's task already carries its failure.
            }
        }

        _ = e;
    }

    private void SetUp()
    {
        if (Presentation == ViewportPresentation.Offscreen)
        {
            window = CreateWindow(visible: false);
        }

        package = new Package();
        package.Read(install.PakDirPath);
        loader = new GameFileLoader(package, install.PakDirPath, logger);

        rendererContext = new RendererContext(loader, logger) { FieldOfView = FieldOfView, MaxTextureSize = maxTextureSize };
        graphicsContext = rendererContext.Device.CreateContext(new GlfwSurface(window!.Context));
        graphicsContext.Begin();

        if (Presentation == ViewportPresentation.NativeChild)
        {
            window.Context.SwapInterval = 1;
        }

        lock (GlfwLock)
        {
            if (!bindingsLoaded)
            {
                GL.LoadBindings(new GLFWBindingsContext());
                bindingsLoaded = true;
            }
        }

        GLEnvironment.Initialize(logger);
        GLEnvironment.SetDefaultRenderState();

        renderer = new Renderer(rendererContext);
        textRenderer = new TextRenderer(rendererContext, renderer.Camera);
        textRenderer.Load();
        renderer.Postprocess.Load(Samples);

        mainFramebuffer = Framebuffer.Prepare("Main", 4, 4, Samples, ImageFormat.RGBA16161616F, ImageFormat.D32FS8);
        mainFramebuffer.Initialize();
        outputFramebuffer = Framebuffer.Prepare("Output", 4, 4, 0, ImageFormat.RGBA8888, null);
        outputFramebuffer.Initialize();

        renderer.Initialize();
        renderer.MainFramebuffer = mainFramebuffer;
        renderer.LoadRendererResources();

        using (var stream = typeof(HeroViewport).Assembly.GetManifestResourceStream(LightingResource)
            ?? throw new InvalidOperationException($"{LightingResource} is missing from the build."))
        using (var ibl = new Resource { FileName = "vrf_default_cubemap.vtex_c" })
        {
            ibl.Read(stream);
            Renderer.LoadDefaultLighting(renderer.Scene, ibl);
        }

        var entityVisuals = new HammerEntityVisuals(loader, logger);
        selectionVisuals = new SelectionVisuals(new SelectionSet(), entityVisuals, new ToolsVisibility(), rendererContext);
        toolsPass = new ToolsPass(rendererContext, mainFramebuffer);
    }

    private static NativeWindow CreateWindow(bool visible)
    {
        var settings = new NativeWindowSettings
        {
            APIVersion = GLEnvironment.RequiredVersion,
            Flags = ContextFlags.ForwardCompatible,
            Profile = ContextProfile.Core,
            RedBits = 8,
            GreenBits = 8,
            BlueBits = 8,
            AlphaBits = 0,
            DepthBits = 0,
            StencilBits = 0,
            StartFocused = false,
            StartVisible = visible,
            ClientSize = new(4, 4),
            AutoLoadBindings = false,
            AutoIconify = false,
            WindowBorder = WindowBorder.Hidden,
            WindowState = WindowState.Normal,
            Title = "Deadlock Tools viewport",
        };

        lock (GlfwLock)
        {
            // Window creation is serialised, as VRF's NativeWindowFactory does.
            var created = new NativeWindow(settings);
            unsafe
            {
                GLFW.SetWindowAttrib(created.WindowPtr, WindowAttribute.FocusOnShow, false);
            }

            return created;
        }
    }

    private void LoadModel(string modelPath, IReadOnlyList<WeaponPart>? only)
    {
        using var resource = loader!.LoadFileCompiled(modelPath)
            ?? throw new FileNotFoundException($"{modelPath} is not in the game files.", modelPath);
        if (resource.DataBlock is not Model model)
        {
            throw new InvalidDataException($"{modelPath} is not a model.");
        }

        var scene = renderer!.Scene;
        modelNode = new ModelSceneNode(scene, model);
        // The full model at every size, as it is exported. Left alone, the renderer swaps in the game's simpler ones when the
        // model is small on screen, and those are not in the list of weapon parts.
        modelNode.SetOverrideLod(0);
        // A model whose parts are all off by default shows them all, as its export does. A thing cut out of a hero may be
        // among the parts that are off.
        onlyParts = only;
        partBounds = only is null ? null : PartBounds.Read(model, only, path => loader.LoadFileCompiled(path)?.DataBlock as Mesh);
        if (only is not null || modelNode.RenderableMeshes.Count == 0)
        {
            modelNode.SetActiveMeshGroups(modelNode.GetMeshGroups());
        }

        scene.Add(modelNode, true);
        skeletonNode = new SkeletonSceneNode(scene, modelNode.AnimationController.Pose, SkeletonToShow(model), model.Attachments);
        scene.Add(skeletonNode, true);

        foreach (var s in renderer.Scenes)
        {
            s.Initialize();
        }

        HideParts([]);
        FrameCamera();
        rendererContext!.ShaderLoader.LinkLoadedShaders();
    }

    /// <summary>The model's skeleton; of a thing cut out of a hero, only the bones it hangs on.</summary>
    private Skeleton SkeletonToShow(Model model)
    {
        if (partBounds is null)
        {
            return model.Skeleton;
        }

        // Read again: the model's own one moves the clips and stays whole.
        var skeleton = Skeleton.FromModelData(model.Data);
        foreach (var root in skeleton.Roots)
        {
            Prune(root);
        }

        return skeleton;

        bool Prune(Bone bone)
        {
            bone.Children.RemoveAll(child => !Prune(child));
            return bone.Children.Count > 0 || partBounds.Bones.Contains(bone.Index);
        }
    }

    private void RemoveModel()
    {
        foreach (var node in new SceneNode?[] { skeletonNode, modelNode })
        {
            if (node is not null)
            {
                renderer!.Scene.Remove(node, dynamic: true);
                node.Delete();
            }
        }

        skeletonNode = null;
        modelNode = null;
        hiddenCalls.Clear();
        hiddenMeshes.Clear();
        hiddenParts = [];
        onlyParts = null;
        partBounds = null;
    }

    private void FrameCamera()
    {
        var (center, extent) = ShownBox();
        framedTarget = center;
        framedExtent = extent * 1.1f;
        framed = true;
        target = framedTarget;
        distance = framedDistance = FramedDistance();
    }

    /// <summary>The middle and the size of what shows, in the pose the model has now.</summary>
    private (Vector3 Center, Vector3 Size) ShownBox() =>
        partBounds?.Now(modelNode!.AnimationController) is { } box ? ((box.Min + box.Max) / 2, box.Max - box.Min) : (modelNode!.BoundingBox.Center, modelNode.BoundingBox.Size);

    /// <summary>
    /// Frames the model where its clip has put it: a creature that flies leaves the box it has at rest. The renderer
    /// moves the box with the pose, so this works once a frame of the clip has been drawn.
    /// </summary>
    private void FramePose()
    {
        framedTarget = ShownBox().Center;
        target = framedTarget;
        // The moved box is roomy, so the box at rest usually says better how large the model is. A thing in a hero's hands
        // keeps moving through the clip and needs room for that.
        const float swing = 1.3f;
        distance = framedDistance = partBounds is not null ? FittedDistance() * swing : Math.Min(FittedDistance(), FittedDistance(modelNode!.LocalBoundingBox.Size));
        dirty = true;
    }

    /// <summary>
    /// Brings the camera in until what the last picture shows fills it: a model's box is often much larger than what
    /// is drawn of it. False when the picture is empty.
    /// </summary>
    private bool FramePixels(int pixels)
    {
        const float filled = 0.88f;
        var rows = new byte[pixels * pixels * 4];
        ReadInto(rows, pixels, pixels);
        var (left, right, bottom, top) = (pixels, -1, pixels, -1);
        for (var i = 0; i < pixels * pixels; i++)
        {
            if (rows[(i * 4) + 3] > 24)
            {
                var (x, y) = (i % pixels, i / pixels);
                (left, right, bottom, top) = (Math.Min(left, x), Math.Max(right, x), Math.Min(bottom, y), Math.Max(top, y));
            }
        }

        if (right < 0)
        {
            return false;
        }

        var perPixel = distance * TanHalfVertical * 2f / pixels;
        var camera = renderer!.Camera;
        target += ((camera.Right * ((left + right + 1 - pixels) / 2f)) + (camera.Up * ((bottom + top + 1 - pixels) / 2f))) * perPixel;
        distance *= Math.Max(right - left + 1, top - bottom + 1) / (pixels * filled);
        return true;
    }

    /// <summary>How far back the camera must stand to see the whole hero, in the viewport's current shape.</summary>
    private float FramedDistance()
    {
        if (hero is { Hero.Kind: not AssetKind.Hero })
        {
            return FittedDistance();
        }

        var aspect = size.Height > 0 ? (float)size.Width / size.Height : 4f / 3f;
        var tanHalfHorizontal = TanHalfVertical * aspect;
        // The camera looks across the hero at a slight angle: fit the larger ground extent across, the height up.
        var across = Math.Max(framedExtent.X, framedExtent.Y);
        var depth = Math.Min(framedExtent.X, framedExtent.Y);
        return Math.Max(framedExtent.Z * 0.5f / TanHalfVertical, across * 0.5f / tanHalfHorizontal) + depth * 0.5f;
    }

    /// <summary>
    /// How far back the camera must stand, in the direction it looks now, to have every corner of the model's box in
    /// view. Props come in every shape; <see cref="FramedDistance"/> allows for a standing hero's.
    /// </summary>
    private float FittedDistance(Vector3? boxSize = null)
    {
        const float margin = 0.94f;
        var tanVertical = TanHalfVertical * margin;
        var tanHorizontal = tanVertical * (size.Height > 0 ? (float)size.Width / size.Height : 4f / 3f);
        var back = CameraDirection();
        var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitZ, back));
        var up = Vector3.Cross(back, right);
        var half = (boxSize ?? ShownBox().Size) / 2;
        var needed = 1f;
        for (var corner = 0; corner < 8; corner++)
        {
            var at = half * new Vector3((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1);
            var aside = Math.Max(MathF.Abs(Vector3.Dot(at, right)) / tanHorizontal, MathF.Abs(Vector3.Dot(at, up)) / tanVertical);
            needed = Math.Max(needed, aside + Vector3.Dot(at, back));
        }

        return needed;
    }

    private void PlayClip(string clipPath)
    {
        if (modelNode is null)
        {
            throw new InvalidOperationException("Load a hero before playing a clip.");
        }

        if (!modelNode.Animations.ContainsKey(clipPath))
        {
            using var resource = loader!.LoadFileCompiled(clipPath)
                ?? throw new FileNotFoundException($"{clipPath} is not in the game files.", clipPath);
            if (resource.DataBlock is not AnimationClip clip)
            {
                throw new InvalidDataException($"{clipPath} is not an animation clip.");
            }

            modelNode.LoadAnimationClip(clip);
        }

        var animation = modelNode.Animations.TryGetValue(clipPath, out var byPath)
            ? byPath
            : modelNode.Animations.Values.LastOrDefault(a => clipPath.StartsWith(a.Name, StringComparison.OrdinalIgnoreCase)
                || a.Name.StartsWith(clipPath, StringComparison.OrdinalIgnoreCase));
        if (animation is null)
        {
            throw new InvalidDataException($"{clipPath} loaded but the renderer lists it under another name.");
        }

        modelNode.AnimationController.Looping = loop;
        modelNode.SetAnimation(animation);
        modelNode.AnimationController.IsPaused = false;
        modelNode.AnimationController.Frame = 0;
        playback = playback with { ClipPath = clipPath };
        framePose = framed && hero is { Hero.Kind: not AssetKind.Hero };
        dirty = true;
        ReportPlayback(force: true);
    }

    private void ApplyOptions(ViewportOptions value)
    {
        options = value;
        if (renderer is null)
        {
            return;
        }

        renderer.IsWireframe = value.Wireframe;

        // Transparent: no 2D sky and a clear with zero alpha, so empty pixels stay empty through post-processing
        // (which keeps alpha) and the page behind the viewport shows through. Studio: the renderer's background.
        var transparent = value.Transparent && Presentation == ViewportPresentation.Offscreen;
        renderer.Skybox2D = transparent ? null : renderer.BaseBackground;
        mainFramebuffer!.ClearColor = transparent ? new OpenTK.Mathematics.Color4(0f, 0f, 0f, 0f) : OpenTK.Mathematics.Color4.Black;

        var mode = value.Textures ? "Default" : "Diffuse";
        renderer.Settings.RenderMode = RenderModes.GetShaderId(mode);
        renderer.Postprocess.Enabled = renderer.Settings.RenderMode == 0;
        foreach (var node in renderer.Scenes.SelectMany(static s => s.AllNodes))
        {
            node.SetRenderMode(mode);
        }

        if (skeletonNode is not null)
        {
            skeletonNode.ShowBones = value.Skeleton;
        }

        HideParts([.. value.Weapon ? [] : hero?.Weapon.Parts ?? [], .. value.HeldItems ? [] : hero?.HeldItems ?? []]);
        dirty = true;
    }

    /// <summary>Hides these parts of the hero and shows all others again; of a thing cut out of one, only its own.</summary>
    private void HideParts(IReadOnlyList<WeaponPart> parts)
    {
        var first = onlyParts is not null && hiddenMeshes.Count == 0 && hiddenCalls.Count == 0;
        if (modelNode is null || (parts.SequenceEqual(hiddenParts) && !first))
        {
            return;
        }

        foreach (var (list, call) in hiddenCalls)
        {
            list.Add(call);
        }

        modelNode.RenderableMeshes.AddRange(hiddenMeshes);
        hiddenCalls.Clear();
        hiddenMeshes.Clear();
        hiddenParts = parts;
        dirty = true;
        if (parts.Count == 0 && onlyParts is null)
        {
            return;
        }

        foreach (var mesh in modelNode.RenderableMeshes.ToList())
        {
            var calls = mesh.DrawCalls.ToList();
            var hidden = calls.Where(call => IsOneOf(parts, mesh.Name, call.Material.Material.Name) || (onlyParts is not null && !IsOneOf(onlyParts, mesh.Name, call.Material.Material.Name))).ToList();
            if (hidden.Count == 0)
            {
                continue;
            }

            // A whole mesh leaves the visible list, as a body group switch does; a section inside a mesh
            // loses its draw calls.
            if (hidden.Count == calls.Count)
            {
                modelNode.RenderableMeshes.Remove(mesh);
                hiddenMeshes.Add(mesh);
                continue;
            }

            foreach (var list in new[] { mesh.DrawCallsOpaque, mesh.DrawCallsOverlay, mesh.DrawCallsBlended })
            {
                foreach (var call in list.Where(hidden.Contains).ToList())
                {
                    list.Remove(call);
                    hiddenCalls.Add((list, call));
                }
            }
        }

        logger.LogInformation("Hidden: {Meshes} meshes and {Sections} sections; parts {Parts}", hiddenMeshes.Count, hiddenCalls.Count, string.Join(", ", parts));
    }

    /// <summary>The renderer names meshes <c>models/.../haze.vmdl_c:haze_gun_l</c>; the parts by what follows the colon.</summary>
    private static bool IsOneOf(IReadOnlyList<WeaponPart> parts, string meshName, string? materialName) =>
        parts.Any(part =>
            string.Equals(part.Mesh, meshName[(meshName.LastIndexOf(':') + 1)..], StringComparison.OrdinalIgnoreCase)
            && (part.Material is null || SameMaterial(part.Material, materialName)));

    /// <summary>Weapon parts name materials by file name (<c>haze_v2_gun</c>); the renderer by path.</summary>
    private static bool SameMaterial(string a, string? b) =>
        b is not null && string.Equals(MaterialLeaf(a), MaterialLeaf(b), StringComparison.OrdinalIgnoreCase);

    private static string MaterialLeaf(string path)
    {
        var leaf = path.Replace('\\', '/');
        leaf = leaf[(leaf.LastIndexOf('/') + 1)..];
        if (leaf.EndsWith(GameFileLoader.CompiledFileSuffix, StringComparison.OrdinalIgnoreCase))
        {
            leaf = leaf[..^GameFileLoader.CompiledFileSuffix.Length];
        }

        return leaf.EndsWith(".vmat", StringComparison.OrdinalIgnoreCase) ? leaf[..^5] : leaf;
    }

    private bool SizeChanged()
    {
        var wanted = Presentation == ViewportPresentation.NativeChild ? NativeClientSize() : requestedSize;
        return wanted != size;
    }

    private (int, int) NativeClientSize() =>
        window is null ? (0, 0) : Win32.ClientSize(NativeHandle());

    private unsafe nint NativeHandle() => GLFW.GetWin32Window(window!.WindowPtr);

    private bool DrawFrame()
    {
        var wanted = Presentation == ViewportPresentation.NativeChild ? NativeClientSize() : requestedSize;
        if (wanted.Item1 <= 0 || wanted.Item2 <= 0)
        {
            return false;
        }

        UseRequestedSize();
        ViewportFrame? frame = null;
        if (Presentation == ViewportPresentation.Offscreen)
        {
            frame = TakeFreeFrame();
            if (frame is null)
            {
                return false;
            }
        }

        RenderScene();
        if (frame is not null)
        {
            ReadInto(frame.Pixels, frame.Width, frame.Height);
            FrameReady?.Invoke(this, frame);
        }
        else
        {
            window!.Context.SwapBuffers();
        }

        dirty = false;
        if (framePose)
        {
            framePose = false;
            FramePose();
        }

        ReportPlayback(force: false);
        return true;
    }

    private void UseRequestedSize()
    {
        var wanted = Presentation == ViewportPresentation.NativeChild ? NativeClientSize() : requestedSize;
        if (wanted == size)
        {
            return;
        }

        size = wanted;
        mainFramebuffer!.Resize(size.Width, size.Height);
        outputFramebuffer!.Resize(size.Width, size.Height);
        renderer!.Camera.SetViewportSize(size.Width, size.Height);
        if (framed && modelNode is not null)
        {
            distance = framedDistance = FramedDistance();
        }
    }

    /// <summary>Draws the scene into <see cref="outputFramebuffer"/>, or the child window's back buffer.</summary>
    private void RenderScene()
    {
        var now = Stopwatch.GetTimestamp();
        var timestep = lastFrame == 0 ? 0f : MathF.Min(0.1f, (float)Stopwatch.GetElapsedTime(lastFrame, now).TotalSeconds);
        lastFrame = now;

        PlaceCamera();

        var camera = renderer!.Camera;
        renderer.Update(new Scene.UpdateContext { Camera = camera, TextRenderer = textRenderer!, Timestep = timestep });

        var renderContext = new Scene.RenderContext
        {
            Camera = camera,
            Framebuffer = mainFramebuffer!,
            Textures = renderer.Textures,
            Scene = renderer.Scene,
        };
        renderer.Render(renderContext);

        toolsPass!.ShowGrid = options.Grid && !options.Transparent;
        renderer.ForceResolveSceneDepth = toolsPass.ShowGrid;
        var target = Presentation == ViewportPresentation.NativeChild ? Framebuffer.GLDefaultFramebuffer : outputFramebuffer!;
        toolsPass.Render(renderer, target, selectionVisuals!, overlayShapes, textRenderer!);
        textRenderer!.Render(camera, renderer.ResolvedSceneDepth);
    }

    private byte[] Encode(int width, int height, SKEncodedImageFormat format, int quality)
    {
        var rows = new byte[width * height * 4];
        ReadInto(rows, width, height);
        // OpenGL's first row is the bottom one.
        var stride = width * 4;
        var line = new byte[stride];
        for (var (top, bottom) = (0, height - 1); top < bottom; top++, bottom--)
        {
            System.Buffer.BlockCopy(rows, top * stride, line, 0, stride);
            System.Buffer.BlockCopy(rows, bottom * stride, rows, top * stride, stride);
            System.Buffer.BlockCopy(line, 0, rows, bottom * stride, stride);
        }

        using var image = SKImage.FromPixelCopy(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul), rows, stride);
        using var data = image.Encode(format, quality);
        return data.ToArray();
    }

    private void PlaceCamera()
    {
        var camera = renderer!.Camera;
        camera.SetLocation(target + CameraDirection() * distance);
        camera.LookAt(target);
    }

    /// <summary>From what the camera looks at towards the camera.</summary>
    private Vector3 CameraDirection()
    {
        var (yawRad, pitchRad) = (yaw * MathF.PI / 180f, pitch * MathF.PI / 180f);
        return new Vector3(MathF.Cos(pitchRad) * MathF.Cos(yawRad), MathF.Cos(pitchRad) * MathF.Sin(yawRad), MathF.Sin(pitchRad));
    }

    private ViewportFrame? TakeFreeFrame()
    {
        lock (frameLock)
        {
            for (var i = 0; i < frames.Length; i++)
            {
                if (framesInUse[i])
                {
                    continue;
                }

                var bytes = size.Width * size.Height * 4;
                if (frames[i] is null || frames[i]!.Pixels.Length != bytes)
                {
                    frames[i] = new ViewportFrame(this, new byte[bytes]);
                }

                frames[i]!.Width = size.Width;
                frames[i]!.Height = size.Height;
                framesInUse[i] = true;
                return frames[i];
            }

            return null;
        }
    }

    internal void ReleaseFrame(ViewportFrame frame)
    {
        lock (frameLock)
        {
            var index = Array.IndexOf(frames, frame);
            if (index >= 0)
            {
                framesInUse[index] = false;
            }
        }

        wake.Set();
    }

    private unsafe void ReadInto(byte[] target, int width, int height)
    {
        outputFramebuffer!.Bind(FramebufferTarget.ReadFramebuffer);
        GL.PixelStore(PixelStoreParameter.PackAlignment, 4);
        fixed (byte* pixels = target)
        {
            GL.ReadPixels(0, 0, width, height, PixelFormat.Bgra, PixelType.UnsignedByte, (IntPtr)pixels);
        }
    }

    private void ReportPlayback(bool force)
    {
        var controller = modelNode?.AnimationController;
        var animation = controller?.ActiveAnimation;
        var frame = animation is null ? 0 : controller!.Frame;
        var playing = controller is { IsPaused: false } && animation is not null;
        // A clip that stops at its end changes to paused without moving to another frame.
        if (!force && frame == lastReportedFrame && playing == playback.Playing)
        {
            return;
        }

        lastReportedFrame = frame;
        playback = new PlaybackState(
            playback.ClipPath,
            frame,
            animation?.FrameCount ?? 0,
            animation?.Fps ?? 0,
            Playing: playing,
            Loop: loop,
            Speed: controller?.FrametimeMultiplier ?? 1);
        PlaybackChanged?.Invoke(this, playback);
    }

    private void TearDown()
    {
        try
        {
            selectionVisuals = null;
            toolsPass = null;
            renderer?.Dispose();
            rendererContext?.Dispose();
            graphicsContext?.End();
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "The viewport did not release everything");
        }

        loader?.Dispose();
        package?.Dispose();
    }

    /// <summary>Stops the render thread and releases the renderer. The child window goes with the host that owns it.</summary>
    public void Dispose()
    {
        stopping = true;
        wake.Set();
        if (thread.IsAlive)
        {
            thread.Join(TimeSpan.FromSeconds(5));
        }

        if (window is not null)
        {
            lock (GlfwLock)
            {
                window.Dispose();
            }

            window = null;
        }

        wake.Dispose();
        frameTimer.Dispose();
    }

    private sealed class GlfwSurface(IGLFWGraphicsContext context) : IGraphicsSurface
    {
        public void Begin() => context.MakeCurrent();

        public void End() => context.MakeNoneCurrent();
    }
}
