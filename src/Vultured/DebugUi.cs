using System.Numerics;
using System.Runtime.CompilerServices;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.Vulkan;
using Silk.NET.Windowing;

namespace Vultured;

/// <summary>
/// Dear ImGui drawn over the finished frame. Between <see cref="Application"/>'s update calls,
/// use the <c>ImGui</c> API directly to build windows.
/// </summary>
public sealed unsafe class DebugUi : IDisposable
{
    private struct FrameBuffers
    {
        public GpuBuffer? Vertices;
        public GpuBuffer? Indices;
    }

    private readonly GraphicsDevice _gd;
    private readonly Vk _vk;
    private readonly IWindow _window;
    private readonly nint _context;
    private readonly Action<ImFontAtlasPtr, float>? _configureFontAtlas;
    private Texture _fontTexture;
    private bool _reloadFonts;
    private readonly DescriptorSetLayout _setLayout;
    private readonly DescriptorPool _descriptorPool;
    private readonly DescriptorSet _fontSet;
    private const int ViewTextureCapacity = 8;
    private sealed class ViewBinding(ViewTexture? view, Texture? texture, int frames)
    {
        public ViewTexture? View { get; } = view;
        public Texture? Texture { get; set; } = texture;
        public uint Replaced { get; set; }
        public uint Generation => View?.Generation ?? Replaced;
        public (DescriptorSet Set, uint Generation)[] Slots { get; } = new (DescriptorSet, uint)[frames];
    }
    private readonly List<ViewBinding> _viewTextures = [];
    private readonly PipelineLayout _pipelineLayout;
    private readonly Pipeline _pipeline;
    private readonly FrameBuffers[] _buffers;
    private readonly IMouse? _mouse;
    private readonly IInputContext _input;
    private bool _gamepadDrivesUi;
    private bool _backWasDown;
    private float _scale = 1f;
    private ImGuiMouseCursor _appliedCursor = ImGuiMouseCursor.None;

    /// <summary>True while the pointer is over a UI window, so the game should ignore the mouse.</summary>
    public bool WantsMouse => ImGui.GetIO().WantCaptureMouse;

    /// <summary>True while a UI text field has focus, so the game should ignore the keyboard.</summary>
    public bool WantsKeyboard => ImGui.GetIO().WantCaptureKeyboard;

    /// <summary>True while the gamepad navigates the UI (the pad's Back/View button toggles it), so the game should ignore the pad.</summary>
    public bool WantsGamepad => _gamepadDrivesUi;

        internal DebugUi(GraphicsDevice gd, IWindow window, IInputContext input, Format outputFormat, int framesInFlight,
        string? fontPath = null, Action<ImFontAtlasPtr, float>? configureFontAtlas = null)
    {
        _gd = gd;
        _vk = gd.Vk;
        _window = window;
        _input = input;
        _buffers = new FrameBuffers[framesInFlight];

        _context = ImGui.CreateContext();
        ImGui.SetCurrentContext(_context);
        var io = ImGui.GetIO();
        io.BackendFlags |= ImGuiBackendFlags.RendererHasVtxOffset;
        io.ConfigFlags |= ImGuiConfigFlags.NavEnableGamepad;
        io.NativePtr->IniFilename = null; // Window positions are not saved between runs.
        var initialSize = window.FramebufferSize;
        io.DisplaySize = new Vector2(Math.Max(initialSize.X, 1), Math.Max(initialSize.Y, 1));
        ImGui.StyleColorsDark();
        _mouse = input.Mice.Count > 0 ? input.Mice[0] : null;
        UpdateScale();

        if (configureFontAtlas is not null) configureFontAtlas(io.Fonts, _scale);
        else if (fontPath is not null) io.Fonts.AddFontFromFileTTF(fontPath, 16);
        _configureFontAtlas = configureFontAtlas;
        _fontTexture = CreateFontTexture();

        var binding = new DescriptorSetLayoutBinding
        {
            Binding = 0,
            DescriptorType = DescriptorType.CombinedImageSampler,
            DescriptorCount = 1,
            StageFlags = ShaderStageFlags.FragmentBit,
        };
        var setLayoutInfo = new DescriptorSetLayoutCreateInfo
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 1,
            PBindings = &binding,
        };
        _vk.CreateDescriptorSetLayout(gd.Device, in setLayoutInfo, null, out _setLayout)
            .ThrowOnError("vkCreateDescriptorSetLayout");

