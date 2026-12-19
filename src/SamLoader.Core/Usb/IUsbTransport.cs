namespace SamLoader.Core.Usb;

/// <summary>A duplex data transport for USB bulk or serial (VCOM) communication.</summary>
public interface IUsbTransport : IDisposable
{
    /// <summary>Resets the transport state and drains pending input.</summary>
    void Reset();

    /// <summary>Sends a buffer. Returns false on failure.</summary>
    bool Send(ReadOnlySpan<byte> data, int timeoutMs, bool retry);

    /// <summary>Receives into a buffer, returning the number of bytes read or -1 on failure.</summary>
    int Receive(Span<byte> data, int timeoutMs, bool retry);

    /// <summary>The USB product descriptor string, if available.</summary>
    string? ProductName { get; }

    /// <summary>A human readable description of the connected device.</summary>
    string Description { get; }
}

/// <summary>Available transport backends.</summary>
public enum UsbBackend
{
    /// <summary>Virtual COM port provided by the official Samsung USB driver.</summary>
    Vcom,

    /// <summary>A simulated device for testing without hardware.</summary>
    Mock,
}

/// <summary>Information about a detected Samsung USB device.</summary>
public sealed record UsbDeviceCandidate(UsbBackend Backend, ushort VendorId, ushort ProductId, string Location,
    string? Product)
{
    public override string ToString() =>
        $"{Backend}: {VendorId:X4}:{ProductId:X4} {Product ?? ""} ({Location})".Replace("  ", " ");
}

/// <summary>Logging delegate used by transports for verbose diagnostics.</summary>
public delegate void TransportLog(string message);
