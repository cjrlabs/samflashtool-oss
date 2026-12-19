using SamLoader.Core.Fus;
using static SamLoader.Core.Fus.FirmwareDownloader;

namespace SamLoader.Tests;

public class DownloaderTests
{
    private static BinaryInform Info(long size) => new()
    {
        Version = "S931U1UES1AXB2/S931U1OYM1AXB2/S931U1UES1AXB2/S931U1UES1AXB2",
        Filename = "SM-S931U1_1_20240215120000_abcdefghij_fac.zip.enc4",
        Path = "T1/SM-S931U1/XAA/",
        Size = size,
        Key = Enumerable.Repeat((byte)0x42, 16).ToArray(),
        ModelType = "SM-S931U1",
        Region = "XAA",
    };

    [Fact]
    public void FooterRoundTrip()
    {
        var info = Info(BlockSize * 5L + 100);
        var layout = new FooterLayout(info);
        Assert.Equal(6, layout.NumBlocks);

        using var ms = new MemoryStream();
        ms.SetLength(info.Size);
        ms.Position = info.Size;
        var footer = layout.SerializeInitial(info);
        ms.Write(footer);

        var parsed = ReadAndValidateFooter(ms, info);
        Assert.NotNull(parsed);
        Assert.Equal(6, parsed!.NumBlocks);
        Assert.All(parsed.Bitfield, b => Assert.Equal(0, b));

        // Setting bitfield bits must not invalidate the checksum
        ms.Position = info.Size + layout.BitfieldOffset;
        ms.WriteByte(0b0000_0101);
        parsed = ReadAndValidateFooter(ms, info);
        Assert.NotNull(parsed);
        Assert.Equal(2L * BlockSize, CalculateCompletedBytes(parsed!.Bitfield, parsed.NumBlocks, info.Size));

        var ranges = ExtractUncompletedRanges(parsed.Bitfield, parsed.NumBlocks, info.Size);
        Assert.Equal([new ByteRange(BlockSize, 2L * BlockSize), new ByteRange(3L * BlockSize, info.Size)], ranges);
    }

    [Fact]
    public void FooterRejectsDifferentFirmware()
    {
        var info = Info(BlockSize * 3L);
        using var ms = new MemoryStream();
        ms.SetLength(info.Size);
        ms.Position = info.Size;
        ms.Write(new FooterLayout(info).SerializeInitial(info));

        var other = new BinaryInform
        {
            Version = info.Version, Filename = info.Filename, Path = info.Path, Size = info.Size,
            Key = Enumerable.Repeat((byte)0x43, 16).ToArray(), ModelType = info.ModelType, Region = info.Region,
        };
        Assert.Null(ReadAndValidateFooter(ms, other));
    }

    [Fact]
    public void PartitionRanges()
    {
        var ranges = PartitionRangesForThreads([new ByteRange(0, 10L * BlockSize + 5)], 4);
        // target chunk = floor(10.x / 4) = 2 blocks
        Assert.Equal(6, ranges.Count);
        Assert.Equal(new ByteRange(0, 2L * BlockSize), ranges[0]);
        Assert.Equal(new ByteRange(10L * BlockSize, 10L * BlockSize + 5), ranges[^1]);
        Assert.Equal(10L * BlockSize + 5, ranges.Sum(r => r.End - r.Start));
    }
}
