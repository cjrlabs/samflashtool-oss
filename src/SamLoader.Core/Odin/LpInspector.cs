using System.Buffers.Binary;
using K4os.Compression.LZ4.Streams;

namespace SamLoader.Core.Odin;

/// <summary>
/// Inspects Android logical partition (liblp) metadata of a <c>super.img</c> (raw or sparse)
/// to derive the used size in sectors for the dynamic partition pre-flight check.
/// </summary>
internal static class LpInspector
{
    private const uint SparseHeaderMagic = 0xed26ff3a;
    private const ushort ChunkRaw = 0xcac1;
    private const ushort ChunkFill = 0xcac2;

    private const uint LpGeometryMagic = 0x616c4467; // "gDal"
    private const uint LpHeaderMagic = 0x414c5030; // "0PLA"
    private const uint LpTargetTypeLinear = 0;

    private const int LpGeometryOffset = 0x1000;
    private const int LpPrimaryHeaderOffset = 0x3000;
    private const int RequiredLogicalSize = 256 * 1024;
    private const int PrefixLimit = 512 * 1024;

    public static uint? InspectSuper(FirmwareInfo info)
    {
        try
        {
            byte[] prefix;
            if (info.Lz4 != null)
            {
                using var s = LZ4Stream.Decode(info.Source.OpenRead());
                prefix = ReadPrefix(s, PrefixLimit);
            }
            else
            {
                using var s = info.Source.OpenRead();
                // A sparse image may need more than the prefix to reconstruct 256 KiB, but
                // the metadata lives at the very beginning; read a generous prefix.
                prefix = ReadPrefix(s, 8 * 1024 * 1024);
            }
            return InspectSuperBytes(prefix);
        }
        catch
        {
            return null;
        }
    }

    private static byte[] ReadPrefix(Stream s, int limit)
    {
        var buffer = new byte[limit];
        var total = 0;
        while (total < limit)
        {
            var n = s.Read(buffer, total, limit - total);
            if (n == 0)
                break;
            total += n;
        }
        return buffer[..total];
    }

    public static uint? InspectSuperBytes(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
            return null;
        var magic = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (magic == SparseHeaderMagic)
        {
            var logical = UnsparsePrefix(data, RequiredLogicalSize);
            return logical == null ? null : ParseLpMetadata(logical);
        }
        return ParseLpMetadata(data);
    }

    private static byte[]? UnsparsePrefix(ReadOnlySpan<byte> data, int targetSize)
    {
        if (data.Length < 28)
            return null;
        int fileHdrSz = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
        int chunkHdrSz = BinaryPrimitives.ReadUInt16LittleEndian(data[10..]);
        var blkSz = (long)BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
        if (blkSz == 0 || chunkHdrSz < 12 || fileHdrSz < 28 || data.Length < fileHdrSz)
            return null;

        var logical = new byte[targetSize];
        long logicalPos = 0;
        long offset = fileHdrSz;

        while (offset + chunkHdrSz <= data.Length && logicalPos < targetSize)
        {
            var o = (int)offset;
            var type = BinaryPrimitives.ReadUInt16LittleEndian(data[o..]);
            var blocks = (long)BinaryPrimitives.ReadUInt32LittleEndian(data[(o + 4)..]);
            var totalSz = (long)BinaryPrimitives.ReadUInt32LittleEndian(data[(o + 8)..]);
            if (totalSz < chunkHdrSz)
                return null;

            var chunkBytes = blocks * blkSz;
            var dataOffset = offset + chunkHdrSz;

            if (type == ChunkRaw)
            {
                var dataSz = totalSz - chunkHdrSz;
                var avail = Math.Min(Math.Max(data.Length - dataOffset, 0), dataSz);
                var toCopy = (int)Math.Min(avail, targetSize - logicalPos);
                data.Slice((int)dataOffset, toCopy).CopyTo(logical.AsSpan((int)logicalPos));
            }
            else if (type == ChunkFill && dataOffset + 4 <= data.Length)
            {
                var fill = data.Slice((int)dataOffset, 4);
                var toFill = (int)Math.Min(chunkBytes, targetSize - logicalPos);
                for (var i = 0; i < toFill; i++)
                    logical[logicalPos + i] = fill[i % 4];
            }
            // DONT_CARE leaves zeroes intact

            logicalPos += chunkBytes;
            offset += totalSz;
        }

        return logical;
    }

    private static uint? ParseLpMetadata(ReadOnlySpan<byte> raw)
    {
        if (raw.Length < LpPrimaryHeaderOffset + 104)
            return null;
        if (BinaryPrimitives.ReadUInt32LittleEndian(raw[LpGeometryOffset..]) != LpGeometryMagic)
            return null;
        if (BinaryPrimitives.ReadUInt32LittleEndian(raw[LpPrimaryHeaderOffset..]) != LpHeaderMagic)
            return null;

        var hdrSize = (long)BinaryPrimitives.ReadUInt32LittleEndian(raw[(LpPrimaryHeaderOffset + 8)..]);
        var tablesStart = LpPrimaryHeaderOffset + hdrSize;

        // Extents table descriptor is at offset 92 from the start of the header
        const int extDesc = LpPrimaryHeaderOffset + 92;
        var extOffset = (long)BinaryPrimitives.ReadUInt32LittleEndian(raw[extDesc..]);
        var extNum = (long)BinaryPrimitives.ReadUInt32LittleEndian(raw[(extDesc + 4)..]);
        var extEntrySize = (long)BinaryPrimitives.ReadUInt32LittleEndian(raw[(extDesc + 8)..]);
        if (extEntrySize < 24)
            return null;

        ulong maxSector = 0;
        var basePos = tablesStart + extOffset;
        for (long e = 0; e < extNum; e++)
        {
            var pos = basePos + e * extEntrySize;
            if (pos + 20 > raw.Length)
                break;
            var p = (int)pos;
            var numSectors = BinaryPrimitives.ReadUInt64LittleEndian(raw[p..]);
            var targetType = BinaryPrimitives.ReadUInt32LittleEndian(raw[(p + 8)..]);
            var targetData = BinaryPrimitives.ReadUInt64LittleEndian(raw[(p + 12)..]);
            if (targetType == LpTargetTypeLinear)
            {
                var end = targetData + numSectors;
                if (end > maxSector)
                    maxSector = end;
            }
        }

        return maxSector is > 0 and <= uint.MaxValue ? (uint)maxSector : null;
    }
}
