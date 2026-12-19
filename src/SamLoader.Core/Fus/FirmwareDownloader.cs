using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SamLoader.Core.Fus;

/// <summary>
/// Receives firmware download progress and log messages. Implementations must be thread-safe.
/// </summary>
public interface IDownloadProgress
{
    /// <summary>Sets the total length of the download in bytes.</summary>
    void SetLength(long length);

    /// <summary>Sets the current absolute position (e.g. when resuming a partial download).</summary>
    void SetPosition(long position);

    /// <summary>Increments the progress by the given number of bytes (called concurrently).</summary>
    void Increment(long bytes);

    /// <summary>Gets the current absolute byte position.</summary>
    long Position { get; }

    /// <summary>Logs a standard status message.</summary>
    void Log(string message);

    /// <summary>Logs a verbose message (the implementation decides whether it is shown).</summary>
    void LogVerbose(string message);
}

/// <summary>Options controlling firmware download behavior.</summary>
public sealed record DownloadOptions
{
    /// <summary>Number of parallel download connections.</summary>
    public int Threads { get; init; } = 8;

    /// <summary>Overwrite any existing file or partial download from scratch.</summary>
    public bool Force { get; init; }
}

/// <summary>Raised when the server stopped responding completely.</summary>
public sealed class DownloadStalledException(long offset)
    : FusException($"Download stalled at offset {offset}: server stopped responding")
{
    public long Offset { get; } = offset;
}

/// <summary>
/// Multi-connection firmware downloader that decrypts on the fly and supports
/// interruption/resumption through a footer embedded in the <c>.part</c> file.
/// The footer layout is binary compatible with samloader-rs.
/// </summary>
public static class FirmwareDownloader
{
    /// <summary>Size of each independently tracked download block (2 MiB, AES aligned).</summary>
    internal const int BlockSize = 2 * 1024 * 1024;

    private static readonly byte[] FooterMagic = "SAMLOADR"u8.ToArray();
    private const uint FooterVersion = 1;

    /// <summary>16 (MD5) + 4 (footer_len) + 8 (magic).</summary>
    private const int TrailerLength = 28;

    private const int MaxStallRetries = 4;
    private const int MaxDeadStalls = 4;

    internal readonly record struct ByteRange(long Start, long End); // End exclusive

    internal sealed class FooterLayout
    {
        public int NumBlocks { get; }
        public int BitfieldOffset { get; }
        public int BitfieldLength { get; }
        public int FooterLength { get; }

        public FooterLayout(BinaryInform info)
        {
            NumBlocks = (int)((info.Size + BlockSize - 1) / BlockSize);
            BitfieldLength = (NumBlocks + 7) / 8;
            BitfieldOffset = 4 + 8 + 16 + 4 + 4
                             + 2 + Encoding.UTF8.GetByteCount(info.Filename)
                             + 2 + Encoding.UTF8.GetByteCount(info.Version);
            FooterLength = BitfieldOffset + BitfieldLength + TrailerLength;
        }

        public byte[] SerializeInitial(BinaryInform info)
        {
            var output = new byte[FooterLength];
            var span = output.AsSpan();
            var c = 0;
            BinaryPrimitives.WriteUInt32LittleEndian(span[c..], FooterVersion); c += 4;
            BinaryPrimitives.WriteUInt64LittleEndian(span[c..], (ulong)info.Size); c += 8;
            info.Key.CopyTo(span[c..]); c += 16;
            BinaryPrimitives.WriteUInt32LittleEndian(span[c..], BlockSize); c += 4;
            BinaryPrimitives.WriteUInt32LittleEndian(span[c..], (uint)NumBlocks); c += 4;

            var fn = Encoding.UTF8.GetBytes(info.Filename);
            BinaryPrimitives.WriteUInt16LittleEndian(span[c..], (ushort)fn.Length); c += 2;
            fn.CopyTo(span[c..]); c += fn.Length;

            var ver = Encoding.UTF8.GetBytes(info.Version);
            BinaryPrimitives.WriteUInt16LittleEndian(span[c..], (ushort)ver.Length); c += 2;
            ver.CopyTo(span[c..]); c += ver.Length;

            // Bitfield starts zeroed
            c += BitfieldLength;

            // Checksum over header + (zero) bitfield
            MD5.HashData(span[..c]).CopyTo(span[c..]); c += 16;
            BinaryPrimitives.WriteUInt32LittleEndian(span[c..], (uint)FooterLength); c += 4;
            FooterMagic.CopyTo(span[c..]); c += 8;

            if (c != output.Length)
                throw new InvalidOperationException("Footer layout mismatch");
            return output;
        }
    }

