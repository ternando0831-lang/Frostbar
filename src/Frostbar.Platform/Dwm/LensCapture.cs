using System.Runtime.InteropServices;
using System.Windows.Threading;
using Frostbar.Core.Shell;
using Frostbar.Platform.Infrastructure;
using Frostbar.Platform.Interop;
using Windows.Foundation.Metadata;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.UI.Composition;
using WinRT;

namespace Frostbar.Platform.Dwm;

/// <summary>
/// One plate's lens (a <see cref="WindowBackdrop"/>'s): where the plate is on the screen, its look, and the surface the
/// lens is drawn on. Its fields belong to the UI thread, except <see cref="Pending"/>, which the capture's thread sets.
/// </summary>
public sealed class LensTarget
{
    internal readonly Plate Plate;
    /// <summary>Leaves the plate's windows out of DDA-only or full screen capture, or puts them back: (on, ddaOnly).</summary>
    internal readonly Action<bool, bool> Exclude;
    internal LensStyle Style;
    /// <summary>Dark glass (the bright behind it held down) or light (the dark raised).</summary>
    internal bool Dark = true;
    /// <summary>The plate on the screen (pixels).</summary>
    internal ScreenRect Rect;
    internal float Radius;
    internal double Scale = 1;
    internal bool Visible;
    internal CompositionDrawingSurface? Surface;
    internal CompositionSurfaceBrush? Brush;
    internal int SurfaceW, SurfaceH;
    internal bool Shown;
    /// <summary>Shown as the lens last heard (to know when it appears).</summary>
    internal bool Seen;
    /// <summary>When it last became visible (Stopwatch ticks): a lens drawn at once comes with its plate, not over 0.15 s.</summary>
    internal long VisibleSince;
    /// <summary>The picture shown while a larger one is made for the plate (let go once that is drawn).</summary>
    internal CompositionDrawingSurface? RetiredSurface;
    internal CompositionSurfaceBrush? RetiredBrush;
    internal int Pending;
    /// <summary>Current exclusion requested by this target: 0 = none, 1 = DDA only (WCA), 2 = all capture (WDA).</summary>
    internal int ExcludedMode;
    /// <summary>Whether the plate's window is out of the active capture path now (ddaOnly => bool).</summary>
    internal Func<bool, bool>? WindowExcluded;

    /// <summary>
    /// Told what is behind the plate each time it is read (after a drawing, when the UI thread is free): the mean of
    /// its brightness, 0–1, and how far it varies over the plate (the standard deviation). What the plate's shadow
    /// goes by (Core's ShadowDepth, 2026-11-10); read for a plate without a tone too (the light appearance).
    /// </summary>
    internal Action<double, double>? Behind;
    /// <summary>The glass suits what is behind it (item 4): its tone, judged from what the lens reads; null: it keeps <see cref="Dark"/>.</summary>
    internal GlassTone? Tone;
    /// <summary>Told when <see cref="Tone"/> turns (true: dark now), UI thread; the lens is drawn again in it after.</summary>
    internal Action<bool>? Turned;
    /// <summary>Sampled for its tone and not read yet, and where (pixels on the monitor: it may have moved since).</summary>
    internal bool Sampled;
    internal ScreenRect SampledAt;
    internal ScreenRect SampledRect;
    internal long SampledFrameId = -1;
    internal bool Growing;

    internal bool NeedsSample(long latestId) => LensToneSampling.ShouldSample(
        Tone != null, Tone != null && double.IsNaN(Tone.Luma), Behind != null, Growing, SampledFrameId == latestId, SampledRect == Rect);

    // Last drawn geometry and appearance for dirty-checking within a captured frame.
    internal ScreenRect DrawnRect;
    internal float DrawnRadius;
    internal double DrawnScale = double.NaN;
    internal LensStyle DrawnStyle;
    internal bool DrawnDark;
    internal float DrawnPresence = float.NaN;
    internal float? DrawnLightTurn;
    internal float DrawnJoinBlend = float.NaN;
    internal (float r, float g, float b, float a) DrawnJoinTint;
    internal (ScreenRect rect, float radius)[] DrawnNeighbours = [];
    internal long DrawnFrameId = -1;

    internal bool NeedsRedraw(long latestId)
    {
        if (!Shown || Surface == null || DrawnFrameId != latestId) return true;
        if (NeedsSample(latestId)) return true;
        return NeedsRepaint()
            || DrawnRect != Rect
            || DrawnRadius != Radius
            || DrawnScale != Scale
            || DrawnStyle != Style
            || DrawnDark != Dark
            || DrawnJoinBlend != JoinBlend
            || DrawnJoinTint != JoinTint
            || !SameNeighbours(DrawnNeighbours, Neighbours);
    }

    internal bool NeedsRepaint() =>
        !Shown || Surface == null || DrawnPresence != Presence || DrawnLightTurn != LightTurn;

    internal void RecordRepaint()
    {
        DrawnPresence = Presence;
        DrawnLightTurn = LightTurn;
    }

    internal void RecordDrawn(long frameId)
    {
        DrawnFrameId = frameId;
        DrawnRect = Rect;
        DrawnRadius = Radius;
        DrawnScale = Scale;
        DrawnStyle = Style;
        DrawnDark = Dark;
        DrawnPresence = Presence;
        DrawnLightTurn = LightTurn;
        DrawnJoinBlend = JoinBlend;
        DrawnJoinTint = JoinTint;
        DrawnNeighbours = Neighbours;
    }

    static bool SameNeighbours((ScreenRect rect, float radius)[] a, (ScreenRect rect, float radius)[] b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (a[i].rect != b[i].rect || a[i].radius != b[i].radius) return false;
        return true;
    }

    internal LensTarget(Plate plate, Action<bool, bool> exclude)
    {
        Plate = plate;
        Exclude = exclude;
    }

    // Fitted to the plate: a small piece (macOS 27's Control Center) is all dome, a menu has a rounded rim and more frost.
    internal LensLook ReadLook => LensCapture.RimOverride is { } rim
        ? Fitted with { Specular = rim.specular, Contact = rim.contact }
        : Fitted;

    LensLook Fitted
    {
        get
        {
            var look = LensLook.For(Style, Scale, Dark).Fit(Math.Min(Rect.Right - Rect.Left, Rect.Bottom - Rect.Top));
            return LensCapture.BendOverride is { } bend ? look with { RimBend = (float)(bend.bend * Scale), RimWidth = (float)(bend.width * Scale) } : look;
        }
    }

    /// <summary>
    /// How much of the glass is there (0–1): the plate materializing by its lens (the user's "A レンズの強さで実体化",
    /// 2026-10-23). What the lens reads (and what reaches it) is the whole look's: the look drawn is part of the way in.
    /// </summary>
    internal float Presence = 1;

    /// <summary>
    /// Optional light-direction override (radians) independent of <see cref="Presence"/>: when set, replaces the
    /// <see cref="LensLook.LightTurn"/> from <see cref="LensLook.At"/> so a panel's rim light can sweep across the full
    /// materialize duration even after <see cref="Presence"/> has reached 1.
    /// </summary>
    internal float? LightTurn;

    /// <summary>
    /// Joined with its neighbours (Core's LiquidJoin; WindowBackdrop sets them as its pieces come and go): how far
    /// their shapes run together, pixels (0: not joined), the neighbours' rectangles on the screen with their radii,
    /// and the plate's tint (the lens draws it while joined).
    /// </summary>
    internal float JoinBlend;
    internal (ScreenRect rect, float radius)[] Neighbours = [];
    internal (float r, float g, float b, float a) JoinTint;

    /// <summary>How far beyond the plate its joined drawing reaches, pixels (0: not joined).</summary>
    internal int JoinMargin => JoinBlend > 0 && Neighbours.Length > 0 ? LiquidJoin.Margin(JoinBlend) : 0;

    /// <summary>The join as the lens is drawn: the neighbours in the drawn area's pixels (the plate grown by the margin).</summary>
    internal LensJoin? Join()
    {
        int m = JoinMargin;
        if (m == 0) return null;
        int ox = Rect.Left - m, oy = Rect.Top - m;
        var others = new JoinBox[Math.Min(Neighbours.Length, LensJoin.Most)];
        for (int i = 0; i < others.Length; i++)
        {
            var (r, radius) = Neighbours[i];
            others[i] = new JoinBox((r.Left + r.Right) / 2f - ox, (r.Top + r.Bottom) / 2f - oy, (r.Right - r.Left) / 2f, (r.Bottom - r.Top) / 2f, radius);
        }
        return new LensJoin(m, JoinBlend, others, (JoinTint.r, JoinTint.g, JoinTint.b, JoinTint.a * Math.Clamp(Presence, 0, 1)));
    }

    /// <summary>The look drawn now: the plate's, part of the way in (<see cref="Presence"/>), with any independent <see cref="LightTurn"/>.</summary>
    internal LensLook Look
    {
        get
        {
            var look = Presence >= 1 ? ReadLook : ReadLook.At(Presence);
            return LightTurn is { } turn ? look with { LightTurn = turn } : look;
        }
    }

    /// <summary>Times it was drawn again for its presence alone (diagnostics).</summary>
    internal int PresenceDraws;

    /// <summary>The presence it was drawn at, last 64 times, with when (Stopwatch ms) and whether drawn (diagnostics "lens-trace").</summary>
    internal readonly Queue<(double ms, float presence, bool drawn)> Trace = new();
}

