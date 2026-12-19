using SamLoader.Core.Odin;

namespace SamLoader.Core.Usb;

/// <summary>
/// Locates Samsung devices and creates transports for the selected backend.
/// </summary>
public static class DeviceManager
{
    public const ushort VidSamsung = 0x04E8;

    private static readonly (ushort Vid, ushort Pid)[] SupportedDevices =
    [
        (VidSamsung, 0x6601), // Galaxy S
        (VidSamsung, 0x685D), // Galaxy S2 and newer (download mode)
        (VidSamsung, 0x68C3), // Droid Charge
    ];

    /// <summary>Whether the VID/PID pair identifies a device in Download Mode.</summary>
    public static bool IsDownloadModeDevice(ushort vid, ushort pid) => SupportedDevices.Contains((vid, pid));

    /// <summary>The default backend: the Samsung driver's virtual COM port.</summary>
    public static UsbBackend DefaultBackend => UsbBackend.Vcom;

    /// <summary>The mock device instance used when <see cref="UsbBackend.Mock"/> is selected.</summary>
    public static MockTransport? SharedMock { get; set; }

    /// <summary>Lists connected download-mode devices for the backend.</summary>
    public static List<UsbDeviceCandidate> FindDownloadDevices(UsbBackend backend) => backend switch
    {
        UsbBackend.Vcom => SerialTransport.Enumerate(IsDownloadModeDevice),
        UsbBackend.Mock => [new UsbDeviceCandidate(UsbBackend.Mock, VidSamsung, 0x685D, "mock", "SAMSUNG USB (mock)")],
        _ => [],
    };

    /// <summary>Returns whether a download-mode device is currently connected.</summary>
    public static bool Detect(UsbBackend backend)
    {
        try
        {
            return FindDownloadDevices(backend).Count > 0;
        }
        catch (OdinException)
        {
            return false;
        }
    }

    /// <summary>Waits until a download-mode device is detected.</summary>
    public static async Task<bool> WaitForDeviceAsync(UsbBackend backend, IFlashProgress? progress,
        CancellationToken ct)
    {
        var announced = false;
        while (!ct.IsCancellationRequested)
        {
            if (Detect(backend))
                return true;
            if (!announced)
            {
                progress?.Log("Waiting for device...");
                announced = true;
            }
            try { await Task.Delay(1000, ct); }
            catch (OperationCanceledException) { break; }
        }
        return false;
    }

    /// <summary>
    /// Opens a transport to a download-mode device. For VCOM an explicit port may be given.
    /// </summary>
    public static IUsbTransport Open(UsbBackend backend, bool verbose = false, IFlashProgress? progress = null,
        string? serialPort = null)
    {
        TransportLog? log = verbose && progress != null ? progress.LogVerbose : null;
        switch (backend)
        {
            case UsbBackend.Vcom:
                {
                    if (!string.IsNullOrEmpty(serialPort))
                        return SerialTransport.Open(serialPort, null, log);
                    var device = SerialTransport.Enumerate(IsDownloadModeDevice).FirstOrDefault()
                                 ?? throw new DeviceNotFoundException();
                    return SerialTransport.Open(device.Location, device.Product, log);
                }
            case UsbBackend.Mock:
                return SharedMock ??= new MockTransport();
            default:
                throw new ArgumentOutOfRangeException(nameof(backend));
        }
    }

    /// <summary>
    /// Sends the AT command that reboots a normally booted Samsung device (any Samsung PID)
    /// into Download Mode.
    /// </summary>
    public static void RebootToDownloadMode(UsbBackend backend, string? serialPort = null)
    {
        static bool AnySamsung(ushort vid, ushort _) => vid == VidSamsung;
        IUsbTransport transport = backend switch
        {
            UsbBackend.Vcom => !string.IsNullOrEmpty(serialPort)
                ? SerialTransport.Open(serialPort, null, null)
                : SerialTransport.Open(
                    (SerialTransport.Enumerate(AnySamsung).FirstOrDefault() ?? throw new DeviceNotFoundException()).Location,
                    null, null),
            UsbBackend.Mock => SharedMock ??= new MockTransport(),
            _ => throw new ArgumentOutOfRangeException(nameof(backend)),
        };
        using (backend == UsbBackend.Mock ? null : transport)
        {
            if (!transport.Send("AT+SUDDLMOD=0,0\r"u8, 1000, false))
                throw new OdinException("Serial port error: Failed to send data");
        }
    }

    /// <summary>Connects and queries diagnostics via the pre-handshake DVIF command.</summary>
    public static DeviceInfo QueryDeviceInfo(UsbBackend backend, string? serialPort = null,
        IFlashProgress? progress = null)
    {
        var transport = Open(backend, false, progress, serialPort);
        using (backend == UsbBackend.Mock ? null : transport)
        {
            var conn = new OdinConnection(transport, progress ?? NullFlashProgress.Instance, ownsTransport: false);
            return conn.QueryDeviceInfo();
        }
    }
}
