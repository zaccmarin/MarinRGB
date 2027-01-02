using System.Runtime.InteropServices;
using HidSharp;
using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Models;
using Microsoft.Win32.SafeHandles;

namespace MarinRGB.Infrastructure.Hid;

public sealed class HidSharpDeviceDescriptor : IHidDeviceDescriptor
{
    internal HidDevice Inner { get; }

    public int VendorId => Inner.VendorID;
    public int ProductId => Inner.ProductID;
    public string DevicePath => Inner.DevicePath;
    public string? ProductName { get; }
    public string? Manufacturer { get; }
    public int MaxInputReportLength { get; }
    public int MaxOutputReportLength { get; }
    public int MaxFeatureReportLength { get; }
    public int UsagePage { get; }
    public int Usage { get; }

    public HidSharpDeviceDescriptor(HidDevice inner)
    {
        Inner = inner;
        ProductName = SafeGet(() => inner.GetProductName());
        Manufacturer = SafeGet(() => inner.GetManufacturer());
        MaxInputReportLength = SafeGetInt(() => inner.GetMaxInputReportLength());
        MaxOutputReportLength = SafeGetInt(() => inner.GetMaxOutputReportLength());
        MaxFeatureReportLength = SafeGetInt(() => inner.GetMaxFeatureReportLength());
        (UsagePage, Usage) = SafeGetUsage(inner);
    }

    private static string? SafeGet(Func<string> getter)
    {
        try { return getter(); }
        catch { return null; }
    }

    private static int SafeGetInt(Func<int> getter)
    {
        try { return Math.Max(0, getter()); }
        catch { return 0; }
    }

    private static (int UsagePage, int Usage) SafeGetUsage(HidDevice inner)
    {
        try
        {
            var rd = inner.GetReportDescriptor();
            foreach (var item in rd.DeviceItems)
            {
                foreach (var rawUsage in item.Usages.GetAllValues())
                {
                    var page = (int)((rawUsage >> 16) & 0xFFFF);
                    var usage = (int)(rawUsage & 0xFFFF);
                    if (page != 0)
                    {
                        return (page, usage);
                    }
                }
            }
        }
        catch { }
        return (0, 0);
    }
}

public sealed class HidSharpDeviceStream : IHidDeviceStream
{
    private readonly HidStream _stream;
    private readonly object _ioGate = new();
    private byte[] _scratchBuffer = Array.Empty<byte>();

    public IHidDeviceDescriptor Descriptor { get; }

    public HidSharpDeviceStream(HidSharpDeviceDescriptor descriptor, HidStream stream)
    {
        Descriptor = descriptor;
        _stream = stream;
        _stream.ReadTimeout = 500;
        _stream.WriteTimeout = 500;
    }

    private byte[] EnsureScratch(int length)
    {
        if (_scratchBuffer.Length < length)
        {
            _scratchBuffer = new byte[length];
        }
        return _scratchBuffer;
    }

    public void Write(ReadOnlySpan<byte> report)
    {
        lock (_ioGate)
        {
            try
            {
                var buf = EnsureScratch(report.Length);
                report.CopyTo(buf);
                _stream.Write(buf, 0, report.Length);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new HidIoException(DeviceFailureKind.AccessDenied, $"Access denied writing HID {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4}: {ex.Message}", ex);
            }
            catch (TimeoutException ex)
            {
                throw new HidIoException(DeviceFailureKind.IoTimeout, $"HID write timed out on {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4}: {ex.Message}", ex);
            }
            catch (IOException ex)
            {
                throw new HidIoException(DeviceFailureKind.Disconnected, $"HID write failed on {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4}: {ex.Message}", ex);
            }
            catch (ObjectDisposedException ex)
            {
                throw new HidIoException(DeviceFailureKind.Disconnected, $"HID stream closed on {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4}.", ex);
            }
        }
    }

