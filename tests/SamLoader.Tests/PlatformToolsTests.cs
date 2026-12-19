using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using SamLoader.Core.Adb;

namespace SamLoader.Tests;

public sealed class PlatformToolsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"sft-pt-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    private static byte[] MakeZip(bool withAdb = true)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in PlatformToolsRelease.RequiredFiles.Where(n => withAdb || n != "adb.exe"))
            {
                using var w = new StreamWriter(zip.CreateEntry("platform-tools/" + name).Open());
                w.Write(name);
            }
            zip.CreateEntry("platform-tools/fastboot.exe");
        }
        return ms.ToArray();
    }

    private static PlatformToolsRelease Release(byte[] zip, string? sha = null, long? size = null) =>
        new("1.0.0", new Uri("https://dl.google.com/test.zip"), size ?? zip.Length,
            sha ?? Convert.ToHexStringLower(SHA256.HashData(zip)));

    private PlatformTools Tools(byte[] zip, PlatformToolsRelease release) =>
        new(_dir, new HttpClient(new FixedHandler(zip)), release);

    [Fact]
    public async Task InstallsOnlyTheRequiredFiles()
    {
        var zip = MakeZip();
        var tools = Tools(zip, Release(zip));
        Assert.Null(tools.FindAdb());

        var adb = await tools.InstallAsync();

        Assert.Equal(adb, tools.FindAdb());
        var dir = Path.GetDirectoryName(adb)!;
        Assert.True(File.Exists(Path.Combine(dir, ".verified")));
        Assert.False(File.Exists(Path.Combine(dir, "fastboot.exe")));
        Assert.Equal(PlatformToolsRelease.RequiredFiles.Count + 1, Directory.GetFiles(dir).Length);
    }

    [Fact]
    public async Task RejectsWrongChecksum()
    {
        var zip = MakeZip();
        var tools = Tools(zip, Release(zip, sha: new string('0', 64)));
        await Assert.ThrowsAsync<PlatformToolsVerificationException>(() => tools.InstallAsync());
        Assert.Null(tools.FindAdb());
    }

    [Fact]
    public async Task RejectsWrongSize()
    {
        var zip = MakeZip();
        await Assert.ThrowsAsync<PlatformToolsVerificationException>(() => Tools(zip, Release(zip, size: zip.Length - 1)).InstallAsync());
        await Assert.ThrowsAsync<PlatformToolsVerificationException>(() => Tools(zip, Release(zip, size: zip.Length + 1)).InstallAsync());
    }

    [Fact]
    public async Task RejectsArchiveWithoutAdb()
    {
        var zip = MakeZip(withAdb: false);
        var tools = Tools(zip, Release(zip));
        await Assert.ThrowsAsync<PlatformToolsVerificationException>(() => tools.InstallAsync());
        Assert.Null(tools.FindAdb());
    }

    private sealed class FixedHandler(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }
}
