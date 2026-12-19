using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace SamLoader.Core.Fus;

/// <summary>
/// Firmware version information parsed from server responses (version.xml or history.xml).
/// </summary>
public sealed class VersionInfo
{
    /// <summary>The latest available stable firmware version string.</summary>
    public required string Latest { get; init; }

    /// <summary>Previous stable firmware versions, sorted from newer to older build.</summary>
    public required IReadOnlyList<string> Previous { get; init; }

    /// <summary>Beta firmware versions, sorted from newer to older build.</summary>
    public required IReadOnlyList<string> Beta { get; init; }

    /// <summary>Marketing name such as "Galaxy S25 (SM-S931B)", when the server sends it.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Android version and release date per (normalized) version string, as far as known.</summary>
    public IReadOnlyDictionary<string, FirmwareReleaseInfo> Releases { get; init; } =
        new Dictionary<string, FirmwareReleaseInfo>();
}

/// <summary>
/// Detailed information about a firmware binary package.
/// </summary>
public sealed class BinaryInform
{
    /// <summary>The firmware build version identifier (PDA/CSC/PHONE/PHONE).</summary>
    public string Version { get; init; } = "";

    /// <summary>The name of the firmware file on the server.</summary>
    public string Filename { get; init; } = "";

    /// <summary>The relative URL path on the server.</summary>
    public string Path { get; init; } = "";

    /// <summary>The size of the (encrypted) firmware package in bytes.</summary>
    public long Size { get; init; }

    /// <summary>The 128-bit AES decryption key.</summary>
    public byte[] Key { get; init; } = [];

    /// <summary>The device model type classification string.</summary>
    public string ModelType { get; init; } = "";

    /// <summary>Marketing name such as "Galaxy S25 (SM-S931B)".</summary>
    public string? DisplayName { get; init; }

    /// <summary>Android major version, taken from the AP package name (<c>…_OS17.tar.md5</c>).</summary>
    public int? AndroidVersion { get; init; }

    /// <summary>The CSC / sales region code.</summary>
    public string Region { get; init; } = "";

    /// <summary>The file name of the decrypted package (without .enc2/.enc4 suffix).</summary>
    public string DecryptedFilename
    {
        get
        {
            foreach (var suffix in new[] { ".enc4", ".enc2" })
            {
                if (Filename.EndsWith(suffix, StringComparison.Ordinal))
                    return Filename[..^suffix.Length];
            }
            return Filename;
        }
    }

    internal static BinaryInform? Parse(string xml)
    {
        var kv = FusXml.ParseXmlData(xml);
        if (kv == null)
            return null;

        var fwVer = Take(kv, "BINARY_SW_VERSION") ?? Take(kv, "LATEST_FW_VERSION");
        var filename = Take(kv, "BINARY_NAME");
        var region = Take(kv, "BINARY_LOCAL_CODE") ?? Take(kv, "DEVICE_LOCAL_CODE");
        if (fwVer == null || filename == null || region == null)
            return null;

        byte[] key;
        if (filename.EndsWith(".enc2", StringComparison.Ordinal))
        {
            var model = Take(kv, "BINARY_MODEL_NAME") ?? Take(kv, "DEVICE_MODEL_NAME") ?? filename.Split('_')[0];
            key = MD5.HashData(Encoding.UTF8.GetBytes($"{region}:{model}:{fwVer}"));
        }
        else
        {
            var logicVal = Take(kv, "LOGIC_VALUE_FACTORY") ?? Take(kv, "LOGIC_VALUE_HOME");
            if (logicVal == null)
                return null;
            key = MD5.HashData(Encoding.UTF8.GetBytes(FusXml.GetLogicCheck(fwVer, logicVal)));
        }

        var displayName = Take(kv, "BINARY_MODEL_DISPLAYNAME")?.Trim();
        var apFile = Take(kv, "DEVICE_PDA_CODE1_FILE");
        var path = Take(kv, "MODEL_PATH");
        var sizeStr = Take(kv, "BINARY_BYTE_SIZE");
        var modelType = Take(kv, "DEVICE_MODEL_TYPE");
        if (path == null || modelType == null || !long.TryParse(sizeStr, out var size))
            return null;

        return new BinaryInform
        {
            Version = fwVer,
            Filename = filename,
            Path = path,
            Size = size,
            Key = key,
            ModelType = modelType,
            Region = region,
            DisplayName = string.IsNullOrEmpty(displayName) ? null : displayName,
            AndroidVersion = FirmwareVersion.AndroidVersionFromFileName(apFile),
        };
    }

    private static string? Take(Dictionary<string, string> kv, string key) =>
        kv.Remove(key, out var value) ? value : null;
}

