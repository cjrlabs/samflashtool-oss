using SamLoader.Core.Pit;

namespace SamLoader.Core.Odin;

/// <summary>Device reboot behavior after a flash session.</summary>
public enum RebootMode
{
    /// <summary>End the session and stay in Download Mode.</summary>
    None,

    /// <summary>Reboot normally.</summary>
    Normal,

    /// <summary>Reboot back into Download Mode.</summary>
    Download,
}

/// <summary>An individual image to flash, optionally to an explicit partition (name or numeric ID).</summary>
/// <param name="Partition">Partition name or ID. When null the partition is matched via the PIT flash filename.</param>
/// <param name="FilePath">Path to the image (a <c>.lz4</c> suffix marks LZ4 compressed images).</param>
public sealed record PartitionFile(string? Partition, string FilePath);

/// <summary>Options for a flash operation.</summary>
public sealed class FlashOptions
{
    /// <summary>TAR packages (BL, AP, CP, CSC/HOME_CSC, USERDATA) in positional order.</summary>
    public List<string> Packages { get; init; } = [];

    /// <summary>Individual image files.</summary>
    public List<PartitionFile> Partitions { get; init; } = [];

    /// <summary>Optional explicit PIT file to flash (re-partition).</summary>
    public string? PitPath { get; init; }

    public RebootMode RebootMode { get; init; } = RebootMode.Normal;
    public bool SkipSizeCheck { get; init; }
    public bool SkipMd5 { get; init; }

    /// <summary>Low-level NAND erase of USERDATA before flashing.</summary>
    public bool Erase { get; init; }

    /// <summary>Optional 3-letter CSC / sales code to set.</summary>
    public string? SalesCode { get; init; }
}

/// <summary>
/// Orchestrates the flash pipeline: MD5 verification, TAR indexing, PIT handling,
/// partition mapping and transfer.
/// </summary>
public sealed class FlashManager(OdinSession session, FlashOptions options)
{
    private byte[]? _pitFileBytes;
    private uint? _superUsedSize;
    private bool _hasDownloadList;

    /// <summary>Something was already written (erase or PIT) before the partitions; for honest error messages.</summary>
    private string? _alreadyWritten;

    private IFlashProgress Progress => session.Progress;

    private sealed record IndexedEntry(string OriginalName, string NormalizedName, FileRegion Region, bool IsLz4);

    /// <summary>Executes the flash sequence.</summary>
    public void Execute(CancellationToken ct = default)
    {
        // Step 0: set the device sales code if configured
        if (options.SalesCode is { } salesCode)
        {
            Progress.Log($"Setting device sales code to {salesCode}...");
            session.SetSalesCode(salesCode);
        }

        // Nothing to flash: optionally erase, then finish the session
        if (options.Packages.Count == 0 && options.Partitions.Count == 0 && options.PitPath == null)
        {
            if (options.Erase)
                session.NandErase();
            switch (options.RebootMode)
            {
                case RebootMode.Normal: session.RebootDevice(); break;
                case RebootMode.Download: session.RebootToDownload(); break;
                default: session.EndSession(); break;
            }
            return;
        }

        // Step 1: explicit PIT
        if (options.PitPath is { } pitPath)
        {
            try { _pitFileBytes = File.ReadAllBytes(pitPath); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new FlashException($"Failed to open file \"{pitPath}\": {e.Message}", e);
            }
        }

        // Step 2: verify and index packages
        var resolved = ScanTarPackages();

        // Step 3: flash PIT if available, then download the active PIT
        var pit = DownloadAndParsePit();

        // Step 4: map entries and files to partitions
        var infos = BuildPartitionInfos(pit, resolved);

        if (_superUsedSize == null)
        {
            var super = infos.FirstOrDefault(i => i.PitEntry.PartitionName == "SUPER"
                                                  || string.Equals(i.PitEntry.FlashFilename, "super.img",
                                                      StringComparison.OrdinalIgnoreCase));
            if (super != null)
                _superUsedSize = LpInspector.InspectSuper(super);
        }

        // Step 5: flash
        FlashPartitions(infos, ct);
    }

