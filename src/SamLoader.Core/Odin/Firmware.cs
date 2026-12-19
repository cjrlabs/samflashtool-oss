using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using K4os.Compression.LZ4.Streams;
using SamLoader.Core.Pit;

namespace SamLoader.Core.Odin;

/// <summary>A read-only window into a region of a file (e.g. a TAR entry), read without extracting it.</summary>
public sealed class FileRegion(string path, long offset, long length, string displayName)
{
    public string Path { get; } = path;
    public long Offset { get; } = offset;
    public long Length { get; } = length;
    public string DisplayName { get; } = displayName;

    public static FileRegion WholeFile(string path) => new(path, 0, new FileInfo(path).Length, path);

    public Stream OpenRead() => new SubReadStream(
        new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan),
        Offset, Length);

    /// <summary>Reads <paramref name="buffer"/>.Length bytes starting at the region-relative position.</summary>
    public void ReadAt(Stream opened, long position, Span<byte> buffer)
    {
        opened.Position = position;
        opened.ReadExactly(buffer);
    }

    public byte[] ReadAll()
    {
        using var s = OpenRead();
        var data = new byte[Length];
        s.ReadExactly(data);
        return data;
    }
}

/// <summary>A seekable read-only stream exposing a sub range of an inner stream.</summary>
internal sealed class SubReadStream(Stream inner, long offset, long length) : Stream
{
    private long _position;

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => length;

    public override long Position
    {
        get => _position;
        set => _position = Math.Clamp(value, 0, length);
    }

    public override int Read(byte[] buffer, int offsetInBuffer, int count) =>
        Read(buffer.AsSpan(offsetInBuffer, count));

    public override int Read(Span<byte> buffer)
    {
        var remaining = length - _position;
        if (remaining <= 0)
            return 0;
        if (buffer.Length > remaining)
            buffer = buffer[..(int)remaining];
        inner.Position = offset + _position;
        var n = inner.Read(buffer);
        _position += n;
        return n;
    }

