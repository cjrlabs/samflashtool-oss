using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;

namespace SamLoader.Core.Adb;

/// <summary>One platform-tools build from Google's repository.</summary>
public sealed record PlatformToolsRelease(string Version, Uri Url, long Size, string Sha256)
{
    /// <summary>
    /// Same pin as DroidDeviceStudio. Update deliberately after a device test: new Version + Url, then size and
    /// SHA-256 of the downloaded zip. Google's repository2-3.xml lists the SHA-1 to cross-check
    /// (here 7fea85bc18d0480bc81d3603952d666f49496e5a).
    /// </summary>
    public static PlatformToolsRelease Pinned { get; } = new(
        "37.0.3",
        new Uri("https://dl.google.com/android/repository/platform-tools_r37.0.3-win.zip"),
        8_188_601,
        "89d108360a3bf2924d3bea837239edaccc22fd6ff5befd3787c4348a9fe4f09d");

    /// <summary>Files we use from the zip (folder <c>platform-tools/</c>); everything else stays out.</summary>
    public static IReadOnlyList<string> RequiredFiles { get; } =
        ["adb.exe", "AdbWinApi.dll", "AdbWinUsbApi.dll", "NOTICE.txt", "source.properties"];
}

/// <summary>The download didn't match the pinned size or SHA-256 (corrupt, truncated or tampered).</summary>
public sealed class PlatformToolsVerificationException(string message) : Exception(message);

/// <summary>
/// Google's Android SDK Platform-Tools (adb.exe). Google's license does not allow redistributing them, so the
/// app downloads exactly the pinned release from dl.google.com and checks size and SHA-256 before using it.
/// They live in <c>&lt;data&gt;\platform-tools\&lt;version&gt;</c>; a folder only counts once its marker file
/// exists, which is written after verification and unpacking.
/// <para>Developers can point <c>SAMFLASHTOOL_PLATFORM_TOOLS</c> at an existing platform-tools folder.</para>
/// </summary>
public sealed class PlatformTools
{
    public const string OverrideVariable = "SAMFLASHTOOL_PLATFORM_TOOLS";
    private const string Marker = ".verified";

    private readonly string _root;
    private readonly HttpClient _http;
    private readonly PlatformToolsRelease _release;

    public PlatformTools(string dataDirectory, HttpClient http, PlatformToolsRelease? release = null)
    {
        _root = Path.Combine(dataDirectory, "platform-tools");
        _http = http;
        _release = release ?? PlatformToolsRelease.Pinned;
    }

    public string Version => _release.Version;

    private string VersionDirectory => Path.Combine(_root, _release.Version);

    /// <summary>adb.exe when it is ready, otherwise null.</summary>
    public string? FindAdb()
    {
        if (Environment.GetEnvironmentVariable(OverrideVariable) is { Length: > 0 } custom)
            return File.Exists(Path.Combine(custom, "adb.exe")) ? Path.Combine(custom, "adb.exe") : null;
        return File.Exists(Path.Combine(VersionDirectory, Marker)) ? Path.Combine(VersionDirectory, "adb.exe") : null;
    }

    /// <summary>Downloads, verifies and unpacks the pinned release. Progress is 0..1. Returns adb.exe.</summary>
    public async Task<string> InstallAsync(IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (FindAdb() is { } ready)
            return ready;

        Directory.CreateDirectory(_root);
        var zipPath = Path.Combine(_root, $"{_release.Version}.zip.download");
        var staging = Path.Combine(_root, $"{_release.Version}.staging");
        try
        {
            await DownloadAsync(zipPath, progress, ct);
            Unpack(zipPath, staging);
            TryDeleteDirectory(VersionDirectory);
            Directory.Move(staging, VersionDirectory);
            await File.WriteAllTextAsync(Path.Combine(VersionDirectory, Marker), _release.Sha256, ct);
        }
        finally
        {
            TryDelete(zipPath);
            TryDeleteDirectory(staging);
        }

        RemoveOtherVersions();
        return FindAdb()!;
    }

    private async Task DownloadAsync(string zipPath, IProgress<double>? progress, CancellationToken ct)
    {
        using var response = await _http.GetAsync(_release.Url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var source = await response.Content.ReadAsStreamAsync(ct))
        await using (var target = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                total += read;
                if (total > _release.Size)
                    throw new PlatformToolsVerificationException($"The download is larger than the expected {_release.Size} bytes.");
                sha.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), ct);
                progress?.Report((double)total / _release.Size);
            }

            if (total != _release.Size)
                throw new PlatformToolsVerificationException($"The download has {total} bytes instead of {_release.Size}.");
        }

        var actual = Convert.ToHexStringLower(sha.GetHashAndReset());
        if (!string.Equals(actual, _release.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new PlatformToolsVerificationException($"SHA-256 mismatch: expected {_release.Sha256}, got {actual}.");
    }

    /// <summary>Extracts only the known files by name, so no entry can write outside the folder.</summary>
    private static void Unpack(string zipPath, string staging)
    {
        TryDeleteDirectory(staging);
        Directory.CreateDirectory(staging);
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var name in PlatformToolsRelease.RequiredFiles)
        {
            var entry = zip.GetEntry("platform-tools/" + name)
                        ?? throw new PlatformToolsVerificationException($"The download has no {name}.");
            entry.ExtractToFile(Path.Combine(staging, name));
        }
    }

    private void RemoveOtherVersions()
    {
        foreach (var directory in Directory.EnumerateDirectories(_root))
        {
            // An old adb server may still run from there; then it goes on the next start.
            if (!string.Equals(Path.GetFileName(directory), _release.Version, StringComparison.OrdinalIgnoreCase))
                TryDeleteDirectory(directory);
        }
    }

    /// <summary>
    /// Runs <c>adb start-server</c>. Only call it when no server is running: adb would otherwise replace a
    /// server of another version (e.g. one started by Android Studio).
    /// </summary>
    public static Task StartServerAsync(string adbPath, CancellationToken ct = default) => RunAsync(adbPath, "start-server", ct);

    public static Task KillServerAsync(string adbPath, CancellationToken ct = default) => RunAsync(adbPath, "kill-server", ct);

    private static async Task RunAsync(string adbPath, string args, CancellationToken ct)
    {
        // No output redirection: "start-server" leaves a daemon running that inherits the starter's handles,
        // so reading a pipe to its end would never finish. Wait for the process exit instead.
        var psi = new ProcessStartInfo(adbPath, args) { UseShellExecute = false, CreateNoWindow = true };
        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {adbPath}");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await process.WaitForExitAsync(timeout.Token);
        if (process.ExitCode != 0)
            throw new AdbException($"adb {args} failed with exit code {process.ExitCode}");
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