    public int Read(Span<byte> buffer, TimeSpan timeout)
    {
        lock (_ioGate)
        {
            try
            {
                _stream.ReadTimeout = Math.Max(50, (int)timeout.TotalMilliseconds);
                var buf = EnsureScratch(buffer.Length);
                var read = _stream.Read(buf, 0, buffer.Length);
                buf.AsSpan(0, read).CopyTo(buffer);
                return read;
            }
            catch (TimeoutException)
            {
                return 0;
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new HidIoException(DeviceFailureKind.AccessDenied, $"Access denied reading HID {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4}: {ex.Message}", ex);
            }
            catch (IOException ex)
            {
                throw new HidIoException(DeviceFailureKind.Disconnected, $"HID read failed on {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4}: {ex.Message}", ex);
            }
            catch (ObjectDisposedException ex)
            {
                throw new HidIoException(DeviceFailureKind.Disconnected, $"HID stream closed on {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4}.", ex);
            }
        }
    }

    public void SetFeature(ReadOnlySpan<byte> report)
    {
        lock (_ioGate)
        {
            try
            {
                var buf = EnsureScratch(report.Length);
                report.CopyTo(buf);
                _stream.SetFeature(buf, 0, report.Length);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new HidIoException(DeviceFailureKind.AccessDenied, $"Access denied sending HID feature report to {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4}: {ex.Message}", ex);
            }
            catch (TimeoutException ex)
            {
                throw new HidIoException(DeviceFailureKind.IoTimeout, $"HID feature write timed out on {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4}: {ex.Message}", ex);
            }
            catch (IOException ex)
            {
                throw new HidIoException(DeviceFailureKind.Disconnected, $"HID feature write failed on {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4}: {ex.Message}", ex);
            }
            catch (ObjectDisposedException ex)
            {
                throw new HidIoException(DeviceFailureKind.Disconnected, $"HID stream closed on {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4}.", ex);
            }
        }
    }

    public void GetFeature(Span<byte> report)
    {
        lock (_ioGate)
        {
            try
            {
                var buf = EnsureScratch(report.Length);
                report.CopyTo(buf);
                _stream.GetFeature(buf, 0, report.Length);
                buf.AsSpan(0, report.Length).CopyTo(report);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new HidIoException(DeviceFailureKind.AccessDenied, $"Access denied reading HID feature report from {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4}: {ex.Message}", ex);
            }
            catch (TimeoutException ex)
            {
                throw new HidIoException(DeviceFailureKind.IoTimeout, $"HID feature read timed out on {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4}: {ex.Message}", ex);
            }
            catch (IOException ex)
            {
                throw new HidIoException(DeviceFailureKind.Disconnected, $"HID feature read failed on {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4}: {ex.Message}", ex);
            }
            catch (ObjectDisposedException ex)
            {
                throw new HidIoException(DeviceFailureKind.Disconnected, $"HID stream closed on {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4}.", ex);
            }
        }
    }

    public void Dispose() => _stream.Dispose();
}

/// <summary>
/// Win32 feature-report fallback using CreateFileW(desiredAccess = 0) + HidD_SetFeature / HidD_GetFeature.
/// Matches OpenRGB's hidapi-win behavior for Windows mouse/keyboard HID collections (e.g., Razer Goliathus 1532:0C02 MI_00)
/// where GENERIC_READ | GENERIC_WRITE is blocked by the OS input stack.
/// </summary>
public sealed class Win32HidFeatureStream : IHidDeviceStream
{
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;

    private readonly SafeFileHandle _handle;
    private readonly object _ioGate = new();
    public IHidDeviceDescriptor Descriptor { get; }

    public Win32HidFeatureStream(IHidDeviceDescriptor descriptor)
    {
        Descriptor = descriptor;
        _handle = CreateFileW(
            descriptor.DevicePath,
            dwDesiredAccess: 0,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            dwFlagsAndAttributes: 0,
            IntPtr.Zero);

        if (_handle.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            _handle.Dispose();
            var kind = err == 5 ? DeviceFailureKind.AccessDenied : DeviceFailureKind.Disconnected;
            throw new HidIoException(kind, $"Win32 feature-only open failed for {descriptor.VendorId:X4}:{descriptor.ProductId:X4} (Win32 error {err}).");
        }
    }

    public void Write(ReadOnlySpan<byte> report) => SetFeature(report);

    public int Read(Span<byte> buffer, TimeSpan timeout) => 0;

