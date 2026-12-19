using System.IO.Ports;

namespace SamLoader.Core.Usb;

/// <summary>
/// Virtual COM port transport. On Windows this works with the official Samsung USB driver
/// (usbser.sys) without replacing it.
/// </summary>
public sealed class SerialTransport : IUsbTransport
{
    private readonly SerialPort _port;
    private readonly TransportLog? _log;

    public string? ProductName { get; }
    public string Description { get; }

    private SerialTransport(SerialPort port, string? product, string description, TransportLog? log)
    {
        _port = port;
        ProductName = product;
        Description = description;
        _log = log;
    }

    /// <summary>Opens the given serial port.</summary>
    public static SerialTransport Open(string portName, string? product, TransportLog? log)
    {
        var port = new SerialPort(portName, 115_200)
        {
            ReadTimeout = 1000,
            WriteTimeout = 1000,
            ReadBufferSize = 1024 * 1024,
            WriteBufferSize = 2 * 1024 * 1024,
            Handshake = Handshake.None,
            DtrEnable = true,
            RtsEnable = true,
        };
        try
        {
            port.Open();
        }
        catch (Exception e)
        {
            port.Dispose();
            throw new Odin.OdinException($"Serial port error: Failed to open port {portName}: {e.Message}", e);
        }

        log?.Invoke($"Opened serial port {portName}{(product != null ? $" ({product})" : "")}");
        return new SerialTransport(port, product, $"{product ?? "Samsung VCOM"} ({portName})", log);
    }

    /// <summary>Lists serial ports belonging to USB devices matching the predicate.</summary>
    public static List<UsbDeviceCandidate> Enumerate(Func<ushort, ushort, bool> predicate)
    {
        var result = new List<UsbDeviceCandidate>();
        try
        {
            foreach (var port in SetupApiPorts.EnumeratePresent())
            {
                if (port.VendorId is { } vid && port.ProductId is { } pid && predicate(vid, pid))
                    result.Add(new UsbDeviceCandidate(UsbBackend.Vcom, vid, pid, port.PortName, port.FriendlyName));
            }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            // Enumeration is best effort
        }
        return result;
    }

    /// <summary>All serial port names known to the OS (for manual selection).</summary>
    public static string[] GetPortNames()
    {
        try
        {
            return SerialPort.GetPortNames().Order(StringComparer.Ordinal).ToArray();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public void Reset()
    {
        try
        {
            _port.DiscardInBuffer();
            _port.DiscardOutBuffer();
        }
        catch (Exception e)
        {
            _log?.Invoke($"WARNING: Failed to reset device! Result: {e.Message}");
        }
    }

    public bool Send(ReadOnlySpan<byte> data, int timeoutMs, bool retry)
    {
        if (data.Length == 0)
            return true;

        _port.WriteTimeout = Math.Max(timeoutMs, 1);
        var buffer = data.ToArray();
        var attempts = retry ? 6 : 1;
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            if (attempt > 0)
            {
                _log?.Invoke(" Retrying...");
                Thread.Sleep(250 * attempt);
            }
            try
            {
                _port.BaseStream.Write(buffer, 0, buffer.Length);
                _port.BaseStream.Flush();
                return true;
            }
            catch (Exception e) when (e is TimeoutException or IOException or InvalidOperationException)
            {
                if (retry)
                    _log?.Invoke($"WARNING: Serial error whilst sending transfer: {e.Message}");
            }
        }
        return false;
    }

    public int Receive(Span<byte> data, int timeoutMs, bool retry)
    {
        if (data.Length == 0)
            return 0;

        _port.ReadTimeout = Math.Max(timeoutMs, 1);
        var buffer = new byte[data.Length];
        var attempts = retry ? 6 : 1;
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            if (attempt > 0)
            {
                _log?.Invoke(" Retrying...");
                Thread.Sleep(250 * attempt);
            }
            try
            {
                var n = _port.Read(buffer, 0, buffer.Length);
                buffer.AsSpan(0, n).CopyTo(data);
                return n;
            }
            catch (TimeoutException)
            {
                // retry if allowed
            }
            catch (Exception e) when (e is IOException or InvalidOperationException)
            {
                if (retry)
                    _log?.Invoke($"WARNING: Serial error whilst receiving transfer: {e.Message}");
            }
        }
        return -1;
    }

    public void Dispose()
    {
        try { _port.Close(); }
        catch { /* ignore */ }
        _port.Dispose();
    }
}
