using System.Text;
using Velopack;
using Velopack.Logging;
using Velopack.Sources;

namespace SamLoader.Gui.Updates;

/// <summary>
/// Velopack update source for a plain web folder (GitHub's releases/latest/download) that only hands out a feed
/// whose signature checks out. Packages are then downloaded by Velopack, which verifies each one
/// against the SHA-256 in this (signed) feed before applying it.
/// </summary>
internal sealed class SignedWebSource : IUpdateSource
{
    private readonly Uri _baseUri;
    private readonly HttpClient _http;
    private readonly SimpleWebSource _packages;

    public SignedWebSource(Uri baseUri, HttpClient http)
    {
        _baseUri = baseUri;
        _http = http;
        _packages = new SimpleWebSource(baseUri);
    }

    public async Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel, Guid? stagingId = null, VelopackAsset? latestLocalRelease = null)
    {
        var name = $"releases.{channel}.json";
        var feed = await _http.GetByteArrayAsync(new Uri(_baseUri, name)).ConfigureAwait(false);
        var signature = await _http.GetStringAsync(new Uri(_baseUri, name + ".sig")).ConfigureAwait(false);
        if (!UpdateSignature.Verify(feed, signature))
        {
            throw new UpdateSignatureException($"The signature of {name} does not match. The update was not installed.");
        }

        return VelopackAssetFeed.FromJson(Encoding.UTF8.GetString(feed));
    }

    public Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset releaseEntry, string localFile, Action<int> progress, CancellationToken cancelToken = default)
        => _packages.DownloadReleaseEntry(logger, releaseEntry, localFile, progress, cancelToken);
}

/// <summary>The feed on the server was not signed with our key.</summary>
public sealed class UpdateSignatureException : Exception
{
    public UpdateSignatureException(string message)
        : base(message)
    {
    }

    public UpdateSignatureException()
    {
    }

    public UpdateSignatureException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
