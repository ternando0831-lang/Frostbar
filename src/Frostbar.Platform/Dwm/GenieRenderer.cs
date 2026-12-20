using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using Frostbar.Core.Dock;
using Frostbar.Core.Shell;
using Frostbar.Platform.Infrastructure;
using Frostbar.Platform.Interop;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.UI.Composition;
using WinRT;

namespace Frostbar.Platform.Dwm;

/// <summary>
/// The genie's GPU half (2026-11-28, the user's "A ジニー"), on the shared device of a monitor (<see cref="SurfaceFactory"/>):
/// a still picture of a window, and the window drawn from it as a mesh bent into its Dock item (Core's GenieMotion).
/// <para>
/// The picture: a minimized window's last picture lives only in DWM (PrintWindow gives it black, Lab S39), so a window
/// of ours off the screens shows its thumbnail and Windows.Graphics.Capture takes that window's first frame (Lab S40:
/// 36–54 ms). Bands of live thumbnails drawn straight on the screen tore (their updates do not land in one frame) and
/// showed the window's passing states as it was restored (S39); one picture drawn in one pass does neither.
/// </para>
/// D3D11 through raw vtables, as <see cref="LensGpu"/>. Every use of the context holds the factory's Gpu lock.
/// </summary>
public sealed unsafe class GenieRenderer : IDisposable
{
    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)]
    static extern int D3DCompile(byte[] src, nuint size, string? name, IntPtr defines, IntPtr include, string entry, string target, uint flags1, uint flags2, out IntPtr code, out IntPtr errors);
    [DllImport("d3d11.dll")] static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);
    [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr classId, in Guid iid, out IntPtr factory);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] static extern int WindowsCreateString(string s, int length, out IntPtr hstring);
    [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr hstring);

    [StructLayout(LayoutKind.Sequential)]
    struct Texture2DDesc { public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CpuAccessFlags, MiscFlags; }
    [StructLayout(LayoutKind.Sequential)] struct BufferDesc { public uint ByteWidth, Usage, BindFlags, CpuAccessFlags, MiscFlags, StructureByteStride; }
    [StructLayout(LayoutKind.Sequential)]
    struct SamplerDesc { public int Filter, AddressU, AddressV, AddressW; public float MipLodBias; public uint MaxAnisotropy; public int ComparisonFunc; public float B0, B1, B2, B3, MinLod, MaxLod; }
    [StructLayout(LayoutKind.Sequential)]
    struct RasterizerDesc { public int FillMode, CullMode, FrontCounterClockwise, DepthBias; public float DepthBiasClamp, SlopeScaledDepthBias; public int DepthClipEnable, ScissorEnable, MultisampleEnable, AntialiasedLineEnable; }
    [StructLayout(LayoutKind.Sequential)] struct Viewport { public float X, Y, W, H, MinDepth, MaxDepth; }
    [StructLayout(LayoutKind.Sequential)] struct Box { public uint Left, Top, Front, Right, Bottom, Back; }

    /// <summary>The mesh's lines (Core's GenieMotion.Rows + 1) and what the shaders need.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Constants
    {
        public float SizeX, SizeY, Rows, Edge;
        public fixed float Ends[(Core.Wm.GenieMotion.Rows + 1) * 4];
    }

    const uint Bgra8 = 87;
    static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    static readonly Guid IID_ICompositionDrawingSurfaceInterop = new("FD04E6E3-FE0C-4C3C-AB19-A07601A576EE");
    static readonly Guid IID_IDXGIDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    static readonly Guid IID_IGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    static readonly Guid IID_IGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    static readonly Guid IID_IDirect3DDxgiInterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");

    // The mesh: rows × 2 triangles between the lines, each line's ends from the constants (no vertex buffer). The
    // sides and the two ends fade over a pixel (the distance to them from their coordinate's rate of change), so the
    // funnel's curved sides are smooth without multisampling. A full-screen triangle clears the surface's part first
    // (a drawing surface lives in an atlas: ClearRenderTargetView would clear the others' parts too).
    const string Hlsl = """
        cbuffer C : register(b0)
        {
            float2 Size;
            float Rows;
            float Edge;
            float4 Ends[129];
        };
        Texture2D Picture : register(t0);
        SamplerState Linear : register(s0);
        struct V { float4 pos : SV_Position; float2 ad : TEXCOORD0; };

        static const uint2 Corner[6] = { uint2(0, 0), uint2(0, 1), uint2(1, 0), uint2(1, 0), uint2(0, 1), uint2(1, 1) };

        V vs(uint id : SV_VertexID)
        {
            uint row = id / 6;
            uint2 c = Corner[id % 6];
            float4 e = Ends[row + c.x];
            float2 p = c.y == 0 ? e.xy : e.zw;
            V o;
            o.pos = float4(p.x / Size.x * 2 - 1, 1 - p.y / Size.y * 2, 0, 1);
            o.ad = float2(c.y, (row + c.x) / Rows);
            return o;
        }

        float4 ps(V i) : SV_Target
        {
            float across = i.ad.x, depth = i.ad.y;
            float2 uv = Edge == 1 ? float2(1 - depth, across) : Edge == 2 ? float2(depth, across) : float2(across, depth);
            float4 c = Picture.Sample(Linear, uv);
            float sides = min(across, 1 - across) / max(fwidth(across), 1e-5);
            float ends = min(depth, 1 - depth) / max(fwidth(depth), 1e-5);
            return c * (saturate(sides + 0.5) * saturate(ends + 0.5));
        }

        float4 full(uint id : SV_VertexID) : SV_Position
        {
            float2 t = float2((id << 1) & 2, id & 2);
            return float4(t * float2(2, -2) + float2(-1, 1), 0, 1);
        }

        float4 clear(float4 pos : SV_Position) : SV_Target { return 0; }
        """;

    static Task<byte[][]>? _compiled;

    /// <summary>The shaders' bytecode, compiled once per process off the UI thread (as the lens's).</summary>
    public static Task<byte[][]> Compiled => _compiled ??= Task.Run(() => new[]
    {
        Compile("vs", "vs_5_0"), Compile("ps", "ps_5_0"), Compile("full", "vs_5_0"), Compile("clear", "ps_5_0"),
    });

    readonly SurfaceFactory _f;
    readonly int _generation;
    IntPtr _vs, _ps, _full, _clear, _sampler, _rasterizer, _constants;
    IntPtr _picture, _pictureView;
    volatile bool _disposed;
    int _captureGen;

    /// <summary>The picture's size in pixels (0 × 0 before one is taken).</summary>
    public int PictureWidth { get; private set; }
    public int PictureHeight { get; private set; }

    /// <summary>Its GPU things on <paramref name="f"/>'s device. Only once <see cref="Compiled"/> has completed.</summary>
    public GenieRenderer(SurfaceFactory f)
    {
        _f = f;
        _generation = f.Generation;
        var code = Compiled.Result;
        IntPtr device = f.Device;
        if (device == IntPtr.Zero) throw new InvalidOperationException("genie: no GPU device");
        try
        {
            var dv = *(void***)device;
            var vertex = (delegate* unmanaged<IntPtr, byte*, nuint, IntPtr, IntPtr*, int>)dv[12]; // CreateVertexShader
            var pixel = (delegate* unmanaged<IntPtr, byte*, nuint, IntPtr, IntPtr*, int>)dv[15]; // CreatePixelShader
            IntPtr shader;
            fixed (byte* p = code[0]) Marshal.ThrowExceptionForHR(vertex(device, p, (nuint)code[0].Length, IntPtr.Zero, &shader));
            _vs = shader;
            fixed (byte* p = code[1]) Marshal.ThrowExceptionForHR(pixel(device, p, (nuint)code[1].Length, IntPtr.Zero, &shader));
            _ps = shader;
            fixed (byte* p = code[2]) Marshal.ThrowExceptionForHR(vertex(device, p, (nuint)code[2].Length, IntPtr.Zero, &shader));
            _full = shader;
            fixed (byte* p = code[3]) Marshal.ThrowExceptionForHR(pixel(device, p, (nuint)code[3].Length, IntPtr.Zero, &shader));
            _clear = shader;
            var sd = new SamplerDesc { Filter = 0x15 /*MIN_MAG_MIP_LINEAR*/, AddressU = 3, AddressV = 3, AddressW = 3 /*CLAMP*/, MaxAnisotropy = 1, ComparisonFunc = 1, MaxLod = float.MaxValue };
            IntPtr sampler;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged<IntPtr, SamplerDesc*, IntPtr*, int>)dv[23])(device, &sd, &sampler)); // CreateSamplerState
            _sampler = sampler;
            // Cull none: a right-edge Dock's mesh winds the opposite way from the bottom and left edges.
            var rd = new RasterizerDesc { FillMode = 3 /*SOLID*/, CullMode = 1 /*NONE*/, DepthClipEnable = 1 };
            IntPtr rasterizer;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged<IntPtr, RasterizerDesc*, IntPtr*, int>)dv[22])(device, &rd, &rasterizer)); // CreateRasterizerState
            _rasterizer = rasterizer;
            var bd = new BufferDesc { ByteWidth = (uint)sizeof(Constants), BindFlags = 0x4 /*CONSTANT_BUFFER*/ };
            IntPtr buffer;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged<IntPtr, BufferDesc*, IntPtr, IntPtr*, int>)dv[3])(device, &bd, IntPtr.Zero, &buffer)); // CreateBuffer
            _constants = buffer;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    static byte[] Compile(string entry, string target)
    {
        var src = Encoding.ASCII.GetBytes(Hlsl);
        int hr = D3DCompile(src, (nuint)src.Length, "genie", IntPtr.Zero, IntPtr.Zero, entry, target, 1u << 15 /*OPTIMIZATION_LEVEL3*/, 0, out IntPtr code, out IntPtr errors);
        if (hr < 0)
        {
            string msg = errors != IntPtr.Zero ? Marshal.PtrToStringAnsi(BlobPointer(errors), (int)BlobSize(errors)) : "";
            if (errors != IntPtr.Zero) Marshal.Release(errors);
            throw new InvalidOperationException($"genie: D3DCompile {entry} 0x{hr:X8}: {msg}");
        }
        if (errors != IntPtr.Zero) Marshal.Release(errors);
        var bytes = new byte[BlobSize(code)];
        Marshal.Copy(BlobPointer(code), bytes, 0, bytes.Length);
        Marshal.Release(code);
        return bytes;
    }

    static IntPtr BlobPointer(IntPtr blob) => ((delegate* unmanaged<IntPtr, IntPtr>)(*(void***)blob)[3])(blob);
    static nuint BlobSize(IntPtr blob) => ((delegate* unmanaged<IntPtr, nuint>)(*(void***)blob)[4])(blob);

    // ---- the picture ----------------------------------------------------------------------------------------------

    static Native.WndProcDelegate? _hostProc;
    static bool _hostRegistered;
    const string HostClass = "Frostbar.GeniePicture";

    /// <summary>
    /// Takes a still picture of <paramref name="window"/> (minimized or not) into this renderer; <paramref name="done"/>
    /// runs on <paramref name="ui"/> with whether it came, within <paramref name="timeoutMs"/>. UI thread.
    /// </summary>
    public void TakePicture(IntPtr window, Dispatcher ui, Action<bool> done, int timeoutMs = 400)
    {
        int gen = Interlocked.Increment(ref _captureGen);
        IntPtr host = IntPtr.Zero;
        Thumbnail? thumb = null;
        IDirect3DDevice? d3d = null;
        GraphicsCaptureSession? session = null;
        Direct3D11CaptureFramePool? pool = null;
        int finished = 0;
        DispatcherTimer? timeout = null;
        Windows.Foundation.TypedEventHandler<Direct3D11CaptureFramePool, object>? onFrame = null;
        void Finish(bool ok)
        {
            if (Interlocked.Exchange(ref finished, 1) == 1) return;
            if (!ok) Interlocked.Increment(ref _captureGen);
            ui.BeginInvoke(() =>
            {
                timeout?.Stop();
                if (pool != null && onFrame != null) try { pool.FrameArrived -= onFrame; } catch (Exception) { }
                try { session?.Dispose(); } catch (Exception) { }
                try { pool?.Dispose(); } catch (Exception) { }
                try { d3d?.Dispose(); } catch (Exception) { }
                thumb?.Dispose();
                if (host != IntPtr.Zero) Native.DestroyWindow(host);
                done(ok && !_disposed && Volatile.Read(ref _captureGen) == gen);
            });
        }
        if (_disposed) { Finish(false); return; }
        try
        {
            bool minimized = Native.IsIconic(window);
            host = Host();
            // A minimized window's thumbnail is its frame as it was (S40: 984×617, the frame's size); a shown one's is cut
            // to its visible frame.
            thumb = minimized ? Thumbnail.CreateWhole(host, window) : Thumbnail.Create(host, window);
            if (thumb == null) { Finish(false); return; }
            var (w, h) = minimized ? thumb.SourceSize : FrameSize(window);
            if (w <= 0 || h <= 0) { Finish(false); return; }
            // Off every screen: nothing of it shows, and DWM still draws it for the capture (S40).
            int left = Native.GetSystemMetrics(76 /*SM_XVIRTUALSCREEN*/), topmost = Native.GetSystemMetrics(77 /*SM_YVIRTUALSCREEN*/);
            Native.SetWindowPos(host, IntPtr.Zero, left - w - 200, topmost - h - 200, w, h, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            thumb.Show(new RECT(0, 0, w, h));
            Native.ShowWindow(host, Native.SW_SHOWNA);
            var item = WindowItem(host);
            lock (_f.Gpu)
            {
                if (_disposed || _f.Generation != _generation || _f.Device == IntPtr.Zero) { Finish(false); return; }
                d3d = WinRtDevice(_f.Device);
            }
            pool = Direct3D11CaptureFramePool.CreateFreeThreaded(d3d, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, item.Size);
            onFrame = (p, _) =>
            {
                using var frame = p.TryGetNextFrame();
                if (frame == null || Volatile.Read(ref finished) == 1) return;
                if (_disposed || Volatile.Read(ref _captureGen) != gen) { Finish(false); return; }
                bool ok;
                try { ok = Keep(frame.Surface, Math.Min(w, frame.ContentSize.Width), Math.Min(h, frame.ContentSize.Height), gen, () => Volatile.Read(ref finished) == 1); }
                catch (Exception ex) { Log.Warn("genie: the picture", ex); ok = false; }
                Finish(ok);
            };
            pool.FrameArrived += onFrame;
            session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = false;
            try { session.IsBorderRequired = false; } catch (Exception ex) when (ex is COMException or UnauthorizedAccessException) { }
            session.StartCapture();
            timeout = new DispatcherTimer(TimeSpan.FromMilliseconds(timeoutMs), DispatcherPriority.Normal, (_, _) => { Log.Debug("genie: no picture in time"); Finish(false); }, ui);
            timeout.Start();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or ObjectDisposedException)
        {
            Log.Warn("genie: no picture", ex);
            Finish(false);
        }
    }

    static (int w, int h) FrameSize(IntPtr window)
    {
        var f = Native.FrameBounds(window);
        return (f.Right - f.Left, f.Bottom - f.Top);
    }

    static IntPtr Host()
    {
        if (!_hostRegistered)
        {
            _hostProc = static (h, msg, w, l) => msg == Native.WM_MOUSEACTIVATE ? new IntPtr(Native.MA_NOACTIVATE) : Native.DefWindowProc(h, msg, w, l);
            var wc = new Native.WNDCLASSEX { cbSize = Marshal.SizeOf<Native.WNDCLASSEX>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_hostProc), hInstance = Native.GetModuleHandle(null), lpszClassName = HostClass };
            if (Native.RegisterClassEx(ref wc) == 0) throw new InvalidOperationException("RegisterClassEx failed: " + Marshal.GetLastWin32Error());
            _hostRegistered = true;
        }
        long ex = Native.WS_EX_NOREDIRECTIONBITMAP | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW;
        var h = Native.CreateWindowEx((int)ex, HostClass, "", Native.WS_POPUP, -32000, -32000, 1, 1, IntPtr.Zero, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero);
        if (h == IntPtr.Zero) throw new InvalidOperationException("CreateWindowEx failed: " + Marshal.GetLastWin32Error());
        return h;
    }

    /// <summary>The frame's top left <paramref name="w"/> × <paramref name="h"/> as the picture, with its smaller sizes (the funnel's neck). Capture thread.</summary>
    bool Keep(IDirect3DSurface surface, int w, int h, int gen, Func<bool> cancelled)
    {
        if (_disposed || cancelled() || Volatile.Read(ref _captureGen) != gen) return false;
        IntPtr frame = Texture(surface);
        if (frame == IntPtr.Zero || w <= 0 || h <= 0) return false;
        try
        {
            lock (_f.Gpu)
            {
                if (_disposed || cancelled() || Volatile.Read(ref _captureGen) != gen || _f.Generation != _generation || _f.Device == IntPtr.Zero || _f.Context == IntPtr.Zero) return false;
                IntPtr device = _f.Device, context = _f.Context;
                var dv = *(void***)device;
                var cv = *(void***)context;
                ReleasePicture();
                var td = new Texture2DDesc { Width = (uint)w, Height = (uint)h, MipLevels = 0, ArraySize = 1, Format = Bgra8, SampleCount = 1, BindFlags = 0x8 | 0x20 /*SHADER_RESOURCE|RENDER_TARGET*/, MiscFlags = 0x1 /*GENERATE_MIPS*/ };
                IntPtr tex, view;
                Marshal.ThrowExceptionForHR(((delegate* unmanaged<IntPtr, Texture2DDesc*, IntPtr, IntPtr*, int>)dv[5])(device, &td, IntPtr.Zero, &tex)); // CreateTexture2D
                _picture = tex;
                Marshal.ThrowExceptionForHR(((delegate* unmanaged<IntPtr, IntPtr, void*, IntPtr*, int>)dv[7])(device, tex, null, &view)); // CreateShaderResourceView
                _pictureView = view;
                var box = new Box { Right = (uint)w, Bottom = (uint)h, Back = 1 };
                ((delegate* unmanaged<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, Box*, void>)cv[46])(context, _picture, 0, 0, 0, 0, frame, 0, &box); // CopySubresourceRegion
                ((delegate* unmanaged<IntPtr, IntPtr, void>)cv[54])(context, _pictureView); // GenerateMips
                PictureWidth = w;
                PictureHeight = h;
            }
            return true;
        }
        finally { Marshal.Release(frame); }
    }

    // ---- drawing --------------------------------------------------------------------------------------------------

    /// <summary>A drawing surface of <paramref name="w"/> × <paramref name="h"/> pixels for the mesh.</summary>
    public CompositionDrawingSurface Surface(int w, int h) =>
        _f.Graphics.CreateDrawingSurface(new Windows.Foundation.Size(w, h), DirectXPixelFormat.B8G8R8A8UIntNormalized, DirectXAlphaMode.Premultiplied);

    /// <summary>
    /// Draws the picture as the mesh whose lines end at <paramref name="ends"/> (pixels in the surface, Core's
    /// GenieMotion.Outline less the surface's place) into the whole <paramref name="w"/> × <paramref name="h"/> surface.
    /// False before a picture is taken. UI thread.
    /// </summary>
    public bool Draw(CompositionDrawingSurface surface, int w, int h, (double X0, double Y0, double X1, double Y1)[] ends, DockEdge edge)
    {
        if (ends.Length < 2 || ends.Length > Core.Wm.GenieMotion.Rows + 1) return false;
        try
        {
            lock (_f.Gpu)
            {
                if (_disposed || _f.Generation != _generation || _pictureView == IntPtr.Zero || _f.Device == IntPtr.Zero || _f.Context == IntPtr.Zero) return false;
                IntPtr unk = ((IWinRTObject)surface).NativeObject.ThisPtr;
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unk, in IID_ICompositionDrawingSurfaceInterop, out IntPtr interop));
                try
                {
                    var iv = *(void***)interop;
                    IntPtr texture;
                    POINT offset;
                    Guid iid = IID_ID3D11Texture2D;
                    Marshal.ThrowExceptionForHR(((delegate* unmanaged<IntPtr, IntPtr, Guid*, IntPtr*, POINT*, int>)iv[3])(interop, IntPtr.Zero, &iid, &texture, &offset)); // BeginDraw
                    bool failed = true;
                    try
                    {
                        IntPtr device = _f.Device, rtv;
                        Marshal.ThrowExceptionForHR(((delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr*, int>)(*(void***)device)[9])(device, texture, IntPtr.Zero, &rtv)); // CreateRenderTargetView
                        try { Mesh(rtv, offset.X, offset.Y, w, h, ends, edge); }
                        finally { Marshal.Release(rtv); }
                        failed = false;
                    }
                    finally
                    {
                        Marshal.Release(texture);
                        int endHr = ((delegate* unmanaged<IntPtr, int>)iv[4])(interop); // EndDraw
                        if (!failed) Marshal.ThrowExceptionForHR(endHr);
                    }
                }
                finally { Marshal.Release(interop); }
            }
            return true;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException)
        {
            if (DeviceRecovery.IsLost(ex.HResult)) _f.RequestCheck();
            Log.Warn("genie: draw failed", ex);
            return false;
        }
    }

    void Mesh(IntPtr target, int left, int top, int w, int h, (double X0, double Y0, double X1, double Y1)[] ends, DockEdge edge)
    {
        IntPtr context = _f.Context;
        var cv = *(void***)context;
        var k = new Constants { SizeX = w, SizeY = h, Rows = ends.Length - 1, Edge = edge switch { DockEdge.Left => 1, DockEdge.Right => 2, _ => 0 } };
        for (int i = 0; i < ends.Length; i++)
        {
            k.Ends[4 * i] = (float)ends[i].X0; k.Ends[4 * i + 1] = (float)ends[i].Y0;
            k.Ends[4 * i + 2] = (float)ends[i].X1; k.Ends[4 * i + 3] = (float)ends[i].Y1;
        }
        ((delegate* unmanaged<IntPtr, IntPtr, uint, IntPtr, Constants*, uint, uint, void>)cv[48])(context, _constants, 0, IntPtr.Zero, &k, 0, 0); // UpdateSubresource
        var vp = new Viewport { X = left, Y = top, W = w, H = h, MaxDepth = 1 };
        IntPtr samp = _sampler, cb = _constants, view = _pictureView;
        ((delegate* unmanaged<IntPtr, uint, IntPtr*, IntPtr, void>)cv[33])(context, 1, &target, IntPtr.Zero); // OMSetRenderTargets
        ((delegate* unmanaged<IntPtr, IntPtr, void>)cv[43])(context, _rasterizer); // RSSetState
        ((delegate* unmanaged<IntPtr, uint, Viewport*, void>)cv[44])(context, 1, &vp); // RSSetViewports
        ((delegate* unmanaged<IntPtr, IntPtr, void>)cv[17])(context, IntPtr.Zero); // IASetInputLayout
        ((delegate* unmanaged<IntPtr, uint, void>)cv[24])(context, 4 /*TRIANGLELIST*/); // IASetPrimitiveTopology
        // The surface's part cleared.
        ((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, uint, void>)cv[11])(context, _full, null, 0); // VSSetShader
        ((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, uint, void>)cv[9])(context, _clear, null, 0); // PSSetShader
        ((delegate* unmanaged<IntPtr, uint, uint, void>)cv[13])(context, 3, 0); // Draw
        // The mesh.
        ((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, uint, void>)cv[11])(context, _vs, null, 0); // VSSetShader
        ((delegate* unmanaged<IntPtr, uint, uint, IntPtr*, void>)cv[7])(context, 0, 1, &cb); // VSSetConstantBuffers
        ((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, uint, void>)cv[9])(context, _ps, null, 0); // PSSetShader
        ((delegate* unmanaged<IntPtr, uint, uint, IntPtr*, void>)cv[8])(context, 0, 1, &view); // PSSetShaderResources
        ((delegate* unmanaged<IntPtr, uint, uint, IntPtr*, void>)cv[10])(context, 0, 1, &samp); // PSSetSamplers
        ((delegate* unmanaged<IntPtr, uint, uint, IntPtr*, void>)cv[16])(context, 0, 1, &cb); // PSSetConstantBuffers
        ((delegate* unmanaged<IntPtr, uint, uint, void>)cv[13])(context, (uint)((ends.Length - 1) * 6), 0); // Draw
        // Let the target and the picture go (before EndDraw).
        ((delegate* unmanaged<IntPtr, uint, IntPtr*, IntPtr, void>)cv[33])(context, 0, null, IntPtr.Zero); // OMSetRenderTargets
        ((delegate* unmanaged<IntPtr, IntPtr, void>)cv[43])(context, IntPtr.Zero); // RSSetState
        view = IntPtr.Zero;
        ((delegate* unmanaged<IntPtr, uint, uint, IntPtr*, void>)cv[8])(context, 0, 1, &view); // PSSetShaderResources
    }

    // ---- capture helpers (as LensCapture's) ------------------------------------------------------------------------

    static GraphicsCaptureItem WindowItem(IntPtr hwnd)
    {
        const string cls = "Windows.Graphics.Capture.GraphicsCaptureItem";
        Marshal.ThrowExceptionForHR(WindowsCreateString(cls, cls.Length, out var h));
        IntPtr factory;
        try { Marshal.ThrowExceptionForHR(RoGetActivationFactory(h, in IID_IGraphicsCaptureItemInterop, out factory)); }
        finally { WindowsDeleteString(h); }
        try
        {
            IntPtr raw;
            Guid iid = IID_IGraphicsCaptureItem;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)(*(void***)factory)[3])(factory, hwnd, &iid, &raw)); // CreateForWindow
            var item = GraphicsCaptureItem.FromAbi(raw);
            Marshal.Release(raw);
            return item;
        }
        finally { Marshal.Release(factory); }
    }

    static IDirect3DDevice WinRtDevice(IntPtr device)
    {
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device, in IID_IDXGIDevice, out var dxgi));
        try
        {
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out var inspectable));
            var d3d = MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
            Marshal.Release(inspectable);
            return d3d;
        }
        finally { Marshal.Release(dxgi); }
    }

    static IntPtr Texture(IDirect3DSurface surface)
    {
        var unknown = ((IWinRTObject)surface).NativeObject.ThisPtr;
        if (Marshal.QueryInterface(unknown, in IID_IDirect3DDxgiInterfaceAccess, out var access) < 0) return IntPtr.Zero;
        IntPtr texture;
        Guid tid = IID_ID3D11Texture2D;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(void***)access)[3])(access, &tid, &texture); // GetInterface
        Marshal.Release(access);
        return hr < 0 ? IntPtr.Zero : texture;
    }

    /// <summary>Lets the picture go once a run is over (a maximized window's is some 10 MB on the GPU).</summary>
    public void ForgetPicture()
    {
        lock (_f.Gpu)
        {
            if (!_disposed) ReleasePicture();
        }
    }

    void ReleasePicture()
    {
        if (_pictureView != IntPtr.Zero) { Marshal.Release(_pictureView); _pictureView = IntPtr.Zero; }
        if (_picture != IntPtr.Zero) { Marshal.Release(_picture); _picture = IntPtr.Zero; }
        PictureWidth = PictureHeight = 0;
    }

    public void Dispose()
    {
        lock (_f.Gpu)
        {
            if (_disposed) return;
            _disposed = true;
            Interlocked.Increment(ref _captureGen);
            ReleasePicture();
            foreach (var p in new[] { _constants, _rasterizer, _sampler, _clear, _full, _ps, _vs })
                if (p != IntPtr.Zero) Marshal.Release(p);
        }
    }
}