/// <summary>
/// Liquid Glass's lens (ADR-016, S31, S41): what is behind the shell's glass bends at the plates' rims. The backdrop
/// Windows gives a composition plate is already blurred and cannot be transformed (2026-10-12), so the lens reads the
/// screen itself:
/// <list type="bullet">
/// <item>Primary backend (<see cref="LensBackend.Dda"/>): DXGI Desktop Duplication (<c>IDXGIOutput1::DuplicateOutput</c>)
/// on the shared monitor GPU with <c>WCA_EXCLUDED_FROM_DDA</c>, keeping the shell's glass visible in WGC (Snipping Tool /
/// screen sharing) and BitBlt screenshots.</item>
/// <item>Fallback backend (<see cref="LensBackend.Wgc"/>): Windows.Graphics.Capture with <c>WDA_EXCLUDEFROMCAPTURE</c>
/// when DDA cannot bind (e.g. Hybrid GPU redirected onto a discrete adapter without a power-saving GPU preference).</item>
/// </list>
/// </summary>
public sealed class LensCapture : IDisposable
{
    [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels, uint count, uint sdk, out IntPtr device, out int level, out IntPtr context);
    [DllImport("d3d11.dll")] static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);
    [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(in Guid iid, out IntPtr factory);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevices(string? device, uint index, ref DISPLAY_DEVICE dd, uint flags);
    [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr classId, in Guid iid, out IntPtr factory);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] static extern int WindowsCreateString(string s, int length, out IntPtr hstring);
    [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr hstring);

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct DXGI_OUTDUPL_FRAME_INFO
    {
        public long LastPresentTime;
        public long LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced;
        public int ProtectedContentMaskedOut;
        public POINT PointerPosition;
        public int PointerVisible;
        public uint TotalMetadataBufferSize;
        public uint PointerShapeBufferSize;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct DXGI_OUTDUPL_MOVE_RECT { public int SrcX, SrcY; public RECT Dst; }
    [StructLayout(LayoutKind.Sequential)]
    struct Texture2DDesc { public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CpuAccessFlags, MiscFlags; }
    [StructLayout(LayoutKind.Sequential)]
    struct D3D11Box { public uint Left, Top, Front, Right, Bottom, Back; }

    static readonly Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    static readonly Guid IID_IDXGIDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    static readonly Guid IID_IDXGIOutput1 = new("00cddea8-939b-4b83-a340-a685226666cc");
    static readonly Guid IID_IGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    static readonly Guid IID_IGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    static readonly Guid IID_IDirect3DDxgiInterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
    static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    const int DXGI_ERROR_NOT_FOUND = unchecked((int)0x887A0002);
    const int DXGI_ERROR_WAIT_TIMEOUT = unchecked((int)0x887A0027);
    const int DXGI_ERROR_ACCESS_LOST = unchecked((int)0x887A0026);
    const int DXGI_ERROR_UNSUPPORTED = unchecked((int)0x887A0004);
    const int DXGI_ERROR_NOT_CURRENTLY_AVAILABLE = unchecked((int)0x887A0022);
    const int DXGI_ERROR_SESSION_DISCONNECTED = unchecked((int)0x887A0028);
    const int E_ACCESSDENIED = unchecked((int)0x80070005);

    /// <summary>Whether the lens may run in this process: set once at start-up (the PC can, and the shell wants it).</summary>
    public static bool Available { get; set; }

    /// <summary>Active or probed lens capture backend (<see cref="LensBackend.Dda"/> keeps glass visible in screenshots).</summary>
    public static LensBackend Backend { get; private set; }

    /// <summary>Diagnostic override (FROSTBAR_E2E_LENS_BACKEND=dda|wgc); null selects DDA first with WGC fallback.</summary>
    public static LensBackend? ForcedBackend { get; set; }

    /// <summary>True when DDA probe failed with DXGI_ERROR_UNSUPPORTED due to Optimus/Hybrid GPU redirection.</summary>
    public static bool HybridGpuNeedsPreference { get; private set; }

    /// <summary>True when the lens uses DDA + WCA_EXCLUDED_FROM_DDA (glass stays visible in screenshots and WGC screen share).</summary>
    public static bool UsingDda => Current?._usingDda ?? (Backend == LensBackend.Dda);

    /// <summary>
    /// A spec's rim in place of the look's (diagnostics: FROSTBAR_E2E_LENS_RIM, the candidates photographed side by side,
    /// 2026-11-06): the bright line's and the dark line's strength. Set once at start-up; null: the look's own.
    /// </summary>
    public static (float specular, float contact)? RimOverride { get; set; }

    /// <summary>
    /// A spec's bend at the rim (diagnostics: FROSTBAR_E2E_LENS_BEND, the candidates photographed side by side,
    /// 2026-11-10): how far in the rim reads at the edge and within how far of it, in DIPs (Core's LensLook.RimBend).
    /// Set once at start-up; null: the look's own.
    /// </summary>
    public static (float bend, float width)? BendOverride { get; set; }

    /// <summary>
    /// The least time between two frames while what is behind a plate changes, ms (33: 30 a second). A spec's shell can
    /// have another (diagnostics: FROSTBAR_E2E_LENS_PACE; `lens-pace` measures what following faster costs, 2026-11-10).
    /// </summary>
    public static int FastMs { get; set; } = 33;

    /// <summary>
    /// The least time between two frames while what is behind a plate moves on and on, ms (<see cref="Follow"/>): 8,
    /// under half a frame of a 60 Hz display, so that every composed frame comes (16 gave 50 a second). A spec's shell
    /// can have another, or none of it (FROSTBAR_E2E_LENS_SMOOTH; at or over <see cref="FastMs"/>: never faster than that).
    /// </summary>
    public static int SmoothMs { get; set; } = 8;

    /// <summary>The lens of this process, made the first time a plate asks for it (UI thread).</summary>
    public static LensCapture? Current { get; private set; }

    internal static LensCapture? For(Dispatcher ui) => Available ? Current ??= new LensCapture(ui) : null;

    /// <summary>Probes available lens capture backends on this process (DDA preferred, WGC fallback).</summary>
    public static LensBackend Probe()
    {
        HybridGpuNeedsPreference = false;
        bool tryDda = ForcedBackend != LensBackend.Wgc;
        bool tryWgc = ForcedBackend != LensBackend.Dda;
        if (tryDda && ProbeDda())
        {
            Backend = LensBackend.Dda;
            return LensBackend.Dda;
        }
        if (tryWgc && SupportedWgc())
        {
            Backend = LensBackend.Wgc;
            return LensBackend.Wgc;
        }
        Backend = LensBackend.None;
        return LensBackend.None;
    }

    /// <summary>Whether any lens capture backend is supported on this PC.</summary>
    public static bool Supported() => Probe() != LensBackend.None;

    /// <summary>Whether Windows.Graphics.Capture supports dirty regions (Windows 11 24H2 and later).</summary>
    static bool SupportedWgc()
    {
        try
        {
            return GraphicsCaptureSession.IsSupported()
                && ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "DirtyRegionMode");
        }
        catch (Exception ex) when (ex is COMException or TypeLoadException or InvalidCastException) { return false; }
    }

    static unsafe bool ProbeDda()
    {
        IntPtr primaryMon = MonitorFromPoint(default, 1 /*MONITOR_DEFAULTTOPRIMARY*/);
        if (CreateDXGIFactory1(in IID_IDXGIFactory1, out IntPtr factory) < 0) return false;
        try
        {
            var enumAdapters = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(IntPtr**)factory)[7];
            byte* adapterDesc = stackalloc byte[304];
            byte* outputDesc = stackalloc byte[96];
            for (uint a = 0; ; a++)
            {
                IntPtr adapter;
                if (enumAdapters(factory, a, &adapter) < 0) break;
                try
                {
                    var getAdapterDesc = (delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)(*(IntPtr**)adapter)[8];
                    uint dxgiVen = 0, dxgiDev = 0;
                    if (getAdapterDesc(adapter, adapterDesc) >= 0)
                    {
                        dxgiVen = *(uint*)(adapterDesc + 256);
                        dxgiDev = *(uint*)(adapterDesc + 260);
                    }
                    var enumOutputs = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(IntPtr**)adapter)[7];
                    for (uint o = 0; ; o++)
                    {
                        IntPtr output;
                        if (enumOutputs(adapter, o, &output) < 0) break;
                        try
                        {
                            var getOutputDesc = (delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)(*(IntPtr**)output)[7];
                            if (getOutputDesc(output, outputDesc) < 0 || *(IntPtr*)(outputDesc + 88) != primaryMon) continue;
                            // DXGI_OUTPUT_DESC.Rotation at byte 84: rotated monitors fall back to WGC (which rotates in DWM).
                            if (!DdaCopyPlan.IsSupportedRotation(*(int*)(outputDesc + 84))) continue;
                            string devName = new((char*)outputDesc);
                            int hr = D3D11CreateDevice(adapter, 0 /*UNKNOWN*/, IntPtr.Zero, 0x20 /*BGRA*/, IntPtr.Zero, 0, 7, out IntPtr dev, out _, out IntPtr ctx);
                            if (hr < 0) continue;
                            try
                            {
                                if (Marshal.QueryInterface(output, in IID_IDXGIOutput1, out IntPtr o1) < 0) continue;
                                try
                                {
                                    var dup = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)(*(IntPtr**)o1)[22];
                                    IntPtr dupl;
                                    hr = dup(o1, dev, &dupl);
                                    if (hr >= 0)
                                    {
                                        Marshal.Release(dupl);
                                        return true;
                                    }
                                    if (hr == DXGI_ERROR_UNSUPPORTED)
                                    {
                                        var (gdiVen, gdiDev) = PrimaryGdiPciIds(devName);
                                        if (DdaCopyPlan.NeedsPowerSavingGpuPreference(gdiVen, gdiDev, dxgiVen, dxgiDev))
                                            HybridGpuNeedsPreference = true;
                                    }
                                }
                                finally { Marshal.Release(o1); }
                            }
                            finally { Marshal.Release(ctx); Marshal.Release(dev); }
                        }
                        finally { Marshal.Release(output); }
                    }
                }
                finally { Marshal.Release(adapter); }
            }
            return false;
        }
        finally { Marshal.Release(factory); }
    }

    static (uint vendor, uint device) PrimaryGdiPciIds(string displayName)
    {
        var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        for (uint i = 0; EnumDisplayDevices(null, i, ref dd, 0); i++, dd.cb = Marshal.SizeOf<DISPLAY_DEVICE>())
        {
            if (!string.Equals(dd.DeviceName, displayName, StringComparison.OrdinalIgnoreCase)) continue;
            uint Hex(string key)
            {
                int at = dd.DeviceID.IndexOf(key, StringComparison.OrdinalIgnoreCase);
                return at >= 0 && at + key.Length + 4 <= dd.DeviceID.Length
                    && uint.TryParse(dd.DeviceID.AsSpan(at + key.Length, 4), System.Globalization.NumberStyles.HexNumber, null, out uint v) ? v : 0;
            }
            return (Hex("VEN_"), Hex("DEV_"));
        }
        return (0, 0);
    }

    static unsafe int OpenDdaOnDevice(IntPtr device, IntPtr monitor, out IntPtr dupl, out int width, out int height)
    {
        dupl = IntPtr.Zero;
        width = height = 0;
        // Read the D3D11 device's adapter LUID, then enumerate outputs via a fresh IDXGIFactory1 so DisplayPort
        // reconnects / monitor hot-plugs never hit a stale factory snapshot tied to IDXGIDevice::GetAdapter().
        int hr = Marshal.QueryInterface(device, in IID_IDXGIDevice, out IntPtr dxgiDev);
        if (hr < 0) return hr;
        long deviceLuid;
        try
        {
            // IDXGIDevice::GetAdapter = slot 7; IDXGIAdapter::GetDesc = slot 8 (AdapterLuid at byte 296).
            var getAdapter = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)dxgiDev)[7];
            IntPtr devAdapter;
            hr = getAdapter(dxgiDev, &devAdapter);
            if (hr < 0) return hr;
            try
            {
                byte* devDesc = stackalloc byte[304];
                var getDevDesc = (delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)(*(IntPtr**)devAdapter)[8];
                hr = getDevDesc(devAdapter, devDesc);
                if (hr < 0) return hr;
                deviceLuid = *(long*)(devDesc + 296);
            }
            finally { Marshal.Release(devAdapter); }
        }
        finally { Marshal.Release(dxgiDev); }

        hr = CreateDXGIFactory1(in IID_IDXGIFactory1, out IntPtr factory);
        if (hr < 0) return hr;
        try
        {
            var enumAdapters = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(IntPtr**)factory)[7];
            byte* adapterDesc = stackalloc byte[304];
            byte* outputDesc = stackalloc byte[96];
            bool foundOnOtherAdapter = false;
            for (uint a = 0; ; a++)
            {
                IntPtr adapter;
                if (enumAdapters(factory, a, &adapter) < 0) break;
                try
                {
                    var getAdapterDesc = (delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)(*(IntPtr**)adapter)[8];
                    if (getAdapterDesc(adapter, adapterDesc) < 0) continue;
                    long adapterLuid = *(long*)(adapterDesc + 296);
                    var enumOutputs = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(IntPtr**)adapter)[7];
                    for (uint o = 0; ; o++)
                    {
                        IntPtr output;
                        if (enumOutputs(adapter, o, &output) < 0) break;
                        try
                        {
                            var getOutputDesc = (delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)(*(IntPtr**)output)[7];
                            if (getOutputDesc(output, outputDesc) < 0 || *(IntPtr*)(outputDesc + 88) != monitor) continue;
                            var match = DdaCopyPlan.MatchOutputAdapter(deviceLuid, adapterLuid, outputFound: true);
                            if (match == DdaAdapterMatch.DifferentAdapter)
                            {
                                foundOnOtherAdapter = true;
                                continue;
                            }
                            // DXGI_OUTPUT_DESC.Rotation at byte 84: rotated monitors emit unrotated DDA textures; fall back to WGC.
                            if (!DdaCopyPlan.IsSupportedRotation(*(int*)(outputDesc + 84))) return DXGI_ERROR_UNSUPPORTED;
                            RECT coords = *(RECT*)(outputDesc + 64);
                            hr = Marshal.QueryInterface(output, in IID_IDXGIOutput1, out IntPtr output1);
                            if (hr < 0) return hr;
                            try
                            {
                                var dup = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)(*(IntPtr**)output1)[22];
                                IntPtr d;
                                hr = dup(output1, device, &d);
                                if (hr < 0) return hr;
                                dupl = d;
                                width = coords.Right - coords.Left;
                                height = coords.Bottom - coords.Top;
                                return 0;
                            }
                            finally { Marshal.Release(output1); }
                        }
                        finally { Marshal.Release(output); }
                    }
                }
                finally { Marshal.Release(adapter); }
            }
            return foundOnOtherAdapter ? DXGI_ERROR_UNSUPPORTED : DXGI_ERROR_NOT_FOUND;
        }
        finally { Marshal.Release(factory); }
    }

    static unsafe IntPtr CreateDdaFrameTexture(IntPtr device, int width, int height)
    {
        var desc = new Texture2DDesc
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = 87 /*B8G8R8A8_UNORM*/,
            SampleCount = 1,
            Usage = 0 /*DEFAULT*/,
            BindFlags = 8 /*SHADER_RESOURCE*/,
        };
        IntPtr tex;
        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, Texture2DDesc*, IntPtr, IntPtr*, int>)(*(IntPtr**)device)[5])(device, &desc, IntPtr.Zero, &tex));
        return tex;
    }

    sealed record Snapshot(ScreenRect[] Own, ScreenRect[] Read, LensTarget[] Targets);

    readonly Dispatcher _ui;
    readonly List<LensTarget> _targets = new();
    SurfaceFactory _f;
    Shell.MonitorInfo _mon;
    LensGpu? _gpu;
    IDirect3DDevice? _d3d;
    Direct3D11CaptureFramePool? _pool;
    GraphicsCaptureSession? _session;
    sealed class DdaRun(IntPtr loopDevice, int deviceGen, AutoResetEvent wake)
    {
        public readonly IntPtr LoopDevice = loopDevice; // AddRef'd for DdaLoop; released in its finally
        public readonly int DeviceGen = deviceGen;
        public readonly AutoResetEvent Wake = wake;
        public bool WakeDisposed;
        public volatile bool Stop;
        public volatile bool DeviceReplaced;
        public Thread? Thread;
    }

    // DDA backend state (primary path: keeps shell windows visible in screenshots/WGC via WCA_EXCLUDED_FROM_DDA).
    readonly object _ddaWakeGate = new();
    bool _usingDda;
    DdaRun? _ddaRun;
    IntPtr _ddaFrame;
    int _ddaFrameGen;
    int _ddaW, _ddaH;
    bool _ddaHasBase;
    int _ddaUnexpectedExits;
    volatile Snapshot _snap = new([], [], []);
    int _whole, _drawQueued, _restartQueued;
    volatile bool _disposed;
    bool _frozen, _failed, _fullCopyNeeded;
    DispatcherTimer? _stopLater, _quiet;
    bool _fast;
    // A start waits for the shaders and for the shell to be idle.
    bool _startQueued, _startNow;
    // The newest frame, kept until the next one (under the factory's Gpu lock): what a plate is drawn from.
    Direct3D11CaptureFrame? _latest;
    long _latestId;
    long _latestQpcTicks;
    readonly LensCopyTracker _copyTracker = new();
    readonly List<ScreenRect> _changed = new(); // WGC capture thread's own (DdaLoop uses thread-local lists)
    long _frames, _reached, _draws, _errors, _starts, _remakes, _hides, _appears, _selfReads;
    string? _lastError;

    LensCapture(Dispatcher ui)
    {
        _ui = ui;
        _usingDda = Backend == LensBackend.Dda;
        _mon = Shell.Monitors.Primary();
        _f = SurfaceFactory.Shared(_mon);
        _f.DeviceReplaced += Rebuild;
        _ = LensGpu.Compiled; // off the UI thread from now
    }

    bool Running => _session != null || _ddaRun != null;

    /// <summary>Raised on the capture thread right after a new monitor frame is stored in <see cref="_latest"/>: (frameId, normalizedQpcTicks).</summary>
    internal event Action<long, long>? FrameCaptured;

    /// <summary>Whether this capture session is actively producing frames for <paramref name="monitorDevice"/>.</summary>
    internal bool IsCapturing(string monitorDevice) =>
        !_disposed && !_frozen && Running && string.Equals(_mon.Device, monitorDevice, StringComparison.OrdinalIgnoreCase);

    /// <summary>Current monotonically increasing frame id and normalized QPC capture timestamp (0 if unavailable).</summary>
    internal (long Id, long QpcTicks) LatestFrameInfo
    {
        get { lock (_f.Gpu) return (_latestId, _latestQpcTicks); }
    }

    /// <summary>
    /// Temporarily bumps capture pace to smooth (or fast) so a desktop switch delivers a fresh post-switch frame
    /// within one display refresh instead of waiting for the 2 fps quiet interval. UI thread.
    /// </summary>
    internal void WakeForTransition()
    {
        if (_disposed || _frozen || !Running) return;
        Busy();
        if (_pace < 2 && SmoothMs < FastMs)
        {
            Pace(2);
            _calm ??= new DispatcherTimer(TimeSpan.FromMilliseconds(LensFollow.CalmMs), DispatcherPriority.Background, (_, _) => { _calm!.Stop(); if (!_disposed && _pace == 2) Pace(1); }, _ui);
            _calm.Stop();
            _calm.Start();
        }
        SignalDdaWake();
    }

    void SignalDdaWake(DdaRun? run = null)
    {
        var target = run ?? _ddaRun;
        if (target == null) return;
        lock (_ddaWakeGate)
        {
            if (!target.WakeDisposed) target.Wake.Set();
        }
    }

    /// <summary>
    /// Copies a sub-rectangle of the latest captured monitor frame directly on the GPU into a new opaque
    /// <see cref="CompositionDrawingSurface"/>. Returns null if capture is not running on <paramref name="factory"/>,
    /// the region falls outside the captured texture, or the frame fails the freshness / post-switch timestamp check.
    /// When <paramref name="afterFrameId"/> &gt;= 0, validates with <see cref="Frostbar.Core.Wm.SpaceTransitionPlan.IsPostSwitchFrame"/>
    /// (allowing fallback to <c>_latestId &gt; afterFrameId</c> when <c>SystemRelativeTime</c> is normalized to 0);
    /// otherwise requires <c>_latestQpcTicks &gt; minQpcTicks</c> whenever <paramref name="minQpcTicks"/> &gt; 0. UI thread.
    /// </summary>
    internal (CompositionDrawingSurface Surface, long FrameId)? CopyLatestScreen(SurfaceFactory factory, int srcX, int srcY, int w, int h, long minQpcTicks = 0, long afterFrameId = -1)
    {
        if (_disposed || _frozen || !Running || !ReferenceEquals(_f, factory) || srcX < 0 || srcY < 0 || w <= 0 || h <= 0) return null;
        var surface = factory.TryCreateOpaqueSurface(w, h);
        if (surface == null) return null;
        bool ok = false;
        long id = -1;
        lock (_f.Gpu)
        {
            bool ddaReady = _ddaHasBase && _ddaFrame != IntPtr.Zero && _ddaFrameGen == _f.Generation && _f.Context != IntPtr.Zero;
            bool hasSource = _usingDda ? ddaReady : _latest != null;
            bool frameOk = hasSource && (afterFrameId >= 0
                ? Core.Wm.SpaceTransitionPlan.IsPostSwitchFrame(_latestId, afterFrameId, _latestQpcTicks, minQpcTicks)
                : minQpcTicks <= 0 || _latestQpcTicks > minQpcTicks);
            if (frameOk)
            {
                if (_usingDda)
                {
                    if (srcX + w <= _ddaW && srcY + h <= _ddaH)
                    {
                        ok = factory.CopyTextureRegionLocked(surface, _ddaFrame, srcX, srcY, w, h);
                        id = _latestId;
                    }
                }
                else
                {
                    var size = _latest!.ContentSize;
                    if (srcX + w <= size.Width && srcY + h <= size.Height)
                    {
                        IntPtr texture = Texture(_latest.Surface);
                        if (texture != IntPtr.Zero)
                        {
                            try
                            {
                                ok = factory.CopyTextureRegionLocked(surface, texture, srcX, srcY, w, h);
                                id = _latestId;
                            }
                            finally { Marshal.Release(texture); }
                        }
                    }
                }
            }
        }
        if (ok) return (surface, id);
        surface.Dispose();
        return null;
    }

    internal void Add(LensTarget t, bool update = true)
    {
        if (_disposed || _targets.Contains(t)) return;
        _targets.Add(t);
        // Not once the capture failed (no lens is drawn): every menu opened since was missing from screenshots and
        // screen sharing for the rest of the run (the failure gave back only the plates there then).
        if (!_frozen && !_failed) Exclude(t, true);
        if (update) Update(t);
    }

    /// <param name="withPlate">The plate goes with it (hidden or let go): nothing on the screen shows the lens going.</param>
    internal void Remove(LensTarget t, bool withPlate = false)
    {
        if (!_targets.Remove(t)) return;
        if (Tracing && t.Trace.Count > 0) _goneTraces.Add((new[] { t.Rect.Left, t.Rect.Top, t.Rect.Right, t.Rect.Bottom }, t.Trace.ToArray()));
        t.Trace.Clear();
        Exclude(t, false);
        ForgetSurface(t, counted: !withPlate);
        Publish();
        StopWhenUnused();
    }

    /// <summary>
    /// A target's say in its window's leaving capture, said once each way: a window with several plates (the
    /// Control Center's pieces) stays out while any of them has a lens. When switching exclusion mode (DDA WCA ↔ WGC WDA),
    /// the new exclusion is applied before the old one is released so the window is never momentarily captured.
    /// </summary>
    void Exclude(LensTarget t, bool on)
    {
        int want = on ? (_usingDda ? 1 : 2) : 0;
        int prev = t.ExcludedMode;
        if (prev == want) return;
        t.ExcludedMode = want;
        if (want != 0) t.Exclude(true, want == 1);
        if (prev != 0) t.Exclude(false, prev == 1);
    }

    /// <summary>The plate moved, changed size, look or visibility: it is drawn again at once (when shown). UI thread.</summary>
    internal void Update(LensTarget t) => UpdateBatch([t]);

    /// <summary>Updates several plates together (one snapshot publish, one batched copy/pyramid/tone read). UI thread.</summary>
    internal void UpdateBatch(IReadOnlyList<LensTarget> targets)
    {
        if (_disposed || targets.Count == 0) return;
        bool anyVisible = false, anyAppeared = false;
        for (int i = 0; i < targets.Count; i++)
        {
            var t = targets[i];
            bool appeared = t.Visible && !t.Seen;
            // Hidden: its tone waits for its next showing, and a reading still to come of what was behind it is dropped (it
            // made the hidden plate's "first reading", and it then kept its tone for 150 ms when it showed again).
            if (!t.Visible && t.Seen) { t.Tone?.Hidden(); t.Sampled = false; t.SampledFrameId = -1; t.SampledRect = default; }
            t.Seen = t.Visible;
            if (appeared) t.VisibleSince = System.Diagnostics.Stopwatch.GetTimestamp();
            if (t.Visible) anyVisible = true;
            if (appeared) anyAppeared = true;
        }
        Publish();
        if (anyVisible) Start(); else StopWhenUnused();
        if (anyAppeared) Busy(); // its picture may be up to a slow frame old: a fresh one soon
        List<LensTarget>? dirty = null;
        for (int i = 0; i < targets.Count; i++)
        {
            var t = targets[i];
            if (t.Visible && t.NeedsRedraw(_latestId))
            {
                dirty ??= new List<LensTarget>(targets.Count);
                dirty.Add(t);
            }
        }
        if (dirty != null) DrawBatch(dirty);
    }

    /// <summary>
    /// How often frames come (a running session takes a new MinUpdateInterval: S31 `lens interval`): each one costs the
    /// capture's thread 0.2–0.5 ms even when it reaches no plate, and something on the screen is nearly always changing
    /// (S31 `lens framecost`; 1.36% of a core at 30 a second, 2026-10-18 idle-cpu lens). So 2 a second while nothing
    /// reaches a plate, and 30 a second (what is behind followed smoothly) from a change that reaches one, or a plate
    /// appearing, until 3 s have passed quietly. (A maximized app that draws itself every few seconds behind the Dock
    /// keeps it fast nearly all the time: Claude's, 2026-10-19, seen in the diagnostics' "reaching". Not changed yet.) A plate that moves or
    /// changes size is drawn at once from the newest frame either way. UI thread.
    /// </summary>
    void Busy()
    {
        if (_disposed) return;
        if (_pace == 0) Pace(1);
        _quiet ??= new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) => { _quiet!.Stop(); if (!_disposed) Pace(0); }, _ui);
        _quiet.Stop();
        _quiet.Start();
    }

    /// <summary>
    /// What moves on and on behind a plate (a video, a page scrolling) is followed at the display's pace: at 33 ms the
    /// lens was drawn 25 times a second for 60 frames of it, two and three frames apart by turns (2026-11-10,
    /// `lens-pace`: 8 ms gives 60 a second; 16 only 50). It costs twice the share of a core (4% to 8% while a bar swept
    /// beside the Dock), so only while it lasts: from the fourth change to reach a plate within a quarter of a second
    /// (a change every 100 ms or slower, a pet's idle animation, a caret, never gets there), until none has for a
    /// quarter of a second. Called for each drawing a frame asked for. UI thread.
    /// </summary>
    void Follow()
    {
        if (_disposed) return;
        bool onAndOn = _follow.Reached(System.Diagnostics.Stopwatch.GetTimestamp() * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
        if (_pace == 1 && onAndOn) Pace(2);
        if (_pace != 2) return;
        _calm ??= new DispatcherTimer(TimeSpan.FromMilliseconds(LensFollow.CalmMs), DispatcherPriority.Background, (_, _) => { _calm!.Stop(); if (!_disposed && _pace == 2) Pace(1); }, _ui);
        _calm.Stop();
        _calm.Start();
    }

    readonly LensFollow _follow = new();
    DispatcherTimer? _calm;

    /// <summary>The capture's pace: 0 quiet (2 frames a second), 1 following (30), 2 following what moves on and on (the display's).</summary>
    int _pace;

    void Pace(int pace)
    {
        if (!Running || _pace == pace) return;
        int prev = _pace;
        Volatile.Write(ref _pace, pace);
        _fast = pace > 0;
        if (pace == 2) _smooths++;
        if (_session != null)
        {
            try { _session.MinUpdateInterval = TimeSpan.FromMilliseconds(pace == 0 ? 500 : pace == 1 ? FastMs : Math.Min(FastMs, SmoothMs)); }
            catch (Exception ex) when (ex is COMException or InvalidCastException or ObjectDisposedException) { }
        }
        else if (_ddaRun != null && pace > prev)
        {
            SignalDdaWake();
        }
    }

    int _smooths;

    void Publish()
    {
        var shown = _targets.Where(t => t.Visible && !LensDamage.Empty(t.Rect)).ToArray();
        int ox = _mon.Bounds.Left, oy = _mon.Bounds.Top;
        ScreenRect OnMonitor(ScreenRect r) => new(r.Left - ox, r.Top - oy, r.Right - ox, r.Bottom - oy);
        _snap = new Snapshot(
            [.. shown.Select(t => LensDamage.Grow(OnMonitor(t.Rect), 2 + t.JoinMargin))], // its own drawing: the plate (and its anti-aliased rim, its join)
            [.. shown.Select(t => LensDamage.Grow(OnMonitor(t.Rect), t.ReadLook.Reach + t.JoinMargin))],
            shown);
    }

    void Start()
    {
        _stopLater?.Stop();
        if (_disposed || Running || _frozen || _failed || _startQueued || _targets.All(t => !t.Visible)) return;
        // Never in the middle of something: the shaders compile off the UI thread, and a capture starts once the shell is
        // idle (22–55 ms on the UI thread: at start-up, with the shaders, it made the installed shell's Dock 100 ms
        // slower to make, 2026-10-18 `startup lens`; and the Dock coming back over a full-screen app's end is moving).
        // Until then the plates show the blurred glass; the lens comes in when first drawn.
        var compiled = LensGpu.Compiled;
        if (!_startNow)
        {
            _startQueued = true;
            compiled.ContinueWith(_ => _ui.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                _startQueued = false;
                if (_disposed) return;
                _startNow = true;
                try { Start(); }
                finally { _startNow = false; }
                var vis = _targets.Where(t => t.Visible).ToArray();
                if (vis.Length > 0) DrawBatch(vis);
            }), TaskScheduler.Default);
            return;
        }
        if (compiled.IsFaulted)
        {
            _failed = true;
            _lastError = compiled.Exception?.InnerException?.Message;
            Log.Warn("lens: the shaders did not compile; the glass goes without its lens", compiled.Exception?.InnerException);
            foreach (var t in _targets) { Exclude(t, false); ForgetSurface(t); }
            return;
        }
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_usingDda)
        {
            if (TryStartDda(t0, out int ddaHr)) return;
            var kind = DdaCopyPlan.ClassifyOpenFailure(ddaHr, _f.Software);
            if (kind == DdaFailureKind.DeviceLost)
            {
                // Keep DDA active and wait for SurfaceFactory.CheckDevice -> Rebuild() on the new device.
                Log.Warn($"lens: DDA start saw lost GPU device (0x{ddaHr:X8}); requesting device check");
                _f.RequestCheck();
                return;
            }
            if (ForcedBackend != LensBackend.Dda && SupportedWgc())
            {
                Log.Warn($"lens: DDA unavailable (0x{ddaHr:X8}); falling back to WGC (glass will be hidden from screenshots)");
                SwitchToWgcBackend();
            }
            else
            {
                _failed = true;
                _lastError = $"DDA 0x{ddaHr:X8}";
                Log.Warn($"lens: DDA capture failed (0x{ddaHr:X8}); the glass goes without its lens");
                Stop();
                foreach (var t in _targets) { Exclude(t, false); ForgetSurface(t); }
                return;
            }
        }
        StartWgc(t0);
    }

    void SwitchToWgcBackend()
    {
        _usingDda = false;
        Backend = LensBackend.Wgc;
        if (!_frozen) foreach (var t in _targets) Exclude(t, true);
    }

    bool TryStartDda(long t0, out int hr)
    {
        hr = DXGI_ERROR_UNSUPPORTED;
        IntPtr loopDevice = IntPtr.Zero;
        IntPtr dupl = IntPtr.Zero;
        IntPtr frameTex = IntPtr.Zero;
        int deviceGen;
        lock (_f.Gpu)
        {
            if (_f.Software || _f.Device == IntPtr.Zero) return false;
            loopDevice = _f.Device;
            deviceGen = _f.Generation;
            Marshal.AddRef(loopDevice);
        }
        try
        {
            _gpu ??= new LensGpu(_f);
            hr = OpenDdaOnDevice(loopDevice, _mon.Handle, out dupl, out int w, out int h);
            bool deferredOpen = false;
            if (hr < 0)
            {
                if (DdaCopyPlan.ClassifyOpenFailure(hr, isSoftwareDevice: false) != DdaFailureKind.TransientRetry) return false;
                // Lock screen, UAC secure desktop, or sleep resume: keep DDA active and let DdaLoop re-acquire with backoff.
                w = _mon.Bounds.Right - _mon.Bounds.Left;
                h = _mon.Bounds.Bottom - _mon.Bounds.Top;
                if (w <= 0 || h <= 0) return false;
                deferredOpen = true;
            }
            if (w <= 0 || h <= 0) return false;
            frameTex = CreateDdaFrameTexture(loopDevice, w, h);
            lock (_f.Gpu)
            {
                if (_f.Generation != deviceGen || _f.Device == IntPtr.Zero || _f.Context == IntPtr.Zero)
                {
                    hr = unchecked((int)0x887A0005); // DXGI_ERROR_DEVICE_REMOVED during setup
                    return false;
                }
                if (_ddaFrame != IntPtr.Zero) Marshal.Release(_ddaFrame);
                _ddaFrame = frameTex;
                _ddaFrameGen = deviceGen;
                frameTex = IntPtr.Zero; // ownership transferred to _ddaFrame
                _ddaW = w;
                _ddaH = h;
                _ddaHasBase = false;
                _gpu.Size(w, h);
                _fullCopyNeeded = true;
            }
            Volatile.Write(ref _whole, 1);
            _fast = false;
            Volatile.Write(ref _pace, 0);
            var wake = new AutoResetEvent(false);
            var run = new DdaRun(loopDevice, deviceGen, wake);
            loopDevice = IntPtr.Zero; // ownership transferred to DdaLoop
            var duplHandle = dupl;
            dupl = IntPtr.Zero; // ownership transferred to DdaLoop
            run.Thread = new Thread(() => DdaLoop(run, duplHandle, w, h)) { IsBackground = true, Name = "Frostbar.LensDda" };
            _ddaRun = run;
            Busy();
            run.Thread.Start();
            _starts++;
            Log.Info(deferredOpen
                ? $"lens: DDA temporarily unavailable (0x{hr:X8}); waiting to re-acquire {w}x{h} in background"
                : $"lens: capturing the screen via DDA {w}x{h} for {_targets.Count(t => t.Visible)} plate(s) (visible in screenshots; started in {System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0} ms)");
            return true;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException)
        {
            hr = ex.HResult;
            return false;
        }
        finally
        {
            if (frameTex != IntPtr.Zero) Marshal.Release(frameTex);
            if (dupl != IntPtr.Zero) Marshal.Release(dupl);
            if (loopDevice != IntPtr.Zero) Marshal.Release(loopDevice);
        }
    }

    void StartWgc(long t0)
    {
        try
        {
            _gpu ??= new LensGpu(_f);
            _d3d ??= WinRtDevice(_f.Device);
            var item = MonitorItem(_mon.Handle);
            lock (_f.Gpu) { _gpu.Size(item.Size.Width, item.Size.Height); _fullCopyNeeded = true; }
            _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_d3d, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size);
            _pool.FrameArrived += OnFrame;
            _session = _pool.CreateCaptureSession(item);
            _session.IsCursorCaptureEnabled = false;
            try { _session.IsBorderRequired = false; } catch (Exception ex) when (ex is COMException or UnauthorizedAccessException) { } // a yellow frame otherwise
            _session.DirtyRegionMode = GraphicsCaptureDirtyRegionMode.ReportOnly;
            Volatile.Write(ref _whole, 1); // the session's first frame is the whole screen
            _fast = false;
            Volatile.Write(ref _pace, 0);
            Busy();
            _session.StartCapture();
            _starts++;
            Log.Info($"lens: capturing the screen via WGC {item.Size.Width}x{item.Size.Height} for {_targets.Count(t => t.Visible)} plate(s) (started in {System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0} ms)");
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            // No lens then: the plates keep the blurred backdrop.
            _failed = true;
            _lastError = ex.GetType().Name + " 0x" + ex.HResult.ToString("X8") + ": " + ex.Message;
            Log.Warn("lens: no screen capture; the glass goes without its lens", ex);
            Stop();
            foreach (var t in _targets) { Exclude(t, false); ForgetSurface(t); }
        }
    }

    void OnDdaUnsupported(DdaRun run, int hr)
    {
        if (_disposed || !_usingDda || !ReferenceEquals(_ddaRun, run)) return;
        Stop();
        if (ForcedBackend != LensBackend.Dda && SupportedWgc())
        {
            Log.Warn($"lens: DDA became unsupported (0x{hr:X8}); switching to WGC fallback");
            SwitchToWgcBackend();
            Start();
        }
        else
        {
            _failed = true;
            _lastError = $"DDA 0x{hr:X8}";
            foreach (var t in _targets) { Exclude(t, false); ForgetSurface(t); }
        }
    }

    void OnDdaWorkerExited(DdaRun run)
    {
        if (_disposed || !ReferenceEquals(_ddaRun, run)) return;
        _ddaRun = null;
        lock (_f.Gpu)
        {
            if (_ddaFrame != IntPtr.Zero) { Marshal.Release(_ddaFrame); _ddaFrame = IntPtr.Zero; }
            _ddaHasBase = false;
            _latestId++;
            _latestQpcTicks = 0;
            _copyTracker.Reset();
        }
        if (run.DeviceReplaced || _f.Generation != run.DeviceGen) return; // Rebuild() owns restarting on the new device
        if (_frozen || _failed || _targets.All(t => !t.Visible)) return;
        if (++_ddaUnexpectedExits <= 3)
        {
            Log.Warn($"lens: DDA worker exited unexpectedly (attempt {_ddaUnexpectedExits}/3); restarting");
            Start();
        }
        else if (ForcedBackend != LensBackend.Dda && SupportedWgc())
        {
            Log.Warn("lens: DDA worker exited repeatedly; switching to WGC fallback");
            SwitchToWgcBackend();
            Start();
        }
        else
        {
            _failed = true;
            foreach (var t in _targets) { Exclude(t, false); ForgetSurface(t); }
        }
    }

    unsafe void DdaLoop(DdaRun run, IntPtr initialDupl, int w, int h)
    {
        IntPtr dupl = initialDupl;
        var wake = run.Wake;
        byte[] metaBuf = [];
        var changed = new List<ScreenRect>();
        var dirtyOnly = new List<ScreenRect>();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long lastFrameMs = -1000;
        int reopenFailures = 0;
        try
        {
            while (!run.Stop && !_disposed)
            {
                if (dupl == IntPtr.Zero)
                {
                    int waitMs = DdaCopyPlan.BackoffMs(reopenFailures);
                    wake.WaitOne(waitMs);
                    if (run.Stop || _disposed) break;
                    lock (_f.Gpu)
                    {
                        if (_f.Generation != run.DeviceGen) { run.DeviceReplaced = true; break; }
                    }
                    int openHr = OpenDdaOnDevice(run.LoopDevice, _mon.Handle, out dupl, out int nw, out int nh);
                    if (run.Stop || _disposed) { if (dupl != IntPtr.Zero) { Marshal.Release(dupl); dupl = IntPtr.Zero; } break; }
                    if (openHr < 0)
                    {
                        bool primaryChanged = openHr == DXGI_ERROR_NOT_FOUND && MonitorFromPoint(default, 1 /*MONITOR_DEFAULTTOPRIMARY*/) != _mon.Handle;
                        var openKind = DdaCopyPlan.ClassifyReopenFailure(openHr, primaryChanged);
                        if (openKind == DdaFailureKind.DeviceLost) { _f.RequestCheck(); break; }
                        if (openKind == DdaFailureKind.RestartMonitor)
                        {
                            if (!run.Stop && !_disposed && Interlocked.Exchange(ref _restartQueued, 1) == 0)
                                _ui.BeginInvoke(DispatcherPriority.Normal, Restart);
                            break;
                        }
                        if (openKind == DdaFailureKind.UnsupportedFallback)
                        {
                            _ui.BeginInvoke(DispatcherPriority.Normal, () => OnDdaUnsupported(run, openHr));
                            break;
                        }
                        reopenFailures++;
                        continue;
                    }
                    reopenFailures = 0;
                    if (nw != w || nh != h)
                    {
                        Marshal.Release(dupl);
                        dupl = IntPtr.Zero;
                        if (!run.Stop && !_disposed && Interlocked.Exchange(ref _restartQueued, 1) == 0)
                            _ui.BeginInvoke(DispatcherPriority.Normal, Restart);
                        break;
                    }
                    bool genChanged = false;
                    lock (_f.Gpu)
                    {
                        if (_f.Generation != run.DeviceGen) genChanged = true;
                        else if (!run.Stop) { _ddaHasBase = false; _fullCopyNeeded = true; }
                    }
                    if (genChanged) { run.DeviceReplaced = true; break; }
                    if (!run.Stop) Volatile.Write(ref _whole, 1);
                }

                // Pace frame acquisition cleanly (quiet 500ms / active FastMs / continuous SmoothMs).
                int pace = Volatile.Read(ref _pace);
                int intervalMs = pace == 0 ? 500 : pace == 1 ? FastMs : Math.Min(FastMs, SmoothMs);
                long remain = lastFrameMs + intervalMs - sw.ElapsedMilliseconds;
                if (remain > 0)
                {
                    wake.WaitOne((int)Math.Min(remain, 500));
                    if (run.Stop || _disposed) break;
                    // Re-check pace in case we were woken by Pace(1/2) or WakeForTransition.
                    pace = Volatile.Read(ref _pace);
                    intervalMs = pace == 0 ? 500 : pace == 1 ? FastMs : Math.Min(FastMs, SmoothMs);
                    if (sw.ElapsedMilliseconds < lastFrameMs + intervalMs) continue;
                }

                var vtbl = *(IntPtr**)dupl;
                var acquire = (delegate* unmanaged[Stdcall]<IntPtr, uint, DXGI_OUTDUPL_FRAME_INFO*, IntPtr*, int>)vtbl[8];
                var getDirty = (delegate* unmanaged[Stdcall]<IntPtr, uint, void*, uint*, int>)vtbl[9];
                var getMove = (delegate* unmanaged[Stdcall]<IntPtr, uint, void*, uint*, int>)vtbl[10];
                var release = (delegate* unmanaged[Stdcall]<IntPtr, int>)vtbl[14];

                DXGI_OUTDUPL_FRAME_INFO fi;
                IntPtr res;
                int hr = acquire(dupl, 100, &fi, &res);
                if (hr == DXGI_ERROR_WAIT_TIMEOUT) continue;
                if (hr < 0)
                {
                    if (run.Stop || _disposed) break;
                    var failKind = DdaCopyPlan.ClassifyOpenFailure(hr, isSoftwareDevice: false);
                    if (failKind == DdaFailureKind.DeviceLost) { _f.RequestCheck(); break; }
                    if (failKind == DdaFailureKind.TransientRetry)
                    {
                        Marshal.Release(dupl);
                        dupl = IntPtr.Zero;
                        lock (_f.Gpu) { if (!run.Stop && _f.Generation == run.DeviceGen) _ddaHasBase = false; }
                        reopenFailures = 0;
                        continue;
                    }
                    if (hr == DXGI_ERROR_UNSUPPORTED)
                    {
                        _ui.BeginInvoke(DispatcherPriority.Normal, () => OnDdaUnsupported(run, hr));
                        break;
                    }
                    Interlocked.Increment(ref _errors);
                    _lastError = $"DDA AcquireNextFrame 0x{hr:X8}";
                    Marshal.Release(dupl);
                    dupl = IntPtr.Zero;
                    lock (_f.Gpu) { if (!run.Stop && _f.Generation == run.DeviceGen) _ddaHasBase = false; }
                    reopenFailures++;
                    continue;
                }

                bool deviceReplaced = false;
                try
                {
                    if (run.Stop || _disposed) break;
                    // Ignore pointer-only or initial uninitialized notifications (LastPresentTime == 0): only real
                    // desktop presents carry valid image pixels and a valid QPC present timestamp.
                    if (!DdaCopyPlan.HasDesktopUpdate(fi.LastPresentTime)) continue;

                    bool hadBase;
                    lock (_f.Gpu)
                    {
                        if (_f.Generation != run.DeviceGen) { deviceReplaced = true; hadBase = false; }
                        else hadBase = _ddaHasBase;
                    }
                    if (deviceReplaced) { run.DeviceReplaced = true; break; }

                    Interlocked.Increment(ref _frames);
                    changed.Clear();
                    dirtyOnly.Clear();
                    int moveCount = 0;
                    if (fi.TotalMetadataBufferSize > 0)
                    {
                        int need = (int)fi.TotalMetadataBufferSize;
                        if (metaBuf.Length < need) metaBuf = new byte[need];
                        bool metaOk = true;
                        fixed (byte* p = metaBuf)
                        {
                            uint moveBytes = 0;
                            if (getMove(dupl, (uint)metaBuf.Length, p, &moveBytes) >= 0)
                            {
                                moveCount = (int)(moveBytes / sizeof(DXGI_OUTDUPL_MOVE_RECT));
                                var moves = (DXGI_OUTDUPL_MOVE_RECT*)p;
                                for (int i = 0; i < moveCount; i++)
                                {
                                    var r = moves[i].Dst;
                                    changed.Add(new ScreenRect(r.Left, r.Top, r.Right, r.Bottom));
                                }
                            }
                            else metaOk = false;

                            uint dirtyBytes = 0;
                            if (metaOk && getDirty(dupl, (uint)metaBuf.Length, p, &dirtyBytes) >= 0)
                            {
                                int dirtyCount = (int)(dirtyBytes / sizeof(RECT));
                                var dirties = (RECT*)p;
                                for (int i = 0; i < dirtyCount; i++)
                                {
                                    var sr = new ScreenRect(dirties[i].Left, dirties[i].Top, dirties[i].Right, dirties[i].Bottom);
                                    changed.Add(sr);
                                    dirtyOnly.Add(sr);
                                }
                            }
                            else metaOk = false;
                        }
                        if (!metaOk)
                        {
                            changed.Clear();
                            dirtyOnly.Clear();
                            moveCount = 0;
                        }
                    }

                    var decision = DdaCopyPlan.Decide(hadBase, fi.RectsCoalesced != 0, moveCount, dirtyOnly, w, h);
                    if (Marshal.QueryInterface(res, in IID_ID3D11Texture2D, out IntPtr desktopTex) < 0) continue;
                    long capturedId = 0;
                    long frameQpc = 0;
                    bool stored = false;
                    try
                    {
                        long nowQpcTicks = SpaceTransition.NowQpcTicks();
                        frameQpc = Core.Wm.SpaceTransitionPlan.NormalizeFrameQpcTicks(
                            Core.Wm.SpaceTransitionPlan.QpcToTicks(fi.LastPresentTime, System.Diagnostics.Stopwatch.Frequency),
                            nowQpcTicks);
                        lock (_f.Gpu)
                        {
                            if (_f.Generation != run.DeviceGen || _f.Context == IntPtr.Zero)
                            {
                                deviceReplaced = true;
                            }
                            else if (!run.Stop && _ddaFrame != IntPtr.Zero && _ddaFrameGen == run.DeviceGen && _gpu != null)
                            {
                                var ctx = _f.Context;
                                var cv = *(IntPtr**)ctx;
                                if (decision.FullCopy)
                                {
                                    // ID3D11DeviceContext::CopyResource = slot 47
                                    ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)cv[47])(ctx, _ddaFrame, desktopTex);
                                }
                                else
                                {
                                    // ID3D11DeviceContext::CopySubresourceRegion = slot 46
                                    var copySub = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, D3D11Box*, void>)cv[46];
                                    for (int i = 0; i < decision.DirtyRegions.Count; i++)
                                    {
                                        var r = decision.DirtyRegions[i];
                                        var box = new D3D11Box { Left = (uint)r.Left, Top = (uint)r.Top, Front = 0, Right = (uint)r.Right, Bottom = (uint)r.Bottom, Back = 1 };
                                        copySub(ctx, _ddaFrame, 0, (uint)r.Left, (uint)r.Top, 0, desktopTex, 0, &box);
                                    }
                                }
                                _ddaHasBase = true;
                                capturedId = ++_latestId;
                                _latestQpcTicks = frameQpc;
                                stored = true;
                            }
                        }
                    }
                    finally { Marshal.Release(desktopTex); }

                    if (deviceReplaced) { run.DeviceReplaced = true; break; }
                    if (!stored) continue;
                    Volatile.Write(ref _ddaUnexpectedExits, 0);
                    lastFrameMs = sw.ElapsedMilliseconds;
                    FrameCaptured?.Invoke(capturedId, frameQpc);

                    var snap = _snap;
                    bool any = false;
                    if (Interlocked.Exchange(ref _whole, 0) == 1 || !hadBase || (decision.FullCopy && changed.Count == 0))
                    {
                        foreach (var t in snap.Targets) Volatile.Write(ref t.Pending, 1);
                        any = snap.Targets.Length > 0;
                    }
                    else if (snap.Targets.Length > 0)
                    {
                        var reached = LensDamage.Reached(changed, snap.Own, snap.Read);
                        for (int i = 0; i < reached.Length; i++)
                            if (reached[i]) { Volatile.Write(ref snap.Targets[i].Pending, 1); any = true; }
                        if (any) Remember(changed, snap);
                    }
                    if (any)
                    {
                        Interlocked.Increment(ref _reached);
                        if (Interlocked.Exchange(ref _drawQueued, 1) == 0) _ui.BeginInvoke(DispatcherPriority.Render, DrawPending);
                    }
                }
                finally
                {
                    Marshal.Release(res);
                    release(dupl);
                }
                if (deviceReplaced) break;
            }
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _errors);
            if (_lastError == null) Log.Warn("lens: DDA capture loop stopped", ex);
            _lastError = ex.GetType().Name + " 0x" + ex.HResult.ToString("X8") + ": " + ex.Message;
            if (DeviceRecovery.IsLost(ex.HResult)) _f.RequestCheck();
        }
        finally
        {
            if (dupl != IntPtr.Zero) Marshal.Release(dupl);
            Marshal.Release(run.LoopDevice);
            lock (_ddaWakeGate)
            {
                run.WakeDisposed = true;
                wake.Dispose();
            }
            if (!run.Stop && !_disposed)
                _ui.BeginInvoke(DispatcherPriority.Normal, () => OnDdaWorkerExited(run));
        }
    }

    /// <summary>Stops the capture a moment after the last plate with a lens hides (a menu closing and the next opening keep it).</summary>
    void StopWhenUnused()
    {
        if (_disposed || !Running || _targets.Any(t => t.Visible)) return;
        _stopLater ??= new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) =>
        {
            _stopLater!.Stop();
            if (!_disposed && _targets.All(t => !t.Visible)) { Stop(); Log.Debug("lens: no plate shown; the capture stops"); }
        }, _ui);
        _stopLater.Stop();
        _stopLater.Start();
    }

    void Stop()
    {
        // Stop DDA worker thread if running (it owns releasing its IDXGIOutputDuplication, AddRef'd device, and wake event).
        var run = _ddaRun;
        _ddaRun = null;
        if (run != null)
        {
            run.Stop = true;
            SignalDdaWake(run);
            run.Thread?.Join(500);
        }

        var session = _session;
        var pool = _pool;
        _session = null;
        _pool = null;
        if (pool != null) pool.FrameArrived -= OnFrame;
        session?.Dispose();
        lock (_f.Gpu)
        {
            if (_ddaFrame != IntPtr.Zero) { Marshal.Release(_ddaFrame); _ddaFrame = IntPtr.Zero; }
            _ddaHasBase = false;
            _latest?.Dispose();
            _latest = null;
            _latestId++;
            _latestQpcTicks = 0;
            _copyTracker.Reset();
        }
        pool?.Dispose();
        // A hidden plate's picture is of what was behind it then: shown again before the next capture's first frame, it
        // showed that old screen at full strength (its presence dims only what lies over it). It goes back to the blurred
        // glass until it is drawn again.
        foreach (var t in _targets)
            if (!t.Visible && t.Shown) { t.Plate.SetLens(null); t.Shown = false; t.DrawnFrameId = -1; t.SampledFrameId = -1; t.SampledRect = default; }
    }

    /// <summary>
    /// The capture's thread: keeps the frame as the newest (the one before goes back to the pool) and marks the plates
    /// its changes reached. Nothing is copied here: most frames are changes far from every plate (a window of the user's
    /// at work), and copying each one cost the shell 2.8% of a core while the screen kept changing (2026-10-18,
    /// idle-cpu lens: the capture's thread 2.1%, the GPU driver's 0.55%). A plate copies what it reads when it is drawn.
    /// </summary>
    void OnFrame(Direct3D11CaptureFramePool pool, object _)
    {
        if (_disposed) return;
        Direct3D11CaptureFrame? frame = null;
        try
        {
            frame = pool.TryGetNextFrame();
            if (frame == null || _gpu is not { } gpu) return;
            Interlocked.Increment(ref _frames);
            if (frame.ContentSize.Width != gpu.Width || frame.ContentSize.Height != gpu.Height)
            {
                // The monitor's resolution changed: a session and a picture of the new size.
                if (Interlocked.Exchange(ref _restartQueued, 1) == 0) _ui.BeginInvoke(DispatcherPriority.Normal, Restart);
                return;
            }
            var snap = _snap;
            bool any = false;
            if (Interlocked.Exchange(ref _whole, 0) == 1)
            {
                // The session's first frame: every plate shown is drawn from it.
                foreach (var t in snap.Targets) Volatile.Write(ref t.Pending, 1);
                any = snap.Targets.Length > 0;
            }
            else if (snap.Targets.Length > 0)
            {
                _changed.Clear();
                foreach (var d in frame.DirtyRegions) _changed.Add(new ScreenRect(d.X, d.Y, d.X + d.Width, d.Y + d.Height));
                var reached = LensDamage.Reached(_changed, snap.Own, snap.Read);
                for (int i = 0; i < reached.Length; i++)
                    if (reached[i]) { Volatile.Write(ref snap.Targets[i].Pending, 1); any = true; }
                if (any) Remember(_changed, snap);
            }
            Direct3D11CaptureFrame? old;
            long capturedId;
            long frameQpc = Core.Wm.SpaceTransitionPlan.NormalizeFrameQpcTicks(frame.SystemRelativeTime.Ticks, SpaceTransition.NowQpcTicks());
            lock (_f.Gpu)
            {
                if (gpu != _gpu) return; // made again meanwhile (a lost device, other displays)
                if (pool != _pool) return; // stopped meanwhile: a frame of the session gone must not wait for the next one
                old = _latest;
                _latest = frame;
                capturedId = ++_latestId;
                _latestQpcTicks = frameQpc;
                frame = null; // kept
            }
            old?.Dispose();
            FrameCaptured?.Invoke(capturedId, frameQpc);
            if (!any) return;
            Interlocked.Increment(ref _reached);
            if (Interlocked.Exchange(ref _drawQueued, 1) == 0) _ui.BeginInvoke(DispatcherPriority.Render, DrawPending);
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _errors);
            if (_lastError == null) Log.Warn("lens: a frame could not be used", ex);
            _lastError = ex.GetType().Name + " 0x" + ex.HResult.ToString("X8") + ": " + ex.Message;
            if (DeviceRecovery.IsLost(ex.HResult)) _f.RequestCheck();
        }
        finally { frame?.Dispose(); }
    }

    // Diagnostics: the last changes that reached a plate (screen pixels), and when. Each keeps the capture at 30 frames
    // a second for 3 s (Busy): what keeps it so while nothing seems to move (idle-cpu lens, 2026-10-18: 17 a minute).
    readonly Queue<(long at, ScreenRect r)> _reaching = new();

    void Remember(List<ScreenRect> changed, Snapshot snap)
    {
        int ox = _mon.Bounds.Left, oy = _mon.Bounds.Top;
        lock (_reaching)
            foreach (var c in changed)
            {
                if (LensDamage.Empty(c) || snap.Own.Any(o => LensDamage.Inside(c, o)) || !snap.Read.Any(r => LensDamage.Meet(c, r))) continue;
                _reaching.Enqueue((System.Diagnostics.Stopwatch.GetTimestamp(), new ScreenRect(c.Left + ox, c.Top + oy, c.Right + ox, c.Bottom + oy)));
                while (_reaching.Count > 40) _reaching.Dequeue();
            }
    }

    /// <summary>
    /// The changes that reached a plate lately: how long ago, where, and the topmost window of another process under
    /// its middle (its process and class: the shell's own windows over it skipped, the Dock among them).
    /// </summary>
    object Reaching()
    {
        (long at, ScreenRect r)[] last;
        lock (_reaching) last = [.. _reaching];
        return last.Select(x =>
        {
            var (process, cls) = Under((x.r.Left + x.r.Right) / 2, (x.r.Top + x.r.Bottom) / 2);
            return new
            {
                ago = (int)System.Diagnostics.Stopwatch.GetElapsedTime(x.at).TotalMilliseconds,
                rect = new[] { x.r.Left, x.r.Top, x.r.Right, x.r.Bottom },
                process, cls,
            };
        }).ToArray();
    }

    static (string process, string cls) Under(int px, int py)
    {
        const uint GW_HWNDFIRST = 0, GW_HWNDNEXT = 2;
        var seed = Native.GetForegroundWindow();
        if (seed == IntPtr.Zero) return ("", "");
        for (var h = Native.GetWindow(seed, GW_HWNDFIRST); h != IntPtr.Zero; h = Native.GetWindow(h, GW_HWNDNEXT))
        {
            if (!Native.IsWindowVisible(h) || !Native.GetWindowRect(h, out var r) || px < r.Left || px >= r.Right || py < r.Top || py >= r.Bottom) continue;
            if (Native.DwmGetWindowAttribute(h, 14 /*DWMWA_CLOAKED*/, out int cloaked, sizeof(int)) == 0 && cloaked != 0) continue;
            if (Native.GetWindowThreadProcessId(h, out uint pid) == 0 || pid == Environment.ProcessId) continue;
            var cls = new System.Text.StringBuilder(128);
            Native.GetClassName(h, cls, cls.Capacity);
            string process = "";
            try { process = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; } catch (Exception) { }
            return (process, cls.ToString());
        }
        return ("", "");
    }

    void DrawPending()
    {
        Volatile.Write(ref _drawQueued, 0);
        if (_disposed) return;
        Busy(); // a change reached a plate: what is behind is followed smoothly for a while
        Follow(); // and at the display's pace while changes go on and on
        var pending = new List<LensTarget>();
        foreach (var t in _targets.ToArray())
            if (Interlocked.Exchange(ref t.Pending, 0) == 1 && t.Visible) pending.Add(t);
        if (pending.Count > 0) DrawBatch(pending);
    }

    sealed class DrawItem(LensTarget t, int dw, int dh, int x, int y, int m, LensJoin? join, ScreenRect plateMon)
    {
        public readonly LensTarget Target = t;
        public readonly int Dw = dw, Dh = dh, X = x, Y = y, Margin = m;
        public readonly LensJoin? Join = join;
        public readonly ScreenRect PlateMon = plateMon;
        public bool Drawn;
    }

    void DrawBatch(IReadOnlyList<LensTarget> targets)
    {
        if (_disposed || _frozen || _gpu is not { } gpu || !Running || targets.Count == 0) return;
        var batch = new List<DrawItem>(targets.Count);
        var reads = new List<ScreenRect>(targets.Count);
        int sw = gpu.Width, sh = gpu.Height;
        for (int i = 0; i < targets.Count; i++)
        {
            var t = targets[i];
            if (LensDamage.Empty(t.Rect)) continue;
            int w = t.Rect.Right - t.Rect.Left, h = t.Rect.Bottom - t.Rect.Top;
            var join = t.Join();
            int m = join?.Margin ?? 0, dw = w + 2 * m, dh = h + 2 * m;
            try
            {
                if (t.Surface == null || LensSurfaceSize.Remake(t.SurfaceW, dw) || LensSurfaceSize.Remake(t.SurfaceH, dh))
                {
                    // A plate growing (the Control Center growing out of its item, a part's glass into its view) outgrows its
                    // picture several times: the shown one stays until the new one is drawn, then they are swapped at once.
                    if (t.Surface != null)
                    {
                        _remakes++;
                        if (t.Shown && t.RetiredSurface == null) { t.RetiredSurface = t.Surface; t.RetiredBrush = t.Brush; }
                        else { t.Brush?.Dispose(); t.Surface.Dispose(); }
                        t.Surface = null;
                        t.Brush = null;
                        t.SurfaceW = t.SurfaceH = 0;
                    }
                    int rsw = LensSurfaceSize.Round(dw), rsh = LensSurfaceSize.Round(dh);
                    t.Surface = gpu.Surface(rsw, rsh);
                    t.SurfaceW = rsw;
                    t.SurfaceH = rsh;
                    t.Brush = _f.Compositor.CreateSurfaceBrush(t.Surface);
                    t.Brush.Stretch = CompositionStretch.None;
                    t.Brush.HorizontalAlignmentRatio = 0;
                    t.Brush.VerticalAlignmentRatio = 0;
                }
                int x = t.Rect.Left - _mon.Bounds.Left, y = t.Rect.Top - _mon.Bounds.Top;
                var plateMon = new ScreenRect(x, y, x + w, y + h);
                var rawRead = LensDamage.Grow(plateMon, t.ReadLook.Reach + m);
                var read = new ScreenRect(Math.Max(0, rawRead.Left), Math.Max(0, rawRead.Top), Math.Min(sw, rawRead.Right), Math.Min(sh, rawRead.Bottom));
                batch.Add(new DrawItem(t, dw, dh, x, y, m, join, plateMon));
                if (!LensDamage.Empty(read)) reads.Add(read);
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException)
            {
                _errors++;
                if (_lastError == null) Log.Warn("lens: a plate surface could not be prepared", ex);
                _lastError = ex.GetType().Name + " 0x" + ex.HResult.ToString("X8") + ": " + ex.Message;
                if (DeviceRecovery.IsLost(ex.HResult)) _f.RequestCheck();
            }
        }
        if (batch.Count == 0) return;

        long frameId = -1;
        bool needToneRead = false, needToneNow = false;
        try
        {
            lock (_f.Gpu)
            {
                frameId = _latestId;
                bool ddaReady = _ddaHasBase && _ddaFrame != IntPtr.Zero && _ddaFrameGen == _f.Generation && _f.Context != IntPtr.Zero;
                IntPtr texture = _usingDda ? (ddaReady ? _ddaFrame : IntPtr.Zero) : (_latest != null ? Texture(_latest.Surface) : IntPtr.Zero);
                bool releaseTexture = !_usingDda && texture != IntPtr.Zero;
                if (texture != IntPtr.Zero)
                {
                    try
                    {
                        if (_fullCopyNeeded)
                        {
                            gpu.Copy(texture, null);
                            _fullCopyNeeded = false;
                            _copyTracker.MarkWhole(frameId);
                        }
                        else if (reads.Count > 0)
                        {
                            var uncovered = _copyTracker.Uncovered(frameId, reads);
                            if (uncovered.Count > 0) gpu.Copy(texture, uncovered);
                        }
                    }
                    finally { if (releaseTexture) Marshal.Release(texture); }

                    for (int i = 0; i < batch.Count; i++)
                    {
                        var item = batch[i];
                        var t = item.Target;
                        if (t.WindowExcluded?.Invoke(_usingDda) == false) _selfReads++;
                        bool drawn = gpu.Draw(t.Surface!, item.Dw, item.Dh, item.X - item.Margin, item.Y - item.Margin, t.Radius, t.Look, item.Join);
                        item.Drawn = drawn;
                        if (drawn && t.NeedsSample(frameId))
                        {
                            t.SampledAt = item.PlateMon;
                            t.SampledRect = t.Rect;
                            gpu.Sample(t.SampledAt);
                            t.Sampled = true;
                            t.SampledFrameId = frameId;
                        }
                    }
                }
            }
            for (int i = 0; i < batch.Count; i++)
            {
                var item = batch[i];
                var t = item.Target;
                Traced(t, item.Drawn);
                if (!item.Drawn) { t.Pending = 1; continue; }
                _draws++;
                bool late = !t.Shown && item.Margin == 0 && t.Presence >= 1 && System.Diagnostics.Stopwatch.GetElapsedTime(t.VisibleSince).TotalMilliseconds > 50;
                if (!t.Shown) _appears++;
                t.Plate.SetJoined(item.Margin);
                t.Plate.SetLens(t.Brush, appear: late);
                t.Shown = true;
                t.RecordDrawn(frameId);
                if (t.RetiredSurface != null)
                {
                    t.RetiredBrush?.Dispose();
                    t.RetiredSurface.Dispose();
                    t.RetiredBrush = null;
                    t.RetiredSurface = null;
                }
                if (t.Sampled && (t.Tone != null || t.Behind != null))
                {
                    needToneRead = true;
                    if (LensToneSampling.NeedsImmediateRead(t.Tone != null, t.Tone != null && double.IsNaN(t.Tone.Luma)))
                        needToneNow = true;
                }
            }
            if (needToneRead) ReadTones(now: needToneNow);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException)
        {
            _errors++;
            if (_lastError == null) Log.Warn("lens: a plate could not be drawn", ex);
            _lastError = ex.GetType().Name + " 0x" + ex.HResult.ToString("X8") + ": " + ex.Message;
            if (DeviceRecovery.IsLost(ex.HResult)) _f.RequestCheck();
        }
    }

    // ---- a plate coming by its lens (the user's "A レンズの強さで実体化", 2026-10-23) --------------------------------------

    /// <summary>Plates' presences traced (diagnostics "lens-trace"): off by default.</summary>
    public static bool Tracing { get; set; }

    static void Traced(LensTarget t, bool drawn)
    {
        if (!Tracing) return;
        if (t.Trace.Count >= 64) t.Trace.Dequeue();
        t.Trace.Enqueue((System.Diagnostics.Stopwatch.GetTimestamp() * 1000.0 / System.Diagnostics.Stopwatch.Frequency, t.Presence, drawn));
    }

    /// <summary>
    /// The plate drawn again at its new presence from the picture of the screen it read last (no new copy, no new
    /// mips: a presence's step changes only how the lens is drawn). A plate not drawn yet is drawn as usual. UI thread.
    /// </summary>
    internal void Repaint(LensTarget t)
    {
        if (_disposed || !t.Visible) return;
        if (!t.Shown || t.Surface == null) { DrawBatch([t]); return; }
        if (_frozen || _gpu is not { } gpu || !Running || LensDamage.Empty(t.Rect)) return;
        int w = t.Rect.Right - t.Rect.Left, h = t.Rect.Bottom - t.Rect.Top;
        var join = t.Join();
        int m = join?.Margin ?? 0, dw = w + 2 * m, dh = h + 2 * m;
        if (dw > t.SurfaceW || dh > t.SurfaceH || m != (int)t.Plate.Joined) { DrawBatch([t]); return; } // grown past its picture, or into or out of a join: made again
        if (!t.NeedsRepaint()) return;
        int x = t.Rect.Left - _mon.Bounds.Left, y = t.Rect.Top - _mon.Bounds.Top;
        try
        {
            bool drawn;
            lock (_f.Gpu) drawn = gpu.Draw(t.Surface, dw, dh, x - m, y - m, t.Radius, t.Look, join);
            Traced(t, drawn);
            if (drawn) { _draws++; t.PresenceDraws++; t.RecordRepaint(); }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException)
        {
            _errors++;
            _lastError = ex.GetType().Name + " 0x" + ex.HResult.ToString("X8") + ": " + ex.Message;
            if (DeviceRecovery.IsLost(ex.HResult)) _f.RequestCheck();
        }
    }

    /// <summary>
    /// Whether the targets of one window (<paramref name="mine"/>) stand clear of every other shown plate with a lens:
    /// a plate over another (a submenu over its menu) comes by its fade instead (Core's LensPresence.Allowed: the capture
    /// leaves the shell's glass out, so a plate part of the way in over another would show a hole through it).
    /// </summary>
    internal bool Clear(IReadOnlyCollection<LensTarget> mine) =>
        mine.All(t => LensPresence.Allowed(t.Rect, _targets.Where(o => o.Visible && !mine.Contains(o) && !LensDamage.Empty(o.Rect)).Select(o => o.Rect)));

    // ---- the glass's tone (item 4, the user's "A", 2026-10-19) ---------------------------------------------------------

    bool _tonesQueued;
    int _toneRetries;
    DispatcherTimer? _toneLater, _toneDue;
    long _toneReads, _turns;

    /// <summary>
    /// Reads the tones of the plates sampled since the last reading: <paramref name="now"/>, waiting for the GPU (a plate
    /// showing: it opens in its tone), or once the UI thread is idle, when the copy is done. UI thread.
    /// </summary>
    void ReadTones(bool now)
    {
        if (_disposed) return;
        if (now) { ReadTonesNow(wait: true); return; }
        if (_tonesQueued) return;
        _tonesQueued = true;
        _ui.BeginInvoke(DispatcherPriority.Background, () => { _tonesQueued = false; if (!_disposed) ReadTonesNow(wait: false); });
    }

    void ReadTonesNow(bool wait)
    {
        if (_disposed || _gpu is not { } gpu) return;
        var sampled = _targets.Where(t => t.Sampled && (t.Tone != null || t.Behind != null)).ToArray();
        if (sampled.Length == 0) return;
        var luma = new double[sampled.Length];
        var deviation = new double[sampled.Length];
        bool done;
        try
        {
            lock (_f.Gpu) done = gpu.Brightness([.. sampled.Select(t => t.SampledAt)], luma, deviation, wait);
        }
        catch (COMException ex)
        {
            _errors++;
            _lastError = ex.GetType().Name + " 0x" + ex.HResult.ToString("X8") + ": " + ex.Message;
            if (DeviceRecovery.IsLost(ex.HResult)) _f.RequestCheck();
            return;
        }
        if (!done)
        {
            // Still copying: a moment later (and waiting for it, the fourth time).
            _toneLater ??= new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Background, (_, _) =>
            {
                _toneLater!.Stop();
                ReadTonesNow(wait: ++_toneRetries >= 4);
            }, _ui);
            _toneLater.Start();
            return;
        }
        _toneLater?.Stop();
        _toneRetries = 0;
        _toneReads++;
        long ms = Environment.TickCount64;
        List<LensTarget>? turned = null;
        for (int i = 0; i < sampled.Length; i++)
        {
            var t = sampled[i];
            t.Sampled = false;
            if (double.IsNaN(luma[i])) continue;
            t.Behind?.Invoke(luma[i], deviation[i]);
            if (t.Tone != null && t.Tone.Read(luma[i], ms))
            {
                ApplyTurn(t);
                if (t.Visible) (turned ??= new()).Add(t);
            }
        }
        if (turned != null) DrawBatch(turned);
        Due();
    }

    /// <summary>Checks the plates waiting to turn when the first of them is due (nothing behind may change meanwhile).</summary>
    void Due()
    {
        long? due = null;
        foreach (var t in _targets)
            if (t.Tone?.DueAt is { } at && (due == null || at < due)) due = at;
        if (due == null) { _toneDue?.Stop(); return; }
        _toneDue ??= new DispatcherTimer(DispatcherPriority.Background, _ui);
        _toneDue.Stop();
        _toneDue.Tick -= OnDue;
        _toneDue.Tick += OnDue;
        _toneDue.Interval = TimeSpan.FromMilliseconds(Math.Max(1, due.Value - Environment.TickCount64 + 1));
        _toneDue.Start();
    }

    void OnDue(object? sender, EventArgs e)
    {
        _toneDue!.Stop();
        if (_disposed) return;
        long now = Environment.TickCount64;
        List<LensTarget>? turned = null;
        foreach (var t in _targets.ToArray())
            if (t.Visible && t.Tone != null && t.Tone.Tick(now))
            {
                ApplyTurn(t);
                (turned ??= new()).Add(t);
            }
        if (turned != null) DrawBatch(turned);
        Due();
    }

    /// <summary>A plate's tone turned: its window takes the glass of that tone and colours what is on it.</summary>
    void ApplyTurn(LensTarget t)
    {
        _turns++;
        t.Dark = t.Tone!.Dark;
        t.Turned?.Invoke(t.Dark);
    }

    /// <summary>Lets the GPU's things go, under the same lock as the capture's thread copies under (it may be in the middle of a frame).</summary>
    void DropGpu()
    {
        lock (_f.Gpu)
        {
            _gpu?.Dispose();
            _gpu = null;
            _copyTracker.Reset();
            _latestId++;
            _latestQpcTicks = 0;
        }
    }

    /// <param name="counted">Counted as a lens taken off a plate that stays (its rim lines back: a flicker).</param>
    void ForgetSurface(LensTarget t, bool counted = true)
    {
        if (t.Shown && counted) _hides++;
        t.Plate.SetLens(null);
        t.Shown = false;
        t.DrawnFrameId = -1;
        t.SampledFrameId = -1;
        t.SampledRect = default;
        t.DrawnPresence = float.NaN;
        t.Brush?.Dispose();
        t.Surface?.Dispose();
        t.Brush = null;
        t.Surface = null;
        t.SurfaceW = t.SurfaceH = 0;
        t.RetiredBrush?.Dispose();
        t.RetiredSurface?.Dispose();
        t.RetiredBrush = null;
        t.RetiredSurface = null;
    }

    /// <summary>The GPU device was lost and replaced: everything on it is made again.</summary>
    void Rebuild()
    {
        if (_disposed) return;
        Stop();
        DropGpu();
        _d3d?.Dispose();
        _d3d = null;
        foreach (var t in _targets) ForgetSurface(t);
        _failed = false;
        if (!_frozen) foreach (var t in _targets) Exclude(t, true); // given back when it failed: kept out of the capture again
        Start();
        var vis = _targets.Where(t => t.Visible).ToArray();
        if (vis.Length > 0) DrawBatch(vis);
    }

    /// <summary>The displays changed (the primary monitor, its size): the capture starts again on the primary one. UI thread.</summary>
    public void Restart()
    {
        Volatile.Write(ref _restartQueued, 0);
        if (_disposed) return;
        Stop();
        _copyTracker.Reset();
        var mon = Shell.Monitors.Primary();
        if (mon.Device != _mon.Device)
        {
            _f.DeviceReplaced -= Rebuild;
            DropGpu();
            _d3d?.Dispose();
            _d3d = null;
            foreach (var t in _targets) ForgetSurface(t);
            _f = SurfaceFactory.Shared(mon);
            _f.DeviceReplaced += Rebuild;
        }
        _mon = mon;
        if (!_usingDda && ForcedBackend != LensBackend.Wgc && CanBindDdaOnCurrentDevice(mon.Handle))
        {
            _usingDda = true;
            Backend = LensBackend.Dda;
            if (!_frozen) foreach (var t in _targets) Exclude(t, true);
        }
        Publish();
        Start();
    }

    bool CanBindDdaOnCurrentDevice(IntPtr monitor)
    {
        IntPtr device;
        lock (_f.Gpu)
        {
            if (_f.Software || _f.Device == IntPtr.Zero) return false;
            device = _f.Device;
            Marshal.AddRef(device);
        }
        try
        {
            int hr = OpenDdaOnDevice(device, monitor, out IntPtr dupl, out int w, out int h);
            if (hr >= 0 && dupl != IntPtr.Zero)
            {
                Marshal.Release(dupl);
                return w > 0 && h > 0;
            }
            return false;
        }
        finally { Marshal.Release(device); }
    }

    /// <summary>
    /// Diagnostics (lens-freeze): the plates are put back into screen capture and the lens stops following the screen
    /// (it keeps its last drawing), so that a spec can photograph them; off: left out again, a new session.
    /// </summary>
    public void Freeze(bool on)
    {
        if (on == _frozen) return;
        _frozen = on;
        if (on) Stop();
        foreach (var t in _targets) Exclude(t, !on);
        if (!on) Start();
    }

    /// <summary>What the lens is doing, for diagnostics.</summary>
    public object State() => new
    {
        available = Available,
        backend = _usingDda ? "dda" : "wgc",
        screenshotVisible = _usingDda && !_failed,
        hybridGpuNeedsPreference = HybridGpuNeedsPreference,
        running = Running,
        frozen = _frozen,
        fast = _fast,
        pace = _pace,
        smooths = _smooths,
        failed = _failed,
        starts = _starts,
        frames = Interlocked.Read(ref _frames),
        reached = Interlocked.Read(ref _reached),
        draws = _draws,
        // Pictures made again (the plate grew past its surface), shown lenses taken off plates that stay, lenses appearing
        // (each with the plate's own rim lines going), and lenses drawn while their window was in screen capture (reading
        // their own glass): what flickers as a plate grows (2026-10-18).
        remakes = _remakes,
        hides = _hides,
        appears = _appears,
        selfReads = _selfReads,
        overlays = Plate.OverlayChanges,
        reaching = Reaching(),
        // The glass's tone (item 4): readings of what is behind the plates that suit it, and the turns they made.
        toneReads = _toneReads,
        turns = _turns,
        errors = Interlocked.Read(ref _errors),
        lastError = _lastError,
        screen = _gpu is { } g ? $"{g.Width}x{g.Height}" : null,
        plates = _targets.Select(t => new
        {
            style = t.Style.ToString(),
            visible = t.Visible,
            shown = t.Shown,
            excluded = t.WindowExcluded?.Invoke(_usingDda),
            rect = new[] { t.Rect.Left, t.Rect.Top, t.Rect.Right, t.Rect.Bottom },
            surface = new[] { t.SurfaceW, t.SurfaceH },
            dark = t.Dark,
            adapts = t.Tone != null,
            luma = t.Tone is { } tone && !double.IsNaN(tone.Luma) ? Math.Round(tone.Luma, 3) : (double?)null,
            // Coming by its lens (2026-10-23): its presence, its plate's (what lies over the lens), and its draws for presence alone.
            presence = Math.Round(t.Presence, 3),
            join = t.JoinMargin,
            platePresence = Math.Round(t.Plate.Presence, 3),
            presenceDraws = t.PresenceDraws,
        }).ToArray(),
    };

    /// <summary>Diagnostics "lens-trace": each plate's presences drawn while tracing (ms, presence, drawn), then cleared.</summary>
    public object TakeTrace()
    {
        // Plates let go while tracing (a menu closed) keep theirs: they went with the window hiding, their last steps with them.
        var all = _targets.Select(t => (rect: new[] { t.Rect.Left, t.Rect.Top, t.Rect.Right, t.Rect.Bottom }, steps: t.Trace.ToArray()))
            .Concat(_goneTraces)
            .Where(x => x.steps.Length > 0)
            .Select(x => new { x.rect, steps = x.steps.Select(s => new { ms = Math.Round(s.ms, 1), p = Math.Round(s.presence, 3), drawn = s.drawn }).ToArray() })
            .ToArray();
        foreach (var t in _targets) t.Trace.Clear();
        _goneTraces.Clear();
        return all;
    }

    readonly List<(int[] rect, (double ms, float presence, bool drawn)[] steps)> _goneTraces = new();

    /// <summary>
    /// Diagnostics "lens-presence": every shown plate's lens drawn at <paramref name="presence"/> and held there (null:
    /// let go; drawn at their own again). For photos with lens-freeze.
    /// </summary>
    public void HoldPresence(float? presence)
    {
        _held = presence;
        foreach (var t in _targets.Where(t => t.Visible))
        {
            t.LightTurn = null;
            if (presence is { } p) { t.Presence = p; t.Plate.SetPresence(p); }
            else { t.Presence = 1; t.Plate.SetPresence(1); }
            Repaint(t);
        }
    }

    float? _held;

    /// <summary>A presence held for photos (diagnostics), or null.</summary>
    public float? HeldPresence => _held;

    static unsafe GraphicsCaptureItem MonitorItem(IntPtr monitor)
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
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)(*(void***)factory)[4])(factory, monitor, &iid, &raw)); // CreateForMonitor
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

    static unsafe IntPtr Texture(IDirect3DSurface surface)
    {
        var unknown = ((IWinRTObject)surface).NativeObject.ThisPtr;
        if (Marshal.QueryInterface(unknown, in IID_IDirect3DDxgiInterfaceAccess, out var access) < 0) return IntPtr.Zero;
        IntPtr texture;
        Guid tid = IID_ID3D11Texture2D;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(void***)access)[3])(access, &tid, &texture); // GetInterface
        Marshal.Release(access);
        return hr < 0 ? IntPtr.Zero : texture;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _f.DeviceReplaced -= Rebuild;
        _stopLater?.Stop();
        _quiet?.Stop();
        _calm?.Stop();
        _toneLater?.Stop();
        _toneDue?.Stop();
        Stop();
        foreach (var t in _targets) ForgetSurface(t);
        DropGpu();
        _d3d?.Dispose();
        _d3d = null;
        if (Current == this) Current = null;
    }
}