    public override long Seek(long o, SeekOrigin origin)
    {
        Position = origin switch
        {
            SeekOrigin.Begin => o,
            SeekOrigin.Current => _position + o,
            _ => length + o,
        };
        return _position;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int o, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            inner.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>Metadata parsed from an LZ4 frame header.</summary>
public sealed class Lz4FrameHeader
{
    public const int HeaderSize = 15;

    /// <summary>Total size of the decompressed content in bytes.</summary>
    public long ContentSize { get; private init; }

    /// <summary>Maximum block size in bytes.</summary>
    public long BlockMaxSize { get; private init; }

    public static Lz4FrameHeader Parse(ReadOnlySpan<byte> h)
    {
        if (h.Length < HeaderSize)
            throw new InvalidDataException("LZ4 header too short");
        var magic = BinaryPrimitives.ReadUInt32LittleEndian(h);
        if (magic != 0x184D2204)
            throw new InvalidDataException($"Not a valid LZ4 frame. Magic: 0x{magic:X8}");

        var flg = h[4];
        var version = (flg >> 6) & 0x03;
        if (version != 1)
            throw new InvalidDataException($"Unsupported LZ4 version: {version}");
        var blockIndependence = ((flg >> 5) & 1) == 1;
        var blockChecksum = ((flg >> 4) & 1) == 1;
        var contentSizeFlag = ((flg >> 3) & 1) == 1;
        var dictId = (flg & 1) == 1;

        if (!contentSizeFlag) throw new InvalidDataException("LZ4 content size must be enabled");
        if (blockChecksum) throw new InvalidDataException("LZ4 block checksum must be disabled");
        if (!blockIndependence) throw new InvalidDataException("LZ4 block independence must be enabled");
        if (dictId) throw new InvalidDataException("LZ4 dictionary ID must be disabled");

        var code = (h[5] >> 4) & 0x07;
        long blockMax = code switch
        {
            4 => 64 * 1024,
            5 => 256 * 1024,
            6 => 1024 * 1024,
            7 => 4 * 1024 * 1024,
            _ => throw new InvalidDataException($"Invalid block max size code: {code}"),
        };

        return new Lz4FrameHeader
        {
            ContentSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(h[6..]),
            BlockMaxSize = blockMax,
        };
    }
}

/// <summary>A firmware payload mapped to a PIT partition.</summary>
public sealed class FirmwareInfo
{
    public required PitEntry PitEntry { get; init; }
    public required FileRegion Source { get; init; }

    /// <summary>LZ4 frame header if the payload is LZ4 compressed.</summary>
    public Lz4FrameHeader? Lz4 { get; init; }

    /// <summary>Size of the data that ends up on the partition.</summary>
    public long PayloadSize => Lz4?.ContentSize ?? Source.Length;

    /// <summary>Iterates raw (uncompressed) slices of at most <paramref name="maxSlice"/> bytes.</summary>
    internal IEnumerable<ReadOnlyMemory<byte>> RawSlices(int maxSlice)
    {
        using var s = Source.OpenRead();
        var size = (int)Math.Min(maxSlice, Math.Max(Source.Length, 1));
        // Two alternating buffers: callers may look one slice ahead.
        byte[][] buffers = [new byte[size], new byte[size]];
        var current = 0;
        long pos = 0;
        while (pos < Source.Length)
        {
            var buffer = buffers[current ^= 1];
            var n = (int)Math.Min(buffer.Length, Source.Length - pos);
            s.Position = pos;
            s.ReadExactly(buffer.AsSpan(0, n));
            pos += n;
            yield return buffer.AsMemory(0, n);
        }
    }

    /// <summary>Iterates decompressed slices of an LZ4 payload (for devices without LZ4 support).</summary>
    internal IEnumerable<ReadOnlyMemory<byte>> DecompressedSlices(int maxSlice)
    {
        using var s = LZ4Stream.Decode(Source.OpenRead());
        byte[][] buffers = [new byte[maxSlice], new byte[maxSlice]];
        var current = 0;
        while (true)
        {
            var buffer = buffers[current ^= 1];
            var total = 0;
            while (total < maxSlice)
            {
                var n = s.Read(buffer, total, maxSlice - total);
                if (n == 0)
                    break;
                total += n;
            }
            if (total == 0)
                yield break;
            yield return buffer.AsMemory(0, total);
            if (total < maxSlice)
                yield break;
        }
    }

    /// <summary>
    /// Iterates slices of whole compressed LZ4 blocks (1 MiB block size), returning the
    /// decompressed size together with the compressed bytes (including block headers).
    /// </summary>
    internal IEnumerable<(int DecompressedSize, ReadOnlyMemory<byte> Data)> Lz4Slices(int maxSlice)
    {
        var maxBlocks = maxSlice / (1024 * 1024);
        var remainingDecompressed = Lz4!.ContentSize;
        using var s = Source.OpenRead();
        long bytesRead = Lz4FrameHeader.HeaderSize;
        var finished = false;
        var header = new byte[4];
        byte[][] buffers = [[], []];
        var current = 0;

        while (!finished)
        {
            var start = bytesRead;
            var end = start;
            var blocks = 0;
            while (blocks < maxBlocks)
            {
                if (bytesRead + 4 > Source.Length)
                {
                    finished = true;
                    break;
                }
                s.Position = bytesRead;
                s.ReadExactly(header);
                var blockSize = BinaryPrimitives.ReadUInt32LittleEndian(header);
                if (blockSize == 0)
                {
                    bytesRead += 4; // EndMark
                    finished = true;
                    break;
                }
                var dataSize = blockSize & 0x7FFF_FFFF;
                if (bytesRead + 4 + dataSize > Source.Length)
                {
                    finished = true;
                    break;
                }
                bytesRead += 4 + dataSize;
                end = bytesRead;
                blocks++;
            }

            if (start == end)
                yield break;

            var len = (int)(end - start);
            current ^= 1;
            if (buffers[current].Length < len)
                buffers[current] = new byte[len];
            var buffer = buffers[current];
            s.Position = start;
            s.ReadExactly(buffer.AsSpan(0, len));

            var decompressed = (int)Math.Min(remainingDecompressed, (long)blocks * 1024 * 1024);
            remainingDecompressed -= decompressed;
            yield return (decompressed, buffer.AsMemory(0, len));
        }
    }
}

/// <summary>MD5 footer verification for <c>.tar.md5</c> packages.</summary>
public static class Md5Verifier
{
    /// <summary>
    /// Verifies the plain-text MD5 checksum appended to a <c>.tar.md5</c> file.
    /// Throws <see cref="InvalidDataException"/> on mismatch.
    /// </summary>
    public static void VerifyFooter(string path, IFlashProgress? progress = null, CancellationToken ct = default)
    {
        progress ??= NullFlashProgress.Instance;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20,
            FileOptions.SequentialScan);
        var fileSize = fs.Length;
        if (fileSize < 34)
            throw new InvalidDataException("File is too small to contain a valid MD5 footer");

        // The TAR payload ends with zero blocks, so the last NUL byte marks the boundary
        // between the TAR data and the appended MD5 text.
        var seekPos = Math.Max(fileSize - 512, 0);
        var last = new byte[fileSize - seekPos];
        fs.Position = seekPos;
        fs.ReadExactly(last);

        var nul = Array.LastIndexOf(last, (byte)0);
        if (nul < 0)
            throw new InvalidDataException("Could not find a valid null separator for the MD5 footer");

        var footerText = Encoding.UTF8.GetString(last, nul + 1, last.Length - nul - 1);
        var lines = footerText.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        // Rust's str::lines() ignores a single trailing empty line
        if (lines.Count > 0 && lines[^1].Length == 0)
            lines.RemoveAt(lines.Count - 1);
        var footerLine = lines.Count > 0 ? lines[^1] : "";
        if (footerLine.Length < 32)
            throw new InvalidDataException("Could not find a valid MD5 checksum at the end of the file");

        byte[] expected;
        try { expected = Convert.FromHexString(footerLine[..32]); }
        catch (FormatException e) { throw new InvalidDataException("Invalid MD5 checksum in footer", e); }

        var payloadSize = fileSize - Encoding.UTF8.GetByteCount(footerLine) - 1;
        var name = System.IO.Path.GetFileName(path);
        progress.OnEvent(new FlashEvent(FlashEventKind.Md5Start, name, payloadSize, path));
        try
        {
            fs.Position = 0;
            using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            var buffer = new byte[1 << 20];
            var remaining = payloadSize;
            while (remaining > 0)
            {
                ct.ThrowIfCancellationRequested();
                var n = (int)Math.Min(remaining, buffer.Length);
                fs.ReadExactly(buffer.AsSpan(0, n));
                md5.AppendData(buffer, 0, n);
                progress.Increment(n);
                remaining -= n;
            }

            if (!md5.GetHashAndReset().AsSpan().SequenceEqual(expected))
                throw new InvalidDataException("MD5 verification failed! File is corrupted or modified.");
        }
        catch
        {
            progress.OnEvent(new FlashEvent(FlashEventKind.Md5Fail, name, 0, path));
            throw;
        }
        progress.OnEvent(new FlashEvent(FlashEventKind.Md5End, name, 0, path));
    }
}