    internal sealed record ParsedFooter(byte[] Bitfield, int NumBlocks);

    internal static ParsedFooter? ReadAndValidateFooter(Stream stream, BinaryInform info)
    {
        try
        {
            var fileLen = stream.Length;
            if (fileLen < TrailerLength)
                return null;

            var tail = new byte[12];
            stream.Seek(-12, SeekOrigin.End);
            stream.ReadExactly(tail);
            if (!tail.AsSpan(4).SequenceEqual(FooterMagic))
                return null;

            var footerLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(tail);
            if (footerLen < TrailerLength || footerLen > fileLen)
                return null;
            if (fileLen != info.Size + footerLen)
                return null;

            var footer = new byte[footerLen];
            stream.Seek(-footerLen, SeekOrigin.End);
            stream.ReadExactly(footer);
            var payloadLen = footerLen - TrailerLength;
            var span = footer.AsSpan();

            var c = 0;
            if (BinaryPrimitives.ReadUInt32LittleEndian(span[c..]) != FooterVersion) return null;
            c += 4;
            if ((long)BinaryPrimitives.ReadUInt64LittleEndian(span[c..]) != info.Size) return null;
            c += 8;
            if (!span.Slice(c, 16).SequenceEqual(info.Key)) return null;
            c += 16;
            if (BinaryPrimitives.ReadUInt32LittleEndian(span[c..]) != BlockSize) return null;
            c += 4;
            var numBlocks = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[c..]);
            c += 4;
            if (numBlocks != (int)((info.Size + BlockSize - 1) / BlockSize)) return null;

            var fnLen = BinaryPrimitives.ReadUInt16LittleEndian(span[c..]);
            c += 2;
            if (c + fnLen > payloadLen || Encoding.UTF8.GetString(span.Slice(c, fnLen)) != info.Filename) return null;
            c += fnLen;

            var verLen = BinaryPrimitives.ReadUInt16LittleEndian(span[c..]);
            c += 2;
            if (c + verLen > payloadLen || Encoding.UTF8.GetString(span.Slice(c, verLen)) != info.Version) return null;
            c += verLen;

            var bitfieldOffset = c;
            var bitfieldLen = (numBlocks + 7) / 8;
            if (bitfieldOffset + bitfieldLen != payloadLen)
                return null;

            // Verify checksum assuming the bitfield is all zero
            var check = new byte[bitfieldOffset + bitfieldLen];
            span[..bitfieldOffset].CopyTo(check);
            if (!MD5.HashData(check).AsSpan().SequenceEqual(span.Slice(payloadLen, 16)))
                return null;

            return new ParsedFooter(span.Slice(bitfieldOffset, bitfieldLen).ToArray(), numBlocks);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static bool IsBlockDone(byte[] bitfield, int blk) => (bitfield[blk / 8] & (1 << (blk % 8))) != 0;

    internal static long CalculateCompletedBytes(byte[] bitfield, int numBlocks, long totalSize)
    {
        long total = 0;
        for (var blk = 0; blk < numBlocks; blk++)
        {
            if (IsBlockDone(bitfield, blk))
                total += blk == numBlocks - 1 ? totalSize - (long)blk * BlockSize : BlockSize;
        }
        return total;
    }

    internal static List<ByteRange> ExtractUncompletedRanges(byte[] bitfield, int numBlocks, long totalSize)
    {
        var ranges = new List<ByteRange>();
        int? runStart = null;
        for (var blk = 0; blk < numBlocks; blk++)
        {
            if (!IsBlockDone(bitfield, blk))
            {
                runStart ??= blk;
            }
            else if (runStart is { } s)
            {
                ranges.Add(new ByteRange((long)s * BlockSize, (long)blk * BlockSize));
                runStart = null;
            }
        }
        if (runStart is { } start)
            ranges.Add(new ByteRange((long)start * BlockSize, totalSize));
        return ranges;
    }

    internal static List<ByteRange> PartitionRangesForThreads(List<ByteRange> ranges, int threads)
    {
        var result = new List<ByteRange>();
        if (ranges.Count == 0)
            return result;

        var totalRemaining = ranges.Sum(r => r.End - r.Start);
        var targetChunk = Math.Max(totalRemaining / Math.Max(threads, 1) / BlockSize, 1) * BlockSize;

        foreach (var r in ranges)
        {
            var curr = r.Start;
            while (r.End - curr > targetChunk)
            {
                result.Add(new ByteRange(curr, curr + targetChunk));
                curr += targetChunk;
            }
            if (curr < r.End)
                result.Add(new ByteRange(curr, r.End));
        }
        return result;
    }

    /// <summary>
    /// Tracks completed blocks and persists the bitfield into the <c>.part</c> footer.
    /// </summary>
    private sealed class StateTracker(SafeFileHandle handle, long footerStart, int bitfieldOffset, byte[] bitfield,
        int totalBlocks, long fileSize)
    {
        private readonly object _lock = new();

        public void OnBytesDecrypted(long prevPos, long currPos)
        {
            var startBlk = (int)(prevPos / BlockSize);
            var endBlk = (int)(currPos / BlockSize);
            lock (_lock)
            {
                for (var blk = startBlk; blk <= endBlk && blk < totalBlocks; blk++)
                {
                    var blkEnd = blk == totalBlocks - 1 ? fileSize : (long)(blk + 1) * BlockSize;
                    if (currPos < blkEnd)
                        continue;
                    var idx = blk / 8;
                    var mask = (byte)(1 << (blk % 8));
                    if ((bitfield[idx] & mask) != 0)
                        continue;
                    bitfield[idx] |= mask;
                    RandomAccess.Write(handle, bitfield.AsSpan(idx, 1), footerStart + bitfieldOffset + idx);
                }
            }
        }
    }

    private sealed class Chunk(long start, long endExclusive, bool toEof)
    {
        public long Start { get; } = start;
        public long EndExclusive { get; } = endExclusive;

        /// <summary>When true the HTTP range is open ended (last chunk of the file).</summary>
        public bool ToEof { get; } = toEof;
    }

    private sealed class Pool
    {
        public readonly object Lock = new();
        public readonly Queue<Chunk> Queue = new();
        public int InFlight;
        public int Live;
        public Exception? Error;
    }

    /// <summary>
    /// Downloads the firmware selected in <paramref name="client"/> to <paramref name="path"/>, decrypting it
    /// on the fly. Interrupted downloads (including cancellation) are resumed on the next call.
    /// </summary>
    public static async Task DownloadAsync(FusClient client, string path, DownloadOptions options,
        IDownloadProgress progress, CancellationToken ct = default)
    {
        var info = client.Info;
        if (info.Size <= 0)
            throw new FusException("No firmware selected (binary info missing)");

        var finalPath = Path.GetFullPath(path);
        var parent = Path.GetDirectoryName(finalPath);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);
        var partPath = finalPath + ".part";

        if (options.Force)
        {
            TryDelete(finalPath);
            TryDelete(partPath);
        }
        else if (File.Exists(finalPath))
        {
            var len = new FileInfo(finalPath).Length;
            if (len >= Math.Max(info.Size - 16, 0) && len <= info.Size)
            {
                progress.Log($"File already exists and is complete: {finalPath}");
                return;
            }
        }

        var layout = new FooterLayout(info);
        var totalFileLen = info.Size + layout.FooterLength;

        var hadExistingPart = File.Exists(partPath);
        ParsedFooter? existingFooter = null;
        if (hadExistingPart && !options.Force)
        {
            try
            {
                using var fs = new FileStream(partPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                existingFooter = ReadAndValidateFooter(fs, info);
            }
            catch (IOException) { }
        }

        // A fresh .part file is sized to the full firmware at once; sparse keeps NTFS from zero-filling it.
        if (existingFooter == null)
            SparseFile.TryMarkSparse(partPath);

        using (var handle = File.OpenHandle(partPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read,
                   FileOptions.Asynchronous | FileOptions.RandomAccess))
        {
            List<ByteRange> uncompleted;
            byte[] bitfield;
            const double gib = 1024.0 * 1024.0 * 1024.0;

            if (existingFooter != null)
            {
                bitfield = existingFooter.Bitfield;
                var completed = CalculateCompletedBytes(bitfield, existingFooter.NumBlocks, info.Size);
                progress.Log(
                    $"Resuming download: {completed / gib:F2} GiB / {info.Size / gib:F2} GiB ({completed * 100.0 / info.Size:F1}%) already downloaded");
                progress.SetLength(info.Size);
                progress.SetPosition(completed);
                uncompleted = ExtractUncompletedRanges(bitfield, existingFooter.NumBlocks, info.Size);
            }
            else
            {
                if (hadExistingPart && !options.Force)
                    progress.Log("Existing partial download is incompatible or corrupted, restarting from scratch...");
                RandomAccess.SetLength(handle, 0);
                RandomAccess.SetLength(handle, totalFileLen);
                RandomAccess.Write(handle, layout.SerializeInitial(info), info.Size);
                bitfield = new byte[layout.BitfieldLength];
                progress.SetLength(info.Size);
                progress.SetPosition(0);
                uncompleted = [new ByteRange(0, info.Size)];
            }

            var downloadChunks = PartitionRangesForThreads(uncompleted, options.Threads);
            if (downloadChunks.Count > 0)
            {
                await client.InitDownloadAsync(ct);

                var tracker = new StateTracker(handle, info.Size, layout.BitfieldOffset, bitfield, layout.NumBlocks,
                    info.Size);
                var pool = new Pool();
                foreach (var r in downloadChunks)
                    pool.Queue.Enqueue(new Chunk(r.Start, r.End, r.End == info.Size));

                var workers = Math.Min(pool.Queue.Count, Math.Max(options.Threads, 1));
                pool.Live = workers;
                var tasks = new List<Task>();
                for (var i = 0; i < workers; i++)
                {
                    tasks.Add(Task.Run(() => RunWorkerAsync(pool, client, handle, progress, tracker, ct), CancellationToken.None));
                    try { await Task.Delay(100, ct); }
                    catch (OperationCanceledException) { break; }
                }
                await Task.WhenAll(tasks);

                ct.ThrowIfCancellationRequested();
                if (pool.Error != null)
                    throw pool.Error;
            }

            // All blocks complete: read the last byte to strip PKCS#7 padding
            var last = new byte[1];
            RandomAccess.Read(handle, last, info.Size - 1);
            var padding = last[0] is > 0 and <= 16 ? last[0] : 0;
            RandomAccess.SetLength(handle, info.Size - padding);
        }

        TryDelete(finalPath);
        File.Move(partPath, finalPath);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
    }

    private static async Task RunWorkerAsync(Pool pool, FusClient client, SafeFileHandle handle,
        IDownloadProgress progress, StateTracker tracker, CancellationToken ct)
    {
        long lastProgress = 0;
        var deadStalls = 0;

        while (true)
        {
            Chunk? chunk = null;
            while (chunk == null)
            {
                lock (pool.Lock)
                {
                    if (pool.Error != null || ct.IsCancellationRequested)
                    {
                        pool.Live--;
                        return;
                    }
                    if (pool.Queue.TryDequeue(out var c))
                    {
                        pool.InFlight++;
                        chunk = c;
                        break;
                    }
                    if (pool.InFlight == 0)
                    {
                        pool.Live--;
                        return;
                    }
                }
                try { await Task.Delay(100, ct); }
                catch (OperationCanceledException) { }
            }

            long decrypted;
            bool done;
            try
            {
                (done, decrypted) = await DownloadChunkAsync(client, handle, chunk, progress, tracker, ct);
            }
            catch (Exception e)
            {
                lock (pool.Lock)
                {
                    pool.Error ??= e;
                    pool.InFlight--;
                    pool.Live--;
                }
                return;
            }

            if (done)
            {
                deadStalls = 0;
                lock (pool.Lock)
                    pool.InFlight--;
                continue;
            }

            var stallOffset = chunk.Start + decrypted;
            var remainder = new Chunk(stallOffset, chunk.EndExclusive, chunk.ToEof);
            int remaining;
            lock (pool.Lock)
            {
                pool.InFlight--;
                if (pool.Error != null)
                {
                    pool.Live--;
                    return;
                }
                pool.Queue.Enqueue(remainder);

                if (pool.Live > 1)
                {
                    // Server-side throttling: drop this connection and let others continue.
                    pool.Live--;
                    remaining = pool.Live;
                }
                else
                {
                    remaining = -1;
                }
            }

            if (remaining > 0)
            {
                progress.LogVerbose($"Connection throttled at offset {stallOffset}; reducing to {remaining} connection(s)");
                return;
            }

            var pos = progress.Position;
            if (pos > lastProgress)
            {
                lastProgress = pos;
                deadStalls = 0;
            }
            else if (++deadStalls > MaxDeadStalls)
            {
                lock (pool.Lock)
                {
                    pool.Error ??= new DownloadStalledException(stallOffset);
                    pool.Live--;
                }
                return;
            }
        }
    }

    private static TimeSpan Backoff(int attempt) =>
        TimeSpan.FromSeconds(Math.Min(1L << Math.Min(attempt - 1, 5), 30));

    /// <summary>
    /// Downloads, decrypts and writes one chunk. Returns (true, n) when complete, or (false, n)
    /// when the connection stalled after <c>n</c> decrypted bytes.
    /// </summary>
    private static async Task<(bool Done, long Decrypted)> DownloadChunkAsync(FusClient client, SafeFileHandle handle,
        Chunk chunk, IDownloadProgress progress, StateTracker tracker, CancellationToken ct)
    {
        using var aes = Aes.Create();
        aes.Key = client.Info.Key;

        var chunkLen = chunk.EndExclusive - chunk.Start;
        long decPos = 0;
        var retries = 0;

        const int bufferSize = 1024 * 1024;
        const int flushThreshold = 512 * 1024;
        var buffer = new byte[bufferSize];
        var plain = new byte[bufferSize];

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var reqStart = chunk.Start + decPos;
            long? reqEnd = chunk.ToEof ? null : chunk.EndExclusive - 1;

            HttpResponseMessage resp;
            try
            {
                resp = await client.DownloadFileAsync(reqStart, reqEnd, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                if (++retries > MaxStallRetries)
                    return (false, decPos);
                progress.LogVerbose($"Request error ({e.Message}); retry {retries}/{MaxStallRetries} at offset {reqStart}");
                await Task.Delay(Backoff(retries), ct);
                continue;
            }

            var resumeFrom = decPos;
            Exception? stall = null;
            using (resp)
            {
                Stream stream;
                try
                {
                    stream = await resp.Content.ReadAsStreamAsync(ct);
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    stall = e;
                    stream = Stream.Null;
                }

                var filled = 0;
                await using (stream)
                {
                    while (stall == null && decPos + filled < chunkLen)
                    {
                        var toRead = (int)Math.Min(buffer.Length - filled, chunkLen - decPos - filled);
                        int n;
                        using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            readCts.CancelAfter(FusClient.IoTimeout);
                            try
                            {
                                n = await stream.ReadAsync(buffer.AsMemory(filled, toRead), readCts.Token);
                            }
                            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                            {
                                stall = new TimeoutException("No data received for 30 seconds");
                                break;
                            }
                            catch (Exception e) when (e is IOException or HttpRequestException)
                            {
                                stall = e;
                                break;
                            }
                        }

                        if (n == 0)
                        {
                            stall = new IOException("Connection closed by server before chunk was complete");
                            break;
                        }
                        filled += n;

                        if (filled >= flushThreshold || decPos + filled >= chunkLen)
                            filled = DecryptAndWrite(aes, buffer, plain, filled, handle, chunk.Start, ref decPos,
                                progress, tracker);
                    }

                    // Persist whatever complete AES blocks were received before the error.
                    if (filled >= 16)
                        DecryptAndWrite(aes, buffer, plain, filled, handle, chunk.Start, ref decPos, progress, tracker);
                }
            }

            if (decPos >= chunkLen)
                return (true, decPos);

            ct.ThrowIfCancellationRequested();
            if (decPos > resumeFrom)
                retries = 0;
            if (++retries > MaxStallRetries)
                return (false, decPos);
            progress.LogVerbose(
                $"Download error ({stall?.Message}); retry {retries}/{MaxStallRetries}, resuming at offset {chunk.Start + decPos}");
            await Task.Delay(Backoff(retries), ct);
        }
    }

    /// <summary>
    /// Decrypts all complete AES blocks in <paramref name="buffer"/>, writes them to the file, updates the
    /// tracker and moves the incomplete tail to the front of the buffer. Returns the new fill level.
    /// </summary>
    private static int DecryptAndWrite(Aes aes, byte[] buffer, byte[] plain, int filled, SafeFileHandle handle,
        long chunkStart, ref long decPos, IDownloadProgress progress, StateTracker tracker)
    {
        var whole = filled - filled % 16;
        if (whole == 0)
            return filled;

        aes.DecryptEcb(buffer.AsSpan(0, whole), plain.AsSpan(0, whole), PaddingMode.None);
        var fileOffset = chunkStart + decPos;
        RandomAccess.Write(handle, plain.AsSpan(0, whole), fileOffset);

        var prev = fileOffset;
        decPos += whole;
        progress.Increment(whole);
        tracker.OnBytesDecrypted(prev, chunkStart + decPos);

        var tail = filled - whole;
        if (tail > 0)
            Buffer.BlockCopy(buffer, whole, buffer, 0, tail);
        return tail;
    }
}