    /// <summary>
    /// Checks that the packages exist and match their MD5 footer. Runs before connecting, so a bad package never
    /// touches the device and the session is not left idle during the (minutes long) check.
    /// </summary>
    internal static void VerifyPackages(FlashOptions options, IFlashProgress progress, CancellationToken ct)
    {
        foreach (var pkg in options.Packages)
        {
            if (!File.Exists(pkg))
                throw new FlashException($"File \"{pkg}\" does not exist.");
        }
        if (options.SkipMd5)
            return;
        foreach (var pkg in options.Packages.Where(p => p.EndsWith(".md5", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                Md5Verifier.VerifyFooter(pkg, progress, ct);
            }
            catch (Exception e) when (e is IOException or InvalidDataException)
            {
                throw new FlashException($"MD5 verification failed for \"{pkg}\": {e.Message}", e);
            }
        }
    }

    internal static (string Name, bool IsLz4) NormalizeBasename(string path)
    {
        var name = path.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        return name.EndsWith(".lz4", StringComparison.OrdinalIgnoreCase) ? (name[..^4], true) : (name, false);
    }

    private List<IndexedEntry> ScanTarPackages()
    {
        var downloadLists = new List<HashSet<string>>();
        var allEntries = new List<List<IndexedEntry>>();

        foreach (var pkg in options.Packages)
        {
            List<TarEntry> entries;
            try
            {
                entries = TarIndex.Read(pkg);
            }
            catch (Exception e) when (e is IOException or InvalidDataException)
            {
                throw new FlashException($"Failed to read archive entries for \"{pkg}\": {e.Message}", e);
            }

            var packageEntries = new List<IndexedEntry>();
            foreach (var entry in entries)
            {
                var (normalized, isLz4) = NormalizeBasename(entry.Name);
                var region = new FileRegion(pkg, entry.DataOffset, entry.Size, entry.Name);

                if (normalized == "download-list.txt")
                {
                    _hasDownloadList = true;
                    var text = System.Text.Encoding.UTF8.GetString(region.ReadAll());
                    downloadLists.Add(text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToHashSet());
                }
                else if (normalized == "super_used_size.txt")
                {
                    var text = System.Text.Encoding.UTF8.GetString(region.ReadAll()).Trim();
                    if (!uint.TryParse(text, out var value))
                        throw new FlashException($"Corrupted archive entry in \"{pkg}\": invalid super_used_size.txt");
                    _superUsedSize = value;
                }
                else
                {
                    packageEntries.Add(new IndexedEntry(entry.Name, normalized, region, isLz4));
                }
            }
            allEntries.Add(packageEntries);
        }

        // If any package contains a manifest it is used as global allowlist
        HashSet<string>? allowlist = null;
        if (downloadLists.Count > 0)
        {
            allowlist = downloadLists[0];
            if (!downloadLists.Skip(1).All(l => l.SetEquals(allowlist)))
                throw new FlashException("Cross-archive consistency check failed! download-list.txt does not match.");
        }

        var resolved = new List<IndexedEntry>();
        IndexedEntry? pitEntry = null;
        foreach (var entry in allEntries.SelectMany(e => e))
        {
            if (entry.NormalizedName.EndsWith(".pit", StringComparison.Ordinal))
                pitEntry = entry;
            else if (allowlist == null || allowlist.Contains(entry.NormalizedName))
                resolved.Add(entry);
            else
                Progress.Log($"Skipping {entry.OriginalName} (not in download-list.txt)");
        }

        if (_pitFileBytes == null && pitEntry != null)
            _pitFileBytes = pitEntry.Region.ReadAll();

        return resolved;
    }

    private PitData DownloadAndParsePit()
    {
        if (options.Erase)
        {
            session.NandErase();
            _alreadyWritten = "USERDATA was erased";
        }

        if (_pitFileBytes != null)
        {
            Progress.Log("Flashing PIT");
            session.SendPit(_pitFileBytes);
            _alreadyWritten = _alreadyWritten == null ? "The PIT was written" : _alreadyWritten + " and the PIT was written";
            Progress.Log("PIT flash successful");
        }

        Progress.Log("Downloading device's PIT file");
        var buffer = session.ReceivePit();
        try
        {
            return PitData.Parse(buffer);
        }
        catch (PitParseException e)
        {
            throw new FlashException($"Failed to unpack device's PIT file: {e.Message}", e);
        }
    }

    private List<FirmwareInfo> BuildPartitionInfos(PitData pit, List<IndexedEntry> resolved)
    {
        var planned = new List<(PitEntry Entry, FileRegion Region, bool IsLz4)>();

        foreach (var entry in resolved)
        {
            var pitEntry = pit.FindByFlashFilename(entry.NormalizedName);
            if (pitEntry == null)
            {
                Progress.Log($"Skipping orphan file \"{entry.OriginalName}\" (no matching partition in PIT)");
                continue;
            }
            planned.Add((pitEntry, entry.Region, entry.IsLz4));
        }

        foreach (var part in options.Partitions)
        {
            if (!File.Exists(part.FilePath))
                throw new FlashException($"File \"{part.FilePath}\" does not exist.");

            var (filename, isLz4) = NormalizeBasename(part.FilePath);
            PitEntry entry;
            if (string.IsNullOrEmpty(part.Partition))
            {
                entry = pit.FindByFlashFilename(filename)
                        ?? throw new FlashException($"File \"{part.FilePath}\" does not match any partition in the specified PIT.");
            }
            else if (uint.TryParse(part.Partition, out var id))
            {
                entry = pit.FindById(id) ?? throw new FlashException($"Partition ID {id} does not exist in the specified PIT.");
            }
            else
            {
                entry = pit.FindByName(part.Partition)
                        ?? throw new FlashException($"File \"{part.Partition}\" does not match any partition in the specified PIT.");
            }
            planned.Add((entry, FileRegion.WholeFile(part.FilePath), isLz4));
        }

        // Deduplicate by partition ID: last writer wins, original order preserved
        var seen = new HashSet<uint>();
        var unique = new List<(PitEntry Entry, FileRegion Region, bool IsLz4)>();
        for (var i = planned.Count - 1; i >= 0; i--)
        {
            if (seen.Add(planned[i].Entry.PartitionId))
                unique.Add(planned[i]);
        }
        unique.Reverse();

        var infos = new List<FirmwareInfo>();
        foreach (var (entry, region, isLz4) in unique)
        {
            Lz4FrameHeader? header = null;
            if (isLz4)
            {
                try
                {
                    using var s = region.OpenRead();
                    var h = new byte[Lz4FrameHeader.HeaderSize];
                    s.ReadExactly(h);
                    header = Lz4FrameHeader.Parse(h);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or EndOfStreamException)
                {
                    throw new FlashException($"Failed to parse LZ4 header for \"{region.DisplayName}\": {e.Message}", e);
                }
            }

            if (!options.SkipSizeCheck)
            {
                var partitionSize = entry.PartitionSize;
                var checkSize = header?.ContentSize ?? region.Length;
                if (partitionSize > 0 && checkSize > partitionSize)
                    throw new FlashException(
                        $"{entry.PartitionName} partition is too small for given file. Use --skip-size-check to flash anyways.");
            }

            infos.Add(new FirmwareInfo { PitEntry = entry, Source = region, Lz4 = header });
        }
        return infos;
    }

    private void FlashPartitions(List<FirmwareInfo> infos, CancellationToken ct)
    {
        session.SetTotalBytes(infos.Sum(i => i.PayloadSize));

        // Protocol v3 bootloaders do not answer this command at all (SM-T505, Android 12 bootloader, 2024) and the
        // session is stuck afterwards, so it is only sent from v4 on.
        if (_superUsedSize is { } superUsed and > 0 && session.BootloaderProtocolVersion >= 4)
        {
            var checkSize = _hasDownloadList || options.Packages.Count == 0 ? superUsed : 0;
            Progress.Log("Checking available super partition size...");
            try
            {
                session.CheckSuperSize(checkSize);
            }
            catch (OdinException e) when (e is not LokeException)
            {
                // No answer at all is not the same as a refusal: do not blame the free space.
                throw new FlashException(
                    $"The device did not answer the super partition size check ({e.Message}). " +
                    (_alreadyWritten == null ? "Nothing has been flashed. " : $"{_alreadyWritten}, no partition contents yet. ") +
                    "Restart the device into download mode and try again.", e);
            }
            catch (LokeException e)
            {
                throw new FlashException(
                    "Dynamic partition pre-flight check failed: insufficient free space in Super partition " +
                    "or metadata corrupted. When flashing HOME_CSC without wipe, the Super partition must " +
                    "have enough space for the target OS image. (Try flashing the CSC binary to perform a clean flash)", e);
            }
        }

        foreach (var info in infos)
        {
            ct.ThrowIfCancellationRequested();
            var name = info.PitEntry.PartitionName;
            var package = info.Source.Path;
            Progress.OnEvent(new FlashEvent(FlashEventKind.PartitionStart, name, info.PayloadSize, package));
            try
            {
                session.SendFirmware(info, ct);
            }
            catch
            {
                Progress.OnEvent(new FlashEvent(FlashEventKind.PartitionFail, name, 0, package));
                throw;
            }
            Progress.OnEvent(new FlashEvent(FlashEventKind.PartitionEnd, name, 0, package));
        }

        session.EndSession();
        switch (options.RebootMode)
        {
            case RebootMode.Normal: session.RebootDevice(); break;
            case RebootMode.Download: session.RebootToDownload(); break;
        }
    }
}
