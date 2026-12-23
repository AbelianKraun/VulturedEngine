using System.Numerics;
using Silk.NET.GLFW;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using GlfwMonitor = Silk.NET.GLFW.Monitor;

namespace Vultured;

/// <summary>
/// The application's own window. Requests wait for <see cref="Flush"/>, between two frames, so a frame keeps one size.
/// Fullscreen goes to GLFW directly: Silk.NET's window state cannot choose a display mode or cover a display without a border.
/// </summary>
internal sealed unsafe class DesktopWindow : IWindowBackend, IDisposable
{
    private readonly IWindow _window;
    private readonly Renderer _renderer;
    private readonly Glfw _glfw = GlfwProvider.GLFW.Value;
    private readonly WindowHandle* _handle;
    private readonly bool _decorated;
    private readonly List<nint> _monitors = [];
    private Display[] _displays = [];
    // Kept apart from the monitors, whose memory GLFW frees when one is unplugged.
    private Vector2D<int>[] _origins = [];
    private WindowRequest _applied;
    /// <summary>The display a fullscreen window covers.</summary>
    private int _covered;
    private Vector2D<int> _windowedPosition;
    private Vector2 _size;
    private bool _applying;

    public DesktopWindow(IWindow window, Renderer renderer, ApplicationOptions options)
    {
        _window = window;
        _renderer = renderer;
        _handle = (WindowHandle*)(window.Native?.Glfw ?? throw new PlatformNotSupportedException("The window backend is not GLFW."));
        _decorated = !options.Borderless;
        Request = _applied = new() { Title = options.Title, Resolution = new(options.Width, options.Height), VSync = options.VSync };
        ReadDisplays();
        window.Resize += OnResize;
    }

    public WindowRequest Request { get; set; }
    public WindowMode Mode => _applied.Mode;

    /// <summary>The framebuffer, or its last size while the window is minimized.</summary>
    public Vector2 Size
    {
        get
        {
            var size = _window.FramebufferSize;
            return size.X > 0 && size.Y > 0 ? _size = new(size.X, size.Y) : _size;
        }
    }

    public IReadOnlyList<Display> Displays => _displays;
    public Display Display => _displays[_applied.Mode == WindowMode.Windowed ? DisplayUnderWindow() : _covered];
    public void Quit() => _window.Close();

    /// <summary>Applies the last request, and brings a fullscreen window back when its display is gone.</summary>
    public void Flush()
    {
        var plugged = MonitorsChanged();
        if (!plugged && ReferenceEquals(Request, _applied)) return;
        _applying = true;
        try
        {
            // A display in exclusive mode reports that mode, not the desktop's.
            if (plugged || _applied.Mode != WindowMode.Exclusive) ReadDisplays();
            var next = Request;
            if (plugged && next.Display >= _displays.Length) next = next with { Display = WindowRequest.CurrentDisplay };
            if (next.Title != _applied.Title) _window.Title = next.Title;
            if (next.VSync != _applied.VSync) _renderer.VSync = next.VSync;
            if (next.MinimumSize != _applied.MinimumSize)
                _glfw.SetWindowSizeLimits(_handle, Limit(next.MinimumSize.Width), Limit(next.MinimumSize.Height), Glfw.DontCare, Glfw.DontCare);
            if (next.Mode != _applied.Mode || next.Resolution != _applied.Resolution || next.Display != _applied.Display
                || plugged && next.Mode != WindowMode.Windowed) Place(next);
            // The window stays where it is from here on, also when the player drags it to another display.
            Request = _applied = next with { Display = WindowRequest.CurrentDisplay };
        }
        finally { _applying = false; }

        static int Limit(int size) => size > 0 ? size : Glfw.DontCare;
    }