        var capacity = (uint)(1 + ViewTextureCapacity * framesInFlight);
        var poolSize = new DescriptorPoolSize(DescriptorType.CombinedImageSampler, capacity);
        var poolInfo = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            MaxSets = capacity,
            PoolSizeCount = 1,
            PPoolSizes = &poolSize,
        };
        _vk.CreateDescriptorPool(gd.Device, in poolInfo, null, out _descriptorPool)
            .ThrowOnError("vkCreateDescriptorPool");

        var setLayout = _setLayout;
        var allocInfo = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _descriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &setLayout,
        };
        _vk.AllocateDescriptorSets(gd.Device, in allocInfo, out _fontSet).ThrowOnError("vkAllocateDescriptorSets");
        BindFontTexture();

        var pushConstants = new PushConstantRange(ShaderStageFlags.VertexBit, 0, (uint)sizeof(Vector4));
        var layoutInfo = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = &setLayout,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &pushConstants,
        };
        _vk.CreatePipelineLayout(gd.Device, in layoutInfo, null, out _pipelineLayout)
            .ThrowOnError("vkCreatePipelineLayout");
        // Custom editor palettes use the exact sRGB transfer shared with Canvas2D.
        // Keep the legacy overlay pipeline for existing applications and render references.
        var vertexShader = configureFontAtlas is null ? "imgui.vert" : "canvas.vert";
        _pipeline = PipelineFactory.Create(gd, _pipelineLayout, new PipelineOptions(
            vertexShader, "imgui.frag", VertexInput.ImGui, outputFormat, Blend: BlendMode.Alpha));

        ConnectInput(input);
    }

    private Texture CreateFontTexture()
    {
        var fonts = ImGui.GetIO().Fonts;
        fonts.GetTexDataAsRGBA32(out byte* pixels, out var width, out var height, out _);
        var texture = new Texture(_gd, width, height, new ReadOnlySpan<byte>(pixels, width * height * 4), srgb: false);
        fonts.ClearTexData();
        return texture;
    }

    private void BindFontTexture()
    {
        var imageInfo = new DescriptorImageInfo(_fontTexture.Sampler, _fontTexture.View, ImageLayout.ShaderReadOnlyOptimal);
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _fontSet,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &imageInfo,
        };
        _vk.UpdateDescriptorSets(_gd.Device, 1, in write, 0, null);
    }

    /// <summary>Has the application choose its fonts again before the next frame, such as for characters that were not in the atlas.</summary>
    internal void ReloadFonts() => _reloadFonts = _configureFontAtlas is not null;

    private void LoadFontsAgain()
    {
        _reloadFonts = false;
        var fonts = ImGui.GetIO().Fonts;
        fonts.Clear();
        _configureFontAtlas!(fonts, _scale);
        var old = _fontTexture;
        _fontTexture = CreateFontTexture();
        _gd.WaitIdle(); // The frames being drawn still read the old one.
        BindFontTexture();
        old.Dispose();
    }

    private void ConnectInput(IInputContext input)
    {
        foreach (var mouse in input.Mice)
        {
            // Window coordinates differ from framebuffer pixels on high-DPI displays; ImGui works in pixels.
            mouse.MouseMove += (_, position) => ImGui.GetIO().AddMousePosEvent(position.X * _scale, position.Y * _scale);
            mouse.MouseDown += (_, button) => AddMouseButton(button, true);
            mouse.MouseUp += (_, button) => AddMouseButton(button, false);
            mouse.Scroll += (_, wheel) => ImGui.GetIO().AddMouseWheelEvent(wheel.X, wheel.Y);
        }
        foreach (var keyboard in input.Keyboards)
        {
            keyboard.KeyChar += (_, character) => ImGui.GetIO().AddInputCharacter(character);
            keyboard.KeyDown += (board, key, _) => AddKey(board, key, true);
            keyboard.KeyUp += (board, key, _) => AddKey(board, key, false);
        }
        foreach (var pad in input.Gamepads)
            if (pad.IsConnected) Log.Info($"Gamepad: {pad.Name}");
        input.ConnectionChanged += (device, connected) =>
        {
            if (device is IGamepad) Log.Info($"Gamepad {(connected ? "connected" : "disconnected")}: {device.Name}");
        };
    }

    /// <summary>Feeds the pad to ImGui navigation while it drives the UI, and releases it otherwise.</summary>
    private void UpdateGamepad(ImGuiIOPtr io)
    {
        var pad = GamepadActions.FirstConnected(_input);
        var back = pad is not null && GamepadActions.Pressed(pad, ButtonName.Back);
        if (back && !_backWasDown) _gamepadDrivesUi = !_gamepadDrivesUi;
        _backWasDown = back;
        if (pad is null)
        {
            _gamepadDrivesUi = false;
            io.BackendFlags &= ~ImGuiBackendFlags.HasGamepad;
        }
        else io.BackendFlags |= ImGuiBackendFlags.HasGamepad;

        var on = _gamepadDrivesUi;
        foreach (var (key, button) in GamepadButtons)
            io.AddKeyEvent(key, on && GamepadActions.Pressed(pad!, button));

        var left = on ? GamepadActions.RadialDeadZone(GamepadActions.Stick(pad!, 0), GamepadActions.StickDeadZone) : default;
        var right = on ? GamepadActions.RadialDeadZone(GamepadActions.Stick(pad!, 1), GamepadActions.StickDeadZone) : default;
        // Pad stick Y grows downwards, like ImGui's screen Y.
        AddAnalog(io, ImGuiKey.GamepadLStickLeft, -left.X);
        AddAnalog(io, ImGuiKey.GamepadLStickRight, left.X);
        AddAnalog(io, ImGuiKey.GamepadLStickUp, -left.Y);
        AddAnalog(io, ImGuiKey.GamepadLStickDown, left.Y);
        AddAnalog(io, ImGuiKey.GamepadRStickLeft, -right.X);
        AddAnalog(io, ImGuiKey.GamepadRStickRight, right.X);
        AddAnalog(io, ImGuiKey.GamepadRStickUp, -right.Y);
        AddAnalog(io, ImGuiKey.GamepadRStickDown, right.Y);
        AddAnalog(io, ImGuiKey.GamepadL2, on ? Trigger(pad!, 0) : 0);
        AddAnalog(io, ImGuiKey.GamepadR2, on ? Trigger(pad!, 1) : 0);

        static float Trigger(IGamepad pad, int index) =>
            GamepadActions.ApplyDeadZone(GamepadActions.Trigger(pad, index), GamepadActions.TriggerDeadZone);
    }

    private static void AddAnalog(ImGuiIOPtr io, ImGuiKey key, float value) =>
        io.AddKeyAnalogEvent(key, value > 0, Math.Max(value, 0));

    private static readonly (ImGuiKey Key, ButtonName Button)[] GamepadButtons =
    [
        (ImGuiKey.GamepadFaceDown, ButtonName.A), (ImGuiKey.GamepadFaceRight, ButtonName.B),
        (ImGuiKey.GamepadFaceLeft, ButtonName.X), (ImGuiKey.GamepadFaceUp, ButtonName.Y),
        (ImGuiKey.GamepadStart, ButtonName.Start), (ImGuiKey.GamepadBack, ButtonName.Back),
        (ImGuiKey.GamepadL1, ButtonName.LeftBumper), (ImGuiKey.GamepadR1, ButtonName.RightBumper),
        (ImGuiKey.GamepadL3, ButtonName.LeftStick), (ImGuiKey.GamepadR3, ButtonName.RightStick),
        (ImGuiKey.GamepadDpadUp, ButtonName.DPadUp), (ImGuiKey.GamepadDpadDown, ButtonName.DPadDown),
        (ImGuiKey.GamepadDpadLeft, ButtonName.DPadLeft), (ImGuiKey.GamepadDpadRight, ButtonName.DPadRight),
    ];

    /// <summary>Ratio of framebuffer pixels to window units: above 1 on high-DPI displays.</summary>
    private float QueryScale()
    {
        var window = _window.Size;
        var framebuffer = _window.FramebufferSize;
        if (window.X <= 0 || framebuffer.X <= 0) return _scale; // Minimized: keep the last scale.
        return (float)framebuffer.X / window.X;
    }

    /// <summary>Resizes the font and style by the change in DPI scale since the last call.</summary>
    private void UpdateScale()
    {
        var scale = QueryScale();
        if (Math.Abs(scale - _scale) < 1e-3f) return;
        // ScaleAllSizes is cumulative, so apply only the ratio to what is already scaled.
        ImGui.GetStyle().ScaleAllSizes(scale / _scale);
        ImGui.GetIO().FontGlobalScale = scale;
        _scale = scale;
    }

    private static void AddMouseButton(MouseButton button, bool down)
    {
        var index = button switch
        {
            MouseButton.Left => 0,
            MouseButton.Right => 1,
            MouseButton.Middle => 2,
            _ => -1,
        };
        if (index >= 0) ImGui.GetIO().AddMouseButtonEvent(index, down);
    }

    private static void AddKey(IKeyboard keyboard, Key key, bool down)
    {
        var io = ImGui.GetIO();
        var mapped = MapKey(key);
        if (mapped != ImGuiKey.None) io.AddKeyEvent(mapped, down);

        // The Mod* flags are derived from both physical keys, so releasing one of two held Ctrls keeps Ctrl on.
        io.AddKeyEvent(ImGuiKey.ModCtrl, keyboard.IsKeyPressed(Key.ControlLeft) || keyboard.IsKeyPressed(Key.ControlRight));
        io.AddKeyEvent(ImGuiKey.ModShift, keyboard.IsKeyPressed(Key.ShiftLeft) || keyboard.IsKeyPressed(Key.ShiftRight));
        io.AddKeyEvent(ImGuiKey.ModAlt, keyboard.IsKeyPressed(Key.AltLeft) || keyboard.IsKeyPressed(Key.AltRight));
        io.AddKeyEvent(ImGuiKey.ModSuper, keyboard.IsKeyPressed(Key.SuperLeft) || keyboard.IsKeyPressed(Key.SuperRight));
    }

    private static ImGuiKey MapKey(Key key)
    {
        // Letters, digits, function keys and keypad digits are contiguous in both enums.
        if (key is >= Key.A and <= Key.Z) return ImGuiKey.A + (key - Key.A);
        if (key is >= Key.Number0 and <= Key.Number9) return ImGuiKey._0 + (key - Key.Number0);
        if (key is >= Key.F1 and <= Key.F24) return ImGuiKey.F1 + (key - Key.F1);
        if (key is >= Key.Keypad0 and <= Key.Keypad9) return ImGuiKey.Keypad0 + (key - Key.Keypad0);
        return key switch
        {
            Key.Space => ImGuiKey.Space,
            Key.Apostrophe => ImGuiKey.Apostrophe,
            Key.Comma => ImGuiKey.Comma,
            Key.Minus => ImGuiKey.Minus,
            Key.Period => ImGuiKey.Period,
            Key.Slash => ImGuiKey.Slash,
            Key.Semicolon => ImGuiKey.Semicolon,
            Key.Equal => ImGuiKey.Equal,
            Key.LeftBracket => ImGuiKey.LeftBracket,
            Key.BackSlash => ImGuiKey.Backslash,
            Key.RightBracket => ImGuiKey.RightBracket,
            Key.GraveAccent => ImGuiKey.GraveAccent,
            Key.Escape => ImGuiKey.Escape,
            Key.Enter => ImGuiKey.Enter,
            Key.Tab => ImGuiKey.Tab,
            Key.Backspace => ImGuiKey.Backspace,
            Key.Insert => ImGuiKey.Insert,
            Key.Delete => ImGuiKey.Delete,
            Key.Left => ImGuiKey.LeftArrow,
            Key.Right => ImGuiKey.RightArrow,
            Key.Up => ImGuiKey.UpArrow,
            Key.Down => ImGuiKey.DownArrow,
            Key.PageUp => ImGuiKey.PageUp,
            Key.PageDown => ImGuiKey.PageDown,
            Key.Home => ImGuiKey.Home,
            Key.End => ImGuiKey.End,
            Key.CapsLock => ImGuiKey.CapsLock,
            Key.ScrollLock => ImGuiKey.ScrollLock,
            Key.NumLock => ImGuiKey.NumLock,
            Key.PrintScreen => ImGuiKey.PrintScreen,
            Key.Pause => ImGuiKey.Pause,
            Key.Menu => ImGuiKey.Menu,
            Key.KeypadDecimal => ImGuiKey.KeypadDecimal,
            Key.KeypadDivide => ImGuiKey.KeypadDivide,
            Key.KeypadMultiply => ImGuiKey.KeypadMultiply,
            Key.KeypadSubtract => ImGuiKey.KeypadSubtract,
            Key.KeypadAdd => ImGuiKey.KeypadAdd,
            Key.KeypadEnter => ImGuiKey.KeypadEnter,
            Key.KeypadEqual => ImGuiKey.KeypadEqual,
            Key.ControlLeft => ImGuiKey.LeftCtrl,
            Key.ControlRight => ImGuiKey.RightCtrl,
            Key.ShiftLeft => ImGuiKey.LeftShift,
            Key.ShiftRight => ImGuiKey.RightShift,
            Key.AltLeft => ImGuiKey.LeftAlt,
            Key.AltRight => ImGuiKey.RightAlt,
            Key.SuperLeft => ImGuiKey.LeftSuper,
            Key.SuperRight => ImGuiKey.RightSuper,
            _ => ImGuiKey.None,
        };
    }

    /// <summary>Applies the cursor ImGui asks for, unless the camera has taken the pointer (raw mode).</summary>
    private void UpdateCursor()
    {
        if (_mouse is null || _mouse.Cursor.CursorMode != CursorMode.Normal) return;
        var requested = ImGui.GetMouseCursor();
        if (requested == _appliedCursor) return;
        var cursor = requested switch
        {
            ImGuiMouseCursor.TextInput => StandardCursor.IBeam,
            ImGuiMouseCursor.ResizeAll => StandardCursor.ResizeAll,
            ImGuiMouseCursor.ResizeNS => StandardCursor.VResize,
            ImGuiMouseCursor.ResizeEW => StandardCursor.HResize,
            ImGuiMouseCursor.ResizeNESW => StandardCursor.NeswResize,
            ImGuiMouseCursor.ResizeNWSE => StandardCursor.NwseResize,
            ImGuiMouseCursor.Hand => StandardCursor.Hand,
            ImGuiMouseCursor.NotAllowed => StandardCursor.NotAllowed,
            _ => StandardCursor.Default,
        };
        if (_mouse.Cursor.IsSupported(cursor)) _mouse.Cursor.StandardCursor = cursor;
        _appliedCursor = requested;
    }

    internal void BeginFrame(float deltaSeconds)
    {
        var io = ImGui.GetIO();
        UpdateScale();
        var size = _window.FramebufferSize;
        // While minimized the size is zero; keeping the last one stops ImGui from moving its windows to fit.
        if (size.X > 0 && size.Y > 0) io.DisplaySize = new Vector2(size.X, size.Y);
        io.DeltaTime = Math.Max(deltaSeconds, 1e-5f);
        UpdateGamepad(io);
        if (_reloadFonts) LoadFontsAgain();
        ImGui.NewFrame();
    }

    /// <summary>Finishes the UI frame so its draw lists are ready, whether or not the frame gets presented.</summary>
    internal void EndFrame()
    {
        UpdateCursor();
        ImGui.Render();
    }

    /// <summary>Draws the finished UI over <paramref name="target"/>, which must be ready for drawing.</summary>
    internal void Record(CommandBuffer cmd, int frameIndex, Image image, ImageView target, Extent2D extent)
    {
        var drawData = ImGui.GetDrawData();
        if (drawData.TotalVtxCount == 0) return;

        ref var buffers = ref _buffers[frameIndex];
        EnsureCapacity(ref buffers.Vertices, (ulong)(drawData.TotalVtxCount * sizeof(ImDrawVert)), BufferUsageFlags.VertexBufferBit);
        EnsureCapacity(ref buffers.Indices, (ulong)(drawData.TotalIdxCount * sizeof(ushort)), BufferUsageFlags.IndexBufferBit);

        var vertexDestination = (byte*)buffers.Vertices!.Map();
        var indexDestination = (byte*)buffers.Indices!.Map();
        for (var i = 0; i < drawData.CmdListsCount; i++)
        {
            var list = drawData.CmdLists[i];
            var vertexBytes = list.VtxBuffer.Size * sizeof(ImDrawVert);
            var indexBytes = list.IdxBuffer.Size * sizeof(ushort);
            Unsafe.CopyBlock(vertexDestination, (void*)list.VtxBuffer.Data, (uint)vertexBytes);
            Unsafe.CopyBlock(indexDestination, (void*)list.IdxBuffer.Data, (uint)indexBytes);
            vertexDestination += vertexBytes;
            indexDestination += indexBytes;
        }
        buffers.Vertices.Unmap();
        buffers.Indices.Unmap();

        var color = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = target,
            ImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Load,
            StoreOp = AttachmentStoreOp.Store,
        };
        var renderingInfo = new RenderingInfo
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D(new Offset2D(0, 0), extent),
            LayerCount = 1,
            ColorAttachmentCount = 1,
            PColorAttachments = &color,
        };
        ImageCommands.ContinueColor(_vk, cmd, image);
        _vk.CmdBeginRendering(cmd, in renderingInfo);

        var viewport = new Viewport(0, 0, extent.Width, extent.Height, 0, 1);
        _vk.CmdSetViewport(cmd, 0, 1, in viewport);
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _pipeline);
        var boundSet = default(DescriptorSet);
        var vertexBuffer = buffers.Vertices.Handle;
        ulong vertexOffset = 0;
        _vk.CmdBindVertexBuffers(cmd, 0, 1, in vertexBuffer, in vertexOffset);
        _vk.CmdBindIndexBuffer(cmd, buffers.Indices.Handle, 0, IndexType.Uint16);

        // Maps ImGui's pixel coordinates, with the origin at the top left, to clip space.
        var scale = new Vector2(2f / drawData.DisplaySize.X, 2f / drawData.DisplaySize.Y);
        var transform = new Vector4(scale, -1f - drawData.DisplayPos.X * scale.X, -1f - drawData.DisplayPos.Y * scale.Y);
        _vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.VertexBit, 0, (uint)sizeof(Vector4), &transform);

        uint firstIndex = 0;
        var firstVertex = 0;
        for (var i = 0; i < drawData.CmdListsCount; i++)
        {
            var list = drawData.CmdLists[i];
            for (var j = 0; j < list.CmdBuffer.Size; j++)
            {
                var command = list.CmdBuffer[j];
                var min = Vector2.Max(new Vector2(command.ClipRect.X, command.ClipRect.Y) - drawData.DisplayPos, Vector2.Zero);
                var max = Vector2.Min(
                    new Vector2(command.ClipRect.Z, command.ClipRect.W) - drawData.DisplayPos,
                    new Vector2(extent.Width, extent.Height));
                if (max.X <= min.X || max.Y <= min.Y) continue;

                var scissor = new Rect2D(
                    new Offset2D((int)min.X, (int)min.Y),
                    new Extent2D((uint)(max.X - min.X), (uint)(max.Y - min.Y)));
                var set = TextureSet(command.TextureId, frameIndex);
                if (set.Handle != boundSet.Handle)
                {
                    _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 0, 1, in set, 0, null);
                    boundSet = set;
                }
                _vk.CmdSetScissor(cmd, 0, 1, in scissor);
                _vk.CmdDrawIndexed(cmd, command.ElemCount, 1,
                    firstIndex + command.IdxOffset, firstVertex + (int)command.VtxOffset, 0);
            }
            firstIndex += (uint)list.IdxBuffer.Size;
            firstVertex += list.VtxBuffer.Size;
        }

        _vk.CmdEndRendering(cmd);
    }

    // Texture registrations have the lifetime of the overlay. Each in-flight slot owns its descriptor.
    internal nint RegisterViewTexture(ViewTexture texture) => Register(new ViewBinding(texture, null, _buffers.Length));

    /// <summary>An identifier to draw <paramref name="texture"/> with. The caller owns the texture.</summary>
    internal nint RegisterTexture(Texture texture) => Register(new ViewBinding(null, texture, _buffers.Length));

    /// <summary>Draws <paramref name="texture"/> under an identifier from <see cref="RegisterTexture"/> from now on. No frame in flight may use the old one.</summary>
    internal void ReplaceTexture(nint id, Texture texture)
    {
        var binding = _viewTextures[(int)id - 1];
        binding.Texture = texture;
        binding.Replaced++;
    }

    private nint Register(ViewBinding binding)
    {
        if (_viewTextures.Count == ViewTextureCapacity) throw new InvalidOperationException("ImGui view texture capacity exceeded.");
        _viewTextures.Add(binding);
        return _viewTextures.Count;
    }

    private DescriptorSet TextureSet(nint id, int frameIndex)
    {
        if (id <= 0 || id > _viewTextures.Count) return _fontSet;
        var binding = _viewTextures[(int)id - 1];
        ref var slot = ref binding.Slots[frameIndex];
        if (slot.Set.Handle != 0 && slot.Generation == binding.Generation) return slot.Set;
        if (slot.Set.Handle == 0)
        {
            var layout = _setLayout;
            var allocate = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = _descriptorPool,
                DescriptorSetCount = 1,
                PSetLayouts = &layout,
            };
            _vk.AllocateDescriptorSets(_gd.Device, in allocate, out slot.Set).ThrowOnError("vkAllocateDescriptorSets");
        }
        var image = binding.View is { } view
            ? new DescriptorImageInfo(view.Sampler, view.GetTarget(_gd).View, ImageLayout.ShaderReadOnlyOptimal)
            : new DescriptorImageInfo(binding.Texture!.Sampler, binding.Texture.View, ImageLayout.ShaderReadOnlyOptimal);
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = slot.Set,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &image,
        };
        _vk.UpdateDescriptorSets(_gd.Device, 1, in write, 0, null);
        slot.Generation = binding.Generation;
        return slot.Set;
    }

    /// <summary>Replaces the buffer with a larger one when it is too small. Safe because the frame that last used it has finished.</summary>
    private void EnsureCapacity([System.Diagnostics.CodeAnalysis.NotNull] ref GpuBuffer? buffer, ulong size, BufferUsageFlags usage)
    {
        if (buffer is not null && buffer.Size >= size) return;
        buffer?.Dispose();
        buffer = new GpuBuffer(_gd, Math.Max(size * 2, 64 * 1024), usage,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
    }

    public void Dispose()
    {
        foreach (var buffers in _buffers)
        {
            buffers.Vertices?.Dispose();
            buffers.Indices?.Dispose();
        }
        _vk.DestroyPipeline(_gd.Device, _pipeline, null);
        _vk.DestroyPipelineLayout(_gd.Device, _pipelineLayout, null);
        _vk.DestroyDescriptorPool(_gd.Device, _descriptorPool, null);
        _vk.DestroyDescriptorSetLayout(_gd.Device, _setLayout, null);
        _fontTexture.Dispose();
        ImGui.DestroyContext(_context);
    }
}