/// <summary>
/// XML request builders and response parsers for the FUS protocol.
/// </summary>
internal static class FusXml
{
    internal static string GetLogicCheck(string input, string nonce)
    {
        var sb = new StringBuilder(nonce.Length);
        foreach (var c in nonce)
        {
            var idx = c & 0xf;
            sb.Append(idx < input.Length ? input[idx] : '.');
        }
        return sb.ToString();
    }

    internal static string NormalizeVersion(string v)
    {
        var parts = v.Split('/').ToList();
        if (parts.Count == 3)
            parts.Add(parts[0]);
        if (parts.Count >= 3 && parts[2].Length == 0)
            parts[2] = parts[0];
        return string.Join('/', parts);
    }

    /// <summary>
    /// Returns the text of an element, mirroring roxmltree semantics (null when the element has no text).
    /// </summary>
    private static string? ElementText(XElement e)
    {
        var text = e.Nodes().OfType<XText>().FirstOrDefault();
        return text?.Value is { Length: > 0 } s ? s : null;
    }

    internal static VersionInfo? ParseVersionXml(string xml)
    {
        XDocument doc;
        try { doc = XDocument.Parse(xml); }
        catch { return null; }

        var latestNode = doc.Descendants("latest").FirstOrDefault();
        var latestText = latestNode == null ? null : ElementText(latestNode)?.Trim();
        if (string.IsNullOrEmpty(latestText))
            return null;

        var entries = new List<(ulong RCount, ulong FwSize, string Version)>();
        var upgrade = doc.Descendants("upgrade").FirstOrDefault();
        if (upgrade != null)
        {
            foreach (var value in upgrade.Elements("value"))
            {
                var trimmed = ElementText(value)?.Trim();
                if (string.IsNullOrEmpty(trimmed))
                    continue;
                ulong.TryParse(value.Attribute("rcount")?.Value, out var rcount);
                ulong.TryParse(value.Attribute("fwsize")?.Value, out var fwsize);
                entries.Add((rcount, fwsize, NormalizeVersion(trimmed)));
            }
        }

        var previous = entries.OrderBy(e => e.RCount).ThenBy(e => e.FwSize).Select(e => e.Version).ToList();

        var latest = NormalizeVersion(latestText);
        var releases = new Dictionary<string, FirmwareReleaseInfo>();
        if (int.TryParse(latestNode!.Attribute("o")?.Value, out var os) && os > 0)
            releases[latest] = new FirmwareReleaseInfo(os, null);

        return new VersionInfo
        {
            Latest = latest,
            Previous = previous,
            Beta = [],
            Releases = releases,
        };
    }

    internal static string BinaryInformRequest(string model, string region, string fw, string nonce)
    {
        var logicCheck = GetLogicCheck(fw, nonce);
        return $"""
            <FUSMsg>
            <FUSHdr><ProtoVer>1.0</ProtoVer><SessionID>0</SessionID><MsgID>1</MsgID></FUSHdr>
            <FUSBody>
                <Put>
                    <CmdID>1</CmdID>
                    <ACCESS_MODE><Data>1</Data></ACCESS_MODE>
                    <BINARY_NATURE><Data>1</Data></BINARY_NATURE>
                    <REQUEST_TYPE><Data>2</Data></REQUEST_TYPE>
                    <LOGIC_CHECK><Data>{logicCheck}</Data></LOGIC_CHECK>
                    <BINARY_SW_VERSION><Data>{fw}</Data></BINARY_SW_VERSION>
                    <BINARY_LOCAL_CODE><Data>{region}</Data></BINARY_LOCAL_CODE>
                    <BINARY_MODEL_NAME><Data>{model}</Data></BINARY_MODEL_NAME>
                </Put>
                <Get>
                    <CmdID>2</CmdID>
                    <BINARY_SW_VERSION></BINARY_SW_VERSION>
                </Get>
            </FUSBody>
            </FUSMsg>
            """;
    }

    internal static string BinaryInitRequest(string filename, string nonce, string fw, string modelType, string region)
    {
        var start = Math.Max(filename.Length - 25, 0);
        var end = Math.Max(filename.Length - 9, 0);
        var checkInput = filename[start..end];
        var logicCheck = GetLogicCheck(checkInput, nonce);
        return $"""
            <FUSMsg>
            <FUSHdr><ProtoVer>1.0</ProtoVer><SessionID>0</SessionID><MsgID>1</MsgID></FUSHdr>
            <FUSBody>
                <Put>
                    <BINARY_NAME><Data>{filename}</Data></BINARY_NAME>
                    <BINARY_SW_VERSION><Data>{fw}</Data></BINARY_SW_VERSION>
                    <DEVICE_LOCAL_CODE><Data>{region}</Data></DEVICE_LOCAL_CODE>
                    <DEVICE_MODEL_TYPE><Data>{modelType}</Data></DEVICE_MODEL_TYPE>
                    <LOGIC_CHECK><Data>{logicCheck}</Data></LOGIC_CHECK>
                </Put>
            </FUSBody>
            </FUSMsg>
            """;
    }