    private void Place(WindowRequest next)
    {
        var from = _applied.Mode == WindowMode.Windowed ? DisplayUnderWindow() : Math.Min(_covered, _displays.Length - 1);
        var to = next.Display is >= 0 and var chosen && chosen < _displays.Length ? chosen : from;
        if (_applied.Mode == WindowMode.Windowed)
        {
            if (_glfw.GetWindowAttrib(_handle, WindowAttributeGetter.Maximized)) _glfw.RestoreWindow(_handle);
            _windowedPosition = _window.Position;
        }
        var monitor = (GlfwMonitor*)_monitors[to];
        var desktop = _displays[to].Desktop;
        var origin = _origins[to];
        switch (next.Mode)
        {
            case WindowMode.Windowed:
                _glfw.SetWindowAttrib(_handle, WindowAttributeSetter.Decorated, _decorated);
                _glfw.GetMonitorWorkarea(monitor, out var x, out var y, out var width, out var height);
                var size = next.Resolution;
                if (to == from && size == _applied.Resolution && Contains(to, _windowedPosition)) (x, y) = (_windowedPosition.X, _windowedPosition.Y);
                else (x, y) = (x + Math.Max(0, (width - size.Width) / 2), y + Math.Max(32, (height - size.Height) / 2));
                _glfw.SetWindowMonitor(_handle, null, x, y, size.Width, size.Height, Glfw.DontCare);
                break;
            // Only Windows lets a plain window cover the task bar. Elsewhere GLFW's fullscreen at the desktop's own mode does.
            case WindowMode.Borderless when OperatingSystem.IsWindows():
                _glfw.SetWindowAttrib(_handle, WindowAttributeSetter.Decorated, false);
                _glfw.SetWindowMonitor(_handle, null, origin.X, origin.Y, desktop.Width, desktop.Height, Glfw.DontCare);
                break;
            default:
                var mode = next.Mode == WindowMode.Borderless ? desktop : Nearest(_displays[to], next.Resolution);
                _glfw.SetWindowMonitor(_handle, monitor, 0, 0, mode.Width, mode.Height, mode.RefreshRate);
                break;
        }
        _covered = to;
        Log.Info($"Window: {next.Mode}, {_window.FramebufferSize.X} × {_window.FramebufferSize.Y} on display {to} ({_displays[to].Name}).");
    }

    /// <summary>The mode of <paramref name="display"/> closest in size, then in refresh rate; without a wanted rate, closest to the desktop's.</summary>
    internal static Resolution Nearest(Display display, Resolution wanted)
    {
        var rate = wanted.RefreshRate > 0 ? wanted.RefreshRate : display.Desktop.RefreshRate;
        return display.Resolutions.OrderBy(mode => Math.Abs(mode.Width - wanted.Width) + Math.Abs(mode.Height - wanted.Height))
            .ThenBy(mode => Math.Abs(mode.RefreshRate - rate)).FirstOrDefault(display.Desktop);
    }

    // The player dragged the border or maximized the window: that is its resolution now.
    private void OnResize(Vector2D<int> size)
    {
        if (_applying || _applied.Mode != WindowMode.Windowed || size.X <= 0 || size.Y <= 0) return;
        var pending = Request.Resolution != _applied.Resolution;
        var resized = new Resolution(size.X, size.Y);
        var unchanged = ReferenceEquals(Request, _applied);
        _applied = _applied with { Resolution = resized };
        Request = unchanged ? _applied : pending ? Request : Request with { Resolution = resized };
    }

    private int DisplayUnderWindow()
    {
        var center = _window.Position + _window.Size / 2;
        for (var index = 0; index < _origins.Length; index++)
            if (Contains(index, center)) return index;
        return 0;
    }

    private bool Contains(int display, Vector2D<int> point)
    {
        var (origin, desktop) = (_origins[display], _displays[display].Desktop);
        return point.X >= origin.X && point.X < origin.X + desktop.Width && point.Y >= origin.Y && point.Y < origin.Y + desktop.Height;
    }

    private bool MonitorsChanged()
    {
        var monitors = _glfw.GetMonitors(out var count);
        // With every display off there is nothing to move to: keep the last ones.
        if (count == 0) return false;
        if (count != _monitors.Count) return true;
        for (var index = 0; index < count; index++)
            if ((nint)monitors[index] != _monitors[index]) return true;
        return false;
    }

    private void ReadDisplays()
    {
        var monitors = _glfw.GetMonitors(out var count);
        if (count == 0 && _displays.Length > 0) return;
        _monitors.Clear();
        var displays = new List<Display>();
        var origins = new List<Vector2D<int>>();
        for (var index = 0; index < count; index++)
        {
            var monitor = monitors[index];
            _monitors.Add((nint)monitor);
            _glfw.GetMonitorPos(monitor, out var left, out var top);
            origins.Add(new(left, top));
            var modes = _glfw.GetVideoModes(monitor, out var modeCount);
            var resolutions = new List<Resolution>();
            for (var mode = 0; mode < modeCount; mode++) resolutions.Add(Mode(modes[mode]));
            displays.Add(new(index, _glfw.GetMonitorName(monitor), Mode(*_glfw.GetVideoMode(monitor)),
                [.. resolutions.Distinct().OrderBy(mode => mode.Width).ThenBy(mode => mode.Height).ThenBy(mode => mode.RefreshRate)]));
        }
        if (displays.Count == 0) displays.Add(new(0, "None", Request.Resolution, []));
        _displays = [.. displays];
        _origins = [.. origins];

        static Resolution Mode(Silk.NET.GLFW.VideoMode mode) => new(mode.Width, mode.Height, mode.RefreshRate);
    }

    public void Dispose() => _window.Resize -= OnResize;
}
