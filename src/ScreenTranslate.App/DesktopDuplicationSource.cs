using System.Diagnostics;
using ScreenTranslate.Core.Imaging;
using SharpGen.Runtime;
using Vortice;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using ResultCode = Vortice.DXGI.ResultCode;

namespace ScreenTranslate.App;

/// <summary>
/// Reads the screen through DXGI Desktop Duplication. Windows reports which rectangles were redrawn, and only those
/// are copied from the graphics card to main memory.
/// </summary>
internal sealed class DesktopDuplicationSource : IScreenSource
{
    private readonly PixelRect _monitor;
    private readonly IDXGIOutput1 _output;
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly ID3D11Texture2D _staging;
    private IDXGIOutputDuplication? _duplication;
    private bool _needsEverything = true;
    private RawRect[] _dirty = new RawRect[64];
    private OutduplMoveRect[] _moved = new OutduplMoveRect[16];

    private DesktopDuplicationSource(PixelRect monitor, IDXGIAdapter1 adapter, IDXGIOutput1 output)
    {
        _monitor = monitor;
        _output = output;
        D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, [], out ID3D11Device? device, out ID3D11DeviceContext? context).CheckError();
        (_device, _context) = (device!, context!);
        _staging = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)monitor.Width, Height = (uint)monitor.Height, MipLevels = 1, ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read,
        });
        _duplication = _output.DuplicateOutput(_device);
    }

    public string Name => "DXGI Desktop Duplication";
    public TimeSpan LastCopyTime { get; private set; }

    public static DesktopDuplicationSource? TryOpen(PixelRect monitor)
    {
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
        {
            using (adapter)
            for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
            {
                using (output)
                {
                    var description = output.Description;
                    var r = description.DesktopCoordinates;
                    // The duplicated image of a rotated monitor is not rotated along.
                    if (PixelRect.FromEdges(r.Left, r.Top, r.Right, r.Bottom) != monitor
                        || description.Rotation is not (ModeRotation.Identity or ModeRotation.Unspecified)) continue;
                    return new DesktopDuplicationSource(monitor, adapter, output.QueryInterface<IDXGIOutput1>());
                }
            }
        }
        return null;
    }

    public IReadOnlyList<PixelRect> Next(ScreenImage frame, int timeout)
    {
        if (_needsEverything) return ReadEverything(frame);
        return Acquire(frame, timeout, out var redrawn) ? redrawn : [];
    }

    private IReadOnlyList<PixelRect> ReadEverything(ScreenImage frame)
    {
        // Right after starting, Windows may deliver a black image until something is redrawn.
        for (long end = Environment.TickCount64 + 300; Environment.TickCount64 < end; _needsEverything = true)
            if (Acquire(frame, 50, out var redrawn) && frame.Pixels.AsSpan().ContainsAnyExcept((byte)0, (byte)255)) return redrawn;
        ScreenCapture.CaptureInto(_monitor, frame);
        // While disconnected nobody reports changes, so the next image has to be complete as well.
        _needsEverything = _duplication is null;
        return [new PixelRect(0, 0, _monitor.Width, _monitor.Height)];
    }

    private bool Acquire(ScreenImage frame, int timeout, out IReadOnlyList<PixelRect> redrawn)
    {
        redrawn = [];
        if (_duplication is null && !Reconnect(timeout)) return false;

        var result = _duplication!.AcquireNextFrame((uint)timeout, out var info, out var resource);
        if (result == ResultCode.WaitTimeout) return false;
        if (result == ResultCode.AccessLost)
        {
            // Another resolution, a full-screen program or the lock screen: start over with a complete image.
            _duplication.Dispose();
            _duplication = null;
            _needsEverything = true;
            return false;
        }
        result.CheckError();

        long start = Stopwatch.GetTimestamp();
        try
        {
            using (resource)
            {
                // Without a present only the mouse pointer moved, which is not part of the image.
                if (info.LastPresentTime == 0 && !_needsEverything) return false;
                var areas = _needsEverything ? [new PixelRect(0, 0, _monitor.Width, _monitor.Height)] : RedrawnAreas(info);
                using var texture = resource!.QueryInterface<ID3D11Texture2D>();
                foreach (var r in areas)
                    _context.CopySubresourceRegion(_staging, 0, (uint)r.X, (uint)r.Y, 0, texture, 0, new Box(r.X, r.Y, 0, r.Right, r.Bottom, 1));
                CopyToMemory(areas, frame);
                redrawn = areas;
                LastCopyTime = Stopwatch.GetElapsedTime(start);
                _needsEverything = false;
                return true;
            }
        }
        finally
        {
            _duplication.ReleaseFrame();
        }
    }

    private bool Reconnect(int timeout)
    {
        try
        {
            _duplication = _output.DuplicateOutput(_device);
            var mode = _duplication.Description.ModeDescription;
            if (mode.Width != _monitor.Width || mode.Height != _monitor.Height)
                throw new InvalidOperationException("해상도가 바뀌었습니다. 번역을 껐다가 다시 켜 주세요.");
            return true;
        }
        catch (SharpGenException e) when (e.ResultCode == ResultCode.AccessDenied || e.ResultCode == ResultCode.AccessLost
            || e.ResultCode == ResultCode.ModeChangeInProgress || e.ResultCode == ResultCode.SessionDisconnected)
        {
            Thread.Sleep(timeout);
            return false;
        }
    }

    private List<PixelRect> RedrawnAreas(OutduplFrameInfo info)
    {
        var areas = new List<PixelRect>();
        if (info.TotalMetadataBufferSize == 0) return areas;

        uint size;
        unsafe
        {
            int needed = (int)info.TotalMetadataBufferSize;
            if (_dirty.Length * sizeof(RawRect) < needed) _dirty = new RawRect[needed / sizeof(RawRect) + 1];
            if (_moved.Length * sizeof(OutduplMoveRect) < needed) _moved = new OutduplMoveRect[needed / sizeof(OutduplMoveRect) + 1];
            _duplication!.GetFrameMoveRects((uint)(_moved.Length * sizeof(OutduplMoveRect)), _moved, out size).CheckError();
            for (int i = 0; i < size / sizeof(OutduplMoveRect); i++) Add(_moved[i].DestinationRect);
            _duplication.GetFrameDirtyRects((uint)(_dirty.Length * sizeof(RawRect)), _dirty, out size).CheckError();
            for (int i = 0; i < size / sizeof(RawRect); i++) Add(_dirty[i]);
        }
        return areas;

        void Add(RawRect r)
        {
            var area = PixelRect.FromEdges(r.Left, r.Top, r.Right, r.Bottom).Clamp(_monitor.Width, _monitor.Height);
            if (area is { Width: > 0, Height: > 0 }) areas.Add(area);
        }
    }

    private unsafe void CopyToMemory(IReadOnlyList<PixelRect> areas, ScreenImage frame)
    {
        if (areas.Count == 0) return;
        var mapped = _context.Map(_staging, 0, MapMode.Read);
        try
        {
            foreach (var r in areas)
            for (int y = r.Y; y < r.Bottom; y++)
                new ReadOnlySpan<byte>((byte*)mapped.DataPointer + y * mapped.RowPitch + r.X * 4, r.Width * 4)
                    .CopyTo(frame.Pixels.AsSpan((y * frame.Width + r.X) * 4));
        }
        finally
        {
            _context.Unmap(_staging, 0);
        }
    }

    public void Dispose()
    {
        _duplication?.Dispose();
        _staging.Dispose();
        _context.Dispose();
        _device.Dispose();
        _output.Dispose();
    }
}
