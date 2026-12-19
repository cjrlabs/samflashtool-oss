using System.Globalization;
using System.Net.Sockets;
using System.Text;

namespace SamLoader.Core.Adb;

/// <summary>A device as listed by the ADB server (<c>host:devices-l</c>).</summary>
/// <param name="State">"device" (ready), "unauthorized" (RSA prompt not accepted yet), "offline", "recovery", …</param>
public sealed record AdbDevice(string Serial, string State, string? Model, string? Product)
{
    public bool IsReady => State == "device";
    public bool IsUnauthorized => State == "unauthorized";

    /// <summary>Parses the output of <c>host:devices-l</c>.</summary>
    public static List<AdbDevice> ParseList(string text)
    {
        var result = new List<AdbDevice>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
                continue;
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
                continue;

            // "no permissions" is the only state with a space; the rest are key:value pairs.
            var state = parts[1];
            var rest = 2;
            if (state == "no" && parts.Length > 2 && parts[2].StartsWith("permissions", StringComparison.Ordinal))
            {
                state = "no permissions";
                rest = 3;
            }

            string? Value(string key) => parts.Skip(rest)
                .FirstOrDefault(p => p.StartsWith(key + ":", StringComparison.Ordinal))?[(key.Length + 1)..];

            // devices-l replaces spaces in the model with underscores (SM_S931B).
            result.Add(new AdbDevice(parts[0], state, Value("model")?.Replace('_', '-'), Value("product")));
        }
        return result;
    }
}

/// <summary>Error reported by the ADB server ("FAIL") or a broken protocol exchange.</summary>
public sealed class AdbException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Minimal client for the ADB server's text protocol (TCP 127.0.0.1:5037): list devices, run a shell
/// command, reboot. Each request is a 4-digit hex length followed by the command; the server answers
/// OKAY or FAIL + hex length + message. Needs a running server (<see cref="PlatformTools.StartServerAsync"/>).
/// </summary>
public sealed class AdbClient(string host = "127.0.0.1", int port = 5037)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>True when an ADB server is listening.</summary>
    public async Task<bool> IsServerRunningAsync(CancellationToken ct = default)
    {
        try
        {
            using var stream = await ConnectAsync(ct);
            return true;
        }
        catch (Exception e) when (e is SocketException or IOException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return false;
        }
    }

    public async Task<List<AdbDevice>> ListDevicesAsync(CancellationToken ct = default)
    {
        await using var stream = await ConnectAsync(ct);
        await SendAsync(stream, "host:devices-l", ct);
        return AdbDevice.ParseList(await ReadLengthPrefixedAsync(stream, ct));
    }

    /// <summary>Runs a shell command on the device and returns its output.</summary>
    public async Task<string> ShellAsync(string serial, string command, CancellationToken ct = default)
    {
        await using var stream = await ConnectAsync(ct);
        await SendAsync(stream, "host:transport:" + serial, ct);
        await SendAsync(stream, "shell:" + command, ct);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        return await reader.ReadToEndAsync(timeout.Token);
    }

    /// <summary>Reboots the device; <paramref name="target"/> is e.g. "download" (Samsung) or "" for a normal reboot.</summary>
    public async Task RebootAsync(string serial, string target, CancellationToken ct = default)
    {
        await using var stream = await ConnectAsync(ct);
        await SendAsync(stream, "host:transport:" + serial, ct);
        await SendAsync(stream, "reboot:" + target, ct);
    }

    private async Task<NetworkStream> ConnectAsync(CancellationToken ct)
    {
        var client = new TcpClient { NoDelay = true };
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            await client.ConnectAsync(host, port, timeout.Token);
            return client.GetStream(); // the stream owns the socket
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static async Task SendAsync(NetworkStream stream, string request, CancellationToken ct)
    {
        var payload = Encoding.UTF8.GetBytes(request);
        var frame = Encoding.ASCII.GetBytes(payload.Length.ToString("X4", CultureInfo.InvariantCulture)).Concat(payload).ToArray();
        await stream.WriteAsync(frame, ct);

        var status = await ReadExactAsync(stream, 4, ct);
        if (status == "OKAY")
            return;
        if (status == "FAIL")
            throw new AdbException(await ReadLengthPrefixedAsync(stream, ct));
        throw new AdbException($"Unexpected ADB server response '{status}'");
    }

    private static async Task<string> ReadLengthPrefixedAsync(NetworkStream stream, CancellationToken ct)
    {
        var hex = await ReadExactAsync(stream, 4, ct);
        if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var length))
            throw new AdbException($"Invalid ADB length '{hex}'");
        return await ReadExactAsync(stream, length, ct);
    }

    private static async Task<string> ReadExactAsync(NetworkStream stream, int count, CancellationToken ct)
    {
        var buffer = new byte[count];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            await stream.ReadExactlyAsync(buffer, timeout.Token);
        }
        catch (EndOfStreamException e)
        {
            throw new AdbException("The ADB server closed the connection", e);
        }
        return Encoding.UTF8.GetString(buffer);
    }
}
