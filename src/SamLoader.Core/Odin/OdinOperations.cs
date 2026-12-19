using SamLoader.Core.Pit;
using SamLoader.Core.Usb;

namespace SamLoader.Core.Odin;

/// <summary>Connection settings shared by all device operations.</summary>
public sealed record DeviceConnectionOptions
{
    public UsbBackend Backend { get; init; } = DeviceManager.DefaultBackend;

    /// <summary>Explicit serial port for the VCOM backend (auto-detected when null).</summary>
    public string? SerialPort { get; init; }

    public bool Verbose { get; init; }

    /// <summary>
    /// Protocol state of the connected device across operations. When set, an operation after a session that ended
    /// without a reboot continues without a handshake. Without it every operation starts with a handshake.
    /// </summary>
    public DeviceProtocolState? State { get; init; }
}

/// <summary>
/// After a session that ended without a reboot the bootloader stays in command mode: it no longer answers the
/// "ODIN" handshake or the DVIF query, and the next session has to begin without a handshake (Heimdall's
/// <c>--resume</c>). Reset it when the device disconnects.
/// </summary>
public sealed class DeviceProtocolState
{
    /// <summary>The handshake was done on this connection and the device has not been rebooted since.</summary>
    public bool HandshakeDone { get; set; }
}

/// <summary>
/// High-level device operations (equivalent to the samloader CLI actions).
/// All methods are blocking and should be run on a background thread from UI code.
/// </summary>
public static class OdinOperations
{
    private static T WithSession<T>(DeviceConnectionOptions conn, IFlashProgress progress,
        Func<OdinSession, T> action)
    {
        var transport = DeviceManager.Open(conn.Backend, conn.Verbose, progress, conn.SerialPort);
        using var connection = new OdinConnection(transport, progress, ownsTransport: conn.Backend != UsbBackend.Mock);
        var state = conn.State;
        var resume = state?.HandshakeDone == true;
        connection.Initialize(resume);
        if (state != null)
            state.HandshakeDone = true;

        OdinSession session;
        try
        {
            session = connection.BeginSession();
        }
        catch (OdinException e) when (resume)
        {
            // The device is not in the state we assumed (e.g. replugged in between): do a handshake next time.
            state!.HandshakeDone = false;
            throw new OdinException(
                "The device did not respond. Unplug it and connect it again (it stays in download mode), then retry.", e);
        }
        return action(session);
    }

    private static void Rebooted(DeviceConnectionOptions conn, RebootMode reboot)
    {
        if (reboot != RebootMode.None && conn.State != null)
            conn.State.HandshakeDone = false;
    }

    private static void FinishSession(OdinSession session, RebootMode reboot)
    {
        session.EndSession();
        switch (reboot)
        {
            case RebootMode.Normal: session.RebootDevice(); break;
            case RebootMode.Download: session.RebootToDownload(); break;
        }
    }

    /// <summary>Flashes packages / images according to <paramref name="options"/>.</summary>
    public static void Flash(DeviceConnectionOptions conn, FlashOptions options, IFlashProgress progress,
        CancellationToken ct = default)
    {
        if (options.SalesCode is { } code && !OdinSession.IsValidSalesCode(code))
            throw new FlashException($"Invalid CSC code \"{code}\": must be 3 alphanumeric ASCII characters.");
        if (options.PitPath is { } pit && !File.Exists(pit))
            throw new FlashException($"PIT file \"{pit}\" does not exist.");
        foreach (var f in options.Packages.Concat(options.Partitions.Select(p => p.FilePath)))
        {
            if (!File.Exists(f))
                throw new FlashException($"File \"{f}\" does not exist.");
        }
        if (options.Packages.Count == 0 && options.Partitions.Count == 0 && options.SalesCode == null
            && !options.Erase && options.RebootMode != RebootMode.Download && options.PitPath == null)
            throw new FlashException(
                "No packages, files, partitions, CSC code, erase option, or redownload option specified for flashing.");

        FlashManager.VerifyPackages(options, progress, ct);
        WithSession(conn, progress, session =>
        {
            new FlashManager(session, options).Execute(ct);
            Rebooted(conn, options.RebootMode);
            return 0;
        });
    }

    /// <summary>Downloads the device PIT as raw bytes.</summary>
    public static byte[] DumpPit(DeviceConnectionOptions conn, RebootMode reboot, IFlashProgress progress) =>
        WithSession(conn, progress, session =>
        {
            progress.Log("Downloading device's PIT file");
            var data = session.ReceivePit();
            FinishSession(session, reboot);
            Rebooted(conn, reboot);
            return data;
        });

    /// <summary>Downloads and parses the device PIT.</summary>
    public static PitData ReadPit(DeviceConnectionOptions conn, RebootMode reboot, IFlashProgress progress) =>
        PitData.Parse(DumpPit(conn, reboot, progress));
}
