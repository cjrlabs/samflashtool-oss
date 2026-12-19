using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace SamLoader.Core.Fus;

/// <summary>
/// Error raised by the FUS client.
/// </summary>
public class FusException : Exception
{
    public FusException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Client coordinating API communication, authentication, and file downloading
/// with the Samsung Firmware Update Server (FUS).
/// </summary>
public sealed class FusClient : IDisposable
{
    private const string FusBaseUrl = "https://neofussvr.sslcs.cdngc.net/";
    private const string DownloadBaseUrl = "http://cloud-neofussvr.samsungmobile.com/NF_SmartDownloadBinaryForMass.do?file=";

    /// <summary>Timeout applied to control requests and to each individual read of a download stream.</summary>
    internal static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http;

    // Authentication token state. The download GET signs every request with
    // encnonce/auth; these expire, so they are guarded by a lock and refreshed
    // on HTTP 401 by a single reauthentication.
    private readonly object _authLock = new();
    private string _auth = "";
    private string _nonce = "";
    private string _encNonce = "";

    // Reauthentication generation counter, serialized by the semaphore.
    private readonly SemaphoreSlim _reauthLock = new(1, 1);
    private long _reauthGen;

    /// <summary>The resolved binary download metadata for the active firmware session.</summary>
    public BinaryInform Info { get; internal set; } = new();

    private FusClient(HttpClient http)
    {
        _http = http;
    }

    internal static FusClient CreateMock(BinaryInform info) => new(new HttpClient()) { Info = info };

    /// <summary>
    /// Creates a new client and performs the FUS handshake to obtain a session nonce.
    /// </summary>
    public static async Task<FusClient> CreateAsync(CancellationToken ct = default)
    {
        var handler = new SocketsHttpHandler
        {
            UseCookies = true,
            CookieContainer = new CookieContainer(),
            ConnectTimeout = TimeSpan.FromSeconds(15),
            AutomaticDecompression = DecompressionMethods.None,
            MaxConnectionsPerServer = 64,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        };
        var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var client = new FusClient(http);
        try
        {
            using var resp = await client.MakeRequestAsync("NF_SmartDownloadGenerateNonce.do", client.ApplyHeaders, "", ct);
        }
        catch
        {
            client.Dispose();
            throw;
        }
        return client;
    }

    /// <summary>
    /// Queries and fetches the public version.xml document for the given model and region.
    /// </summary>
    public static async Task<VersionInfo> FetchVersionXmlAsync(string model, string region, CancellationToken ct = default)
    {
        using var http = new HttpClient { Timeout = IoTimeout };
        using var req = new HttpRequestMessage(HttpMethod.Get,
            $"https://fota-cloud-dn.ospserver.net:443/firmware/{region}/{model}/version.xml");
        req.Headers.TryAddWithoutValidation("User-Agent", "Kies2.0_FUS");
        using var resp = await http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var xml = await resp.Content.ReadAsStringAsync(ct);
        return FusXml.ParseVersionXml(xml) ?? throw new FusException("Failed to parse version.xml");
    }