    public void SetFeature(ReadOnlySpan<byte> report)
    {
        if (report.IsEmpty) return;
        lock (_ioGate)
        {
            if (_handle.IsClosed || _handle.IsInvalid)
            {
                throw new HidIoException(DeviceFailureKind.Disconnected, $"HID feature handle closed on {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4}.");
            }
            try
            {
                if (!HidD_SetFeature(_handle, ref MemoryMarshal.GetReference(report), report.Length))
                {
                    var err = Marshal.GetLastWin32Error();
                    throw new HidIoException(MapWin32Error(err), $"HidD_SetFeature failed on {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4} (Win32 error {err}).");
                }
            }
            catch (ObjectDisposedException ex)
            {
                throw new HidIoException(DeviceFailureKind.Disconnected, $"HID feature handle closed on {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4}.", ex);
            }
        }
    }

    public void GetFeature(Span<byte> report)
    {
        if (report.IsEmpty) return;
        lock (_ioGate)
        {
            if (_handle.IsClosed || _handle.IsInvalid)
            {
                throw new HidIoException(DeviceFailureKind.Disconnected, $"HID feature handle closed on {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4}.");
            }
            try
            {
                if (!HidD_GetFeature(_handle, ref MemoryMarshal.GetReference(report), report.Length))
                {
                    var err = Marshal.GetLastWin32Error();
                    throw new HidIoException(MapWin32Error(err), $"HidD_GetFeature failed on {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4} (Win32 error {err}).");
                }
            }
            catch (ObjectDisposedException ex)
            {
                throw new HidIoException(DeviceFailureKind.Disconnected, $"HID feature handle closed on {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4}.", ex);
            }
        }
    }

    private static DeviceFailureKind MapWin32Error(int err) => err switch
    {
        5 => DeviceFailureKind.AccessDenied,            // ERROR_ACCESS_DENIED
        6 or 31 or 1167 => DeviceFailureKind.Disconnected, // ERROR_INVALID_HANDLE / ERROR_GEN_FAILURE / ERROR_DEVICE_NOT_CONNECTED
        _ => DeviceFailureKind.ProtocolError
    };

    public void Dispose()
    {
        lock (_ioGate)
        {
            _handle.Dispose();
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HidD_SetFeature(SafeFileHandle hidDeviceObject, ref byte reportBuffer, int reportBufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HidD_GetFeature(SafeFileHandle hidDeviceObject, ref byte reportBuffer, int reportBufferLength);
}

public sealed class HidSharpDeviceEnumerator : IHidDeviceEnumerator
{
    public IReadOnlyList<IHidDeviceDescriptor> Enumerate(int vendorId, int productId)
    {
        return DeviceList.Local
            .GetHidDevices(vendorId, productId)
            .Select(d => (IHidDeviceDescriptor)new HidSharpDeviceDescriptor(d))
            .ToList();
    }

    public IReadOnlyList<IHidDeviceDescriptor> EnumerateAll()
    {
        return DeviceList.Local
            .GetHidDevices()
            .Select(d => (IHidDeviceDescriptor)new HidSharpDeviceDescriptor(d))
            .ToList();
    }

    public IHidDeviceStream Open(IHidDeviceDescriptor descriptor)
    {
        if (descriptor is not HidSharpDeviceDescriptor wrapped)
        {
            throw new ArgumentException("Descriptor was not created by HidSharpDeviceEnumerator.", nameof(descriptor));
        }

        try
        {
            var config = new OpenConfiguration();
            config.SetOption(OpenOption.Exclusive, false);
            var stream = wrapped.Inner.Open(config);
            return new HidSharpDeviceStream(wrapped, stream);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Fallback for Windows mouse/keyboard HID collections (e.g., Razer Goliathus MI_00) that expose Feature Reports.
            if (descriptor.MaxFeatureReportLength > 0)
            {
                return new Win32HidFeatureStream(descriptor);
            }

            var kind = ex is UnauthorizedAccessException ? DeviceFailureKind.AccessDenied : DeviceFailureKind.Disconnected;
            throw new HidIoException(kind, $"Cannot open {descriptor.VendorId:X4}:{descriptor.ProductId:X4}: {ex.Message}", ex);
        }
    }
}