    internal static string HistoryRequest(string model, string region) => $"""
        <FUSMsg>
        <FUSHdr><ProtoVer>1</ProtoVer><SessionID>0</SessionID><MsgID>1</MsgID></FUSHdr>
        <FUSBody>
            <Put>
                <CmdID>1</CmdID>
                <ACCESS_MODE><Data>1</Data></ACCESS_MODE>
                <BINARY_LOCAL_CODE><Data>{region}</Data></BINARY_LOCAL_CODE>
                <BINARY_MODEL_NAME><Data>{model}</Data></BINARY_MODEL_NAME>
            </Put>
        </FUSBody>
        </FUSMsg>
        """;

    internal static Dictionary<string, string>? ParseXmlData(string xml)
    {
        XDocument doc;
        try { doc = XDocument.Parse(xml); }
        catch { return null; }

        var status = doc.Root?.Element("FUSBody")?.Element("Results")?.Element("Status");
        var statusText = status == null ? null : ElementText(status);
        if (statusText != "200" && statusText != "S00")
            return null;

        return GetNodeData(doc.Root!);
    }

    internal static Dictionary<string, string> GetNodeData(XElement node)
    {
        var kv = new Dictionary<string, string>();
        foreach (var data in node.Descendants("Data"))
        {
            var value = ElementText(data);
            if (value != null && data.Parent != null)
                kv[data.Parent.Name.LocalName] = value;
        }
        return kv;
    }

    private sealed record BinaryInfo(string SwVersion, string Index, long Sequence, string OpenDate, string? OsName)
    {
        public string OpenDate { get; set; } = OpenDate;
    }

    internal static VersionInfo? ParseHistoryXml(string xml)
    {
        XDocument doc;
        try { doc = XDocument.Parse(xml); }
        catch { return null; }

        var consolidated = new Dictionary<(string, string, long), BinaryInfo>();
        string? displayName = null;
        foreach (var node in doc.Descendants("BINARY_INFO"))
        {
            var kv = GetNodeData(node);
            if (!kv.TryGetValue("BINARY_SW_VERSION", out var sw)
                || !kv.TryGetValue("BINARY_INDEX", out var index)
                || !kv.TryGetValue("BINARY_SEQUENCE", out var seqStr)
                || !long.TryParse(seqStr, out var seq))
                continue;
            var openDate = kv.GetValueOrDefault("BINARY_OPEN_DATE", "");
            displayName ??= kv.GetValueOrDefault("BINARY_MODEL_DISPLAYNAME")?.Trim();

            var key = (sw, index, seq);
            if (consolidated.TryGetValue(key, out var existing))
            {
                if (string.CompareOrdinal(openDate, existing.OpenDate) > 0)
                    existing.OpenDate = openDate;
            }
            else
            {
                consolidated[key] = new BinaryInfo(sw, index, seq, openDate, kv.GetValueOrDefault("BINARY_OS_NAME"));
            }
        }

        if (consolidated.Count == 0)
            return null;

        // Chronological sorting (newest first)
        var sorted = consolidated.Values
            .OrderByDescending(e => e.Sequence)
            .ThenByDescending(e => e.OpenDate, StringComparer.Ordinal)
            .ToList();

        var previous = Dedup(sorted.Where(e => e.Index != "90").Select(e => NormalizeVersion(e.SwVersion)));
        var beta = Dedup(sorted.Where(e => e.Index == "90").Select(e => NormalizeVersion(e.SwVersion)));

        if (previous.Count == 0)
            return null;

        var releases = new Dictionary<string, FirmwareReleaseInfo>();
        foreach (var e in sorted)
        {
            var v = NormalizeVersion(e.SwVersion);
            if (releases.ContainsKey(v))
                continue;
            DateTime? date = DateTime.TryParseExact(e.OpenDate, "yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d) ? d : null;
            releases[v] = new FirmwareReleaseInfo(FirmwareVersion.AndroidVersionFromOsName(e.OsName), date);
        }

        var latest = previous[0];
        previous.RemoveAt(0);
        return new VersionInfo
        {
            Latest = latest,
            Previous = previous,
            Beta = beta,
            DisplayName = string.IsNullOrEmpty(displayName) ? null : displayName,
            Releases = releases,
        };
    }

    /// <summary>Removes consecutive duplicates (like Rust's <c>Vec::dedup</c>).</summary>
    private static List<string> Dedup(IEnumerable<string> items)
    {
        var result = new List<string>();
        foreach (var item in items)
        {
            if (result.Count == 0 || result[^1] != item)
                result.Add(item);
        }
        return result;
    }
}
