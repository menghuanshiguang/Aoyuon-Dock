using System;
using System.Runtime.InteropServices;
using System.Threading;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.Mathematics;
using Vortice.DXGI;
using static Vortice.Direct3D11.D3D11;
using static Vortice.DXGI.DXGI;

namespace DockApp;

/// <summary>
/// Captures a fixed screen rectangle with DXGI Desktop Duplication and raises
/// BGRA frames. The dock window must be excluded from capture
/// (WDA_EXCLUDEFROMCAPTURE) or the glass will sample itself.
/// </summary>
public sealed class DesktopCapture : IDisposable
{
    private readonly int _x, _y, _w, _h;
    private Thread? _thread;
    private volatile bool _stop;
    private readonly ManualResetEventSlim _ready = new(false);

    public event Action<byte[], int>? FrameReady;
    public event Action<string>? Failed;

    public DesktopCapture(int x, int y, int w, int h)
    {
        _x = x; _y = y; _w = w; _h = h;
    }

    public void Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "AoyuonDesktopCapture" };
        _thread.Start();
    }

    private void Run()
    {
        try
        {
            using IDXGIFactory1 factory = CreateDXGIFactory1<IDXGIFactory1>();
            factory.EnumAdapters1(0, out IDXGIAdapter1 adapter).CheckError();
            adapter.EnumOutputs(0, out IDXGIOutput output).CheckError();
            using IDXGIOutput1 output1 = output.QueryInterface<IDXGIOutput1>();

            D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport,
                null, out ID3D11Device device, out ID3D11DeviceContext context).CheckError();

            using (device)
            using (context)
            using (IDXGIOutputDuplication duplication = output1.DuplicateOutput(device))
            {
                var desc = new Texture2DDescription
                {
                    Width = (uint)_w,
                    Height = (uint)_h,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Staging,
                    BindFlags = BindFlags.None,
                    CPUAccessFlags = CpuAccessFlags.Read,
                    MiscFlags = 0,
                };
                using ID3D11Texture2D staging = device.CreateTexture2D(desc);
                byte[] pixels = new byte[_w * _h * 4];

                while (!_stop)
                {
                    var result = duplication.AcquireNextFrame(50, out OutduplFrameInfo frameInfo, out IDXGIResource? resource);
                    if (result.Failure)
                    {
                        if (result.Code == unchecked((int)0x887A0001))
                        {
                            Thread.Sleep(16);
                            continue;
                        }
                        Failed?.Invoke("AcquireNextFrame: " + result.Description);
                        return;
                    }

                    try
                    {
                        using (resource)
                        {
                            using ID3D11Texture2D source = resource.QueryInterface<ID3D11Texture2D>();
                            var box = new Box(_x, _y, 0, _x + _w, _y + _h, 1);
                            context.CopySubresourceRegion(staging, 0, 0, 0, 0, source, 0, box);
                        }
                    }
                    finally
                    {
                        duplication.ReleaseFrame();
                    }

                    MappedSubresource mapped = context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                    try
                    {
                        for (int row = 0; row < _h; row++)
                        {
                            Marshal.Copy(IntPtr.Add(mapped.DataPointer, row * (int)mapped.RowPitch), pixels, row * _w * 4, _w * 4);
                        }
                    }
                    finally
                    {
                        context.Unmap(staging, 0);
                    }

                    FrameReady?.Invoke(pixels, _w * 4);
                    Thread.Sleep(16);
                }
            }
        }
        catch (Exception ex)
        {
            Failed?.Invoke(ex.ToString());
        }
        finally
        {
            _ready.Set();
        }
    }

    public void Dispose()
    {
        _stop = true;
        _thread?.Join(500);
        _thread = null;
        _ready.Dispose();
    }
}