    /// <summary>
    /// Fetches available firmware versions, trying the FUS history endpoint first and
    /// falling back to the public version.xml.
    /// </summary>
    public static async Task<VersionInfo> FetchVersionsAsync(string model, string region, CancellationToken ct = default)
    {
        try
        {
            using var client = await CreateAsync(ct);
            return await client.FetchHistoryAsync(model, region, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return await FetchVersionXmlAsync(model, region, ct);
        }
    }

    private void ApplyHeaders(HttpRequestHeaders headers)
    {
        string encNonce, auth;
        lock (_authLock)
        {
            encNonce = _encNonce;
            auth = _auth;
        }
        headers.TryAddWithoutValidation("Authorization",
            $"FUS nonce=\"{encNonce}\", signature=\"{auth}\", nc=\"\", type=\"\", realm=\"\", newauth=\"1\"");
        headers.TryAddWithoutValidation("User-Agent", "SMART 2.0");
    }

    private static Action<HttpRequestHeaders> HistoryHeaders(string model) => headers =>
    {
        var (clientNonce, signature) = FusAuth.ComputeHistoryHeaders(model);
        headers.TryAddWithoutValidation("Authorization",
            $"FUS nonce=\"{clientNonce}\", signature=\"{signature}\", nc=\"00000001\", type=\"auth\", realm=\"interface\"");
        headers.TryAddWithoutValidation("User-Agent", "SMART 2.0");
    };

    private async Task<HttpResponseMessage> MakeRequestAsync(string path, Action<HttpRequestHeaders> headers,
        string data, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, FusBaseUrl + path)
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes(data)),
        };
        headers(req.Headers);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(IoTimeout);
        var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token);
        if (!resp.IsSuccessStatusCode)
        {
            var status = resp.StatusCode;
            resp.Dispose();
            throw new HttpRequestException($"FUS request {path} failed with HTTP {(int)status} ({status})", null, status);
        }

        if (resp.Headers.TryGetValues("NONCE", out var values))
        {
            var nonce = values.FirstOrDefault();
            if (!string.IsNullOrEmpty(nonce))
            {
                lock (_authLock)
                {
                    if (nonce != _encNonce)
                    {
                        _encNonce = nonce;
                        _nonce = nonce;
                        _auth = FusAuth.DecryptNonce(nonce);
                    }
                }
            }
        }

        return resp;
    }

    private string CurrentNonce()
    {
        lock (_authLock)
            return _nonce;
    }

    /// <summary>
    /// Queries the server for firmware binary metadata matching the requested model, region, and version.
    /// </summary>
    public async Task<BinaryInform> FetchBinaryInfoAsync(string model, string region, string version,
        CancellationToken ct = default)
    {
        var parts = version.Split('/').ToList();
        if (parts.Count == 3)
            parts.Add(parts[0]);
        var fw = string.Join('/', parts);

        var reqXml = FusXml.BinaryInformRequest(model, region, fw, CurrentNonce());
        using var resp = await MakeRequestAsync("NF_SmartDownloadBinaryInform.do", ApplyHeaders, reqXml, ct);
        var xml = await resp.Content.ReadAsStringAsync(ct);
        Info = BinaryInform.Parse(xml)
               ?? throw new FusException(
                   $"Firmware {fw} for {model}/{region} was not found on the server (invalid BinaryInform response).");
        return Info;
    }

    /// <summary>
    /// Fetches the historical list of released firmware versions for the target model and region.
    /// </summary>
    public async Task<VersionInfo> FetchHistoryAsync(string model, string region, CancellationToken ct = default)
    {
        using var resp = await MakeRequestAsync("SmartHistory.do", HistoryHeaders(model),
            FusXml.HistoryRequest(model, region), ct);
        var xml = await resp.Content.ReadAsStringAsync(ct);
        return FusXml.ParseHistoryXml(xml) ?? throw new FusException("Failed to parse history.xml");
    }

    /// <summary>
    /// Requests a download authorization ticket from FUS for the currently selected firmware file.
    /// </summary>
    public async Task InitDownloadAsync(CancellationToken ct = default)
    {
        var initXml = FusXml.BinaryInitRequest(Info.Filename, CurrentNonce(), Info.Version, Info.ModelType, Info.Region);
        using var resp = await MakeRequestAsync("NF_SmartDownloadBinaryInitForMass.do", ApplyHeaders, initXml, ct);
    }

    /// <summary>
    /// Fetches a byte range of the firmware binary, automatically re-authenticating on HTTP 401.
    /// The returned response must be disposed by the caller. <paramref name="end"/> is inclusive.
    /// </summary>
    internal async Task<HttpResponseMessage> DownloadFileAsync(long? start, long? end, CancellationToken ct)
    {
        var genUsed = Interlocked.Read(ref _reauthGen);
        var resp = await DownloadFileOnceAsync(start, end, ct);
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
        {
            // The download token expired mid-transfer. Refresh it (at most once per
            // expiry across all workers) and retry the request once.
            resp.Dispose();
            await ReauthenticateAsync(genUsed, ct);
            resp = await DownloadFileOnceAsync(start, end, ct);
        }

        if (!resp.IsSuccessStatusCode)
        {
            var status = resp.StatusCode;
            resp.Dispose();
            throw new HttpRequestException($"Download request failed with HTTP {(int)status} ({status})", null, status);
        }
        return resp;
    }

    private async Task<HttpResponseMessage> DownloadFileOnceAsync(long? start, long? end, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, DownloadBaseUrl + Info.Path + Info.Filename);
        ApplyHeaders(req.Headers);
        var range = (start, end) switch
        {
            ({ } s, { } e) => $"bytes={s}-{e}",
            (null, { } e) => $"bytes=0-{e}",
            ({ } s, null) => $"bytes={s}-",
            _ => null,
        };
        if (range != null)
            req.Headers.TryAddWithoutValidation("Range", range);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(IoTimeout);
        try
        {
            return await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Timed out waiting for download response headers");
        }
    }

    /// <summary>
    /// Re-establishes the session after the auth token expired. Idempotent per generation:
    /// the first worker to observe an expiry does the work, others reuse the result.
    /// </summary>
    private async Task ReauthenticateAsync(long genSeen, CancellationToken ct)
    {
        await _reauthLock.WaitAsync(ct);
        try
        {
            if (Interlocked.Read(ref _reauthGen) != genSeen)
                return;
            try
            {
                using (await MakeRequestAsync("NF_SmartDownloadGenerateNonce.do", ApplyHeaders, "", ct)) { }
                await InitDownloadAsync(ct);
                Interlocked.Increment(ref _reauthGen);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Leave the generation untouched so the refresh is retried.
            }
        }
        finally
        {
            _reauthLock.Release();
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        _reauthLock.Dispose();
    }
}
