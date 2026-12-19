using System.Buffers.Binary;
using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text;
using K4os.Compression.LZ4.Streams;
using SamLoader.Core.Odin;
using SamLoader.Core.Pit;
using SamLoader.Core.Usb;

namespace SamLoader.Tests;

public class OdinTests
{
    public OdinTests()
    {
        OdinSession.SessionSettleDelayMs = 0;
    }

    private static string TestDataPath(string name) => Path.Combine(AppContext.BaseDirectory, "test-data", name);

    [Theory]
    [InlineData("Q7MQ_EUR_OPENX.pit")]
    [InlineData("M3_EUR_OPEN_4G.pit")]
    public void PitRepack(string file)
    {
        var original = File.ReadAllBytes(TestDataPath(file));
        var pit = PitData.Parse(original);
        var repacked = pit.Pack();
        var count = BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(4));
        Assert.Equal(28 + (int)count * 132, repacked.Length);
        Assert.Equal(original[..repacked.Length], repacked);
        Assert.Contains("--- PIT Header ---", pit.ToString());
    }

    [Fact]
    public void LokeErrorMapping()
    {
        Assert.Contains("write-protected", LokeException.Describe(-2));
        Assert.Contains("write-protected", LokeException.Describe(-20));
        Assert.Contains("Auth", LokeException.Describe(-5));
        Assert.Contains("PIT and GPT", LokeException.Describe(3));
        Assert.Contains("0x80000000", LokeException.Describe(int.MinValue));
        Assert.Contains("general failure", LokeException.Describe(0));
        Assert.Contains("error status 999", LokeException.Describe(999));
    }

    private static PitEntry Entry(BinaryType type, DeviceType dev, uint id) =>
        new() { BinaryType = type, DeviceType = dev, PartitionId = id };

    [Fact]
    public void SliceCommitLayoutSelection()
    {
        var modem = Entry(BinaryType.CommunicationProcessor, DeviceType.Ufs, 80);
        var ap = Entry(BinaryType.ApplicationProcessor, DeviceType.Mmc, 20);

        var modern = Command.CommitSlice(0x1E00000, modem, true, false, 3).Pack();
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(modern.AsSpan(8)));
        Assert.Equal(80u, BinaryPrimitives.ReadUInt32LittleEndian(modern.AsSpan(24)));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(modern.AsSpan(28)));

        var legacy = Command.CommitSlice(0x100000, modem, true, false, 2).Pack();
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(legacy.AsSpan(8)));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(legacy.AsSpan(24)));
        Assert.Equal(80u, BinaryPrimitives.ReadUInt32LittleEndian(legacy.AsSpan(32)));

        var legacyAp = Command.CommitSlice(0x100000, ap, false, false, 1).Pack();
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(legacyAp.AsSpan(8)));
        Assert.Equal(20u, BinaryPrimitives.ReadUInt32LittleEndian(legacyAp.AsSpan(24)));
    }

    [Theory]
    [InlineData(0u, 0u)]
    [InlineData(1u, 0x20000u)]
    [InlineData(50_000u, 0x20000u)]
    [InlineData(0x20000u, 0x20000u)]
    [InlineData(0x20001u, 0x40000u)]
    [InlineData(31_457_280u, 31_457_280u)]
    public void SliceAnnouncementAlignment(uint raw, uint expected)
    {
        var packed = Command.StartSlice(raw).Pack();
        Assert.Equal(1024, packed.Length);
        Assert.Equal(0x66u, BinaryPrimitives.ReadUInt32LittleEndian(packed));
        Assert.Equal(expected, BinaryPrimitives.ReadUInt32LittleEndian(packed.AsSpan(8)));
    }

    [Fact]
    public void ResponseParse()
    {
        var ok = Response.Parse([0x64, 0, 0, 0, 0x00, 0x80, 0x02, 0x00]);
        Assert.Equal(0x64u, ok.ResponseType);
        Assert.Equal(0x00028000u, ok.Value);
        Assert.False(ok.IsFail);

        var fail = Response.Parse([0xff, 0xff, 0xff, 0xff, 0xfb, 0xff, 0xff, 0xff]);
        Assert.True(fail.IsFail);
        Assert.Equal(-5, fail.SignedValue);
    }

    [Fact]
    public void DeviceInfoParse()
    {
        var info = DeviceInfo.Parse("junk@#MODEL=SM-F968B;UN=ABC;CAPA=512;SALES=TUR;VER=F968BXXS7BZH3;TMU_TEMP=35;EMPTY=;");
        Assert.Equal("SM-F968B", info.Model);
        Assert.Equal("ABC", info.SerialNumber);
        Assert.Equal(512, info.StorageCapacityGb);
        Assert.Equal("TUR", info.SalesCode);
        Assert.Equal(35, info.Temperature);
        Assert.Equal("", info.RawProperties["EMPTY"]);
        Assert.Equal("{\"modelName\":\"SM-F968B\",\"serialNumber\":\"ABC\"}", info.ToJson());
        Assert.Throws<OdinException>(() => DeviceInfo.Parse("nothing here"));
    }

    [Fact]
    public void Lz4HeaderParse()
    {
        var data = new byte[3 * 1024 * 1024 + 123];
        new Random(1).NextBytes(data.AsSpan(0, 1000));
        var lz4 = Lz4Encode(data);
        var header = Lz4FrameHeader.Parse(lz4);
        Assert.Equal(data.Length, header.ContentSize);
        Assert.Equal(1024 * 1024, header.BlockMaxSize);
    }

    /// <summary>Writes a Samsung-style LZ4 frame: independent 1 MiB blocks with content size.</summary>
    internal static byte[] Lz4Encode(byte[] data)
    {
        using var ms = new MemoryStream();
        var descriptor = new byte[10];
        descriptor[0] = 0x68; // version 01, block independence, content size
        descriptor[1] = 0x60; // 1 MiB max block size
        BinaryPrimitives.WriteUInt64LittleEndian(descriptor.AsSpan(2), (ulong)data.Length);
        ms.Write(BitConverter.GetBytes(0x184D2204u));
        ms.Write(descriptor);
        ms.WriteByte((byte)((K4os.Hash.xxHash.XXH32.DigestOf(descriptor, 0, 10) >> 8) & 0xFF));

        const int block = 1024 * 1024;
        var target = new byte[K4os.Compression.LZ4.LZ4Codec.MaximumOutputSize(block)];
        for (var off = 0; off < data.Length; off += block)
        {
            var len = Math.Min(block, data.Length - off);
            var n = K4os.Compression.LZ4.LZ4Codec.Encode(data, off, len, target, 0, target.Length);
            if (n <= 0 || n >= len)
            {
                ms.Write(BitConverter.GetBytes((uint)len | 0x8000_0000));
                ms.Write(data, off, len);
            }
            else
            {
                ms.Write(BitConverter.GetBytes((uint)n));
                ms.Write(target, 0, n);
            }
        }
        ms.Write(BitConverter.GetBytes(0u));
        return ms.ToArray();
    }

    [Fact]
    public void Lz4DecodeRoundTrip()
    {
        var data = new byte[2 * 1024 * 1024 + 99];
        new Random(7).NextBytes(data.AsSpan(0, 5000));
        using var dec = LZ4Stream.Decode(new MemoryStream(Lz4Encode(data)));
        using var outMs = new MemoryStream();
        dec.CopyTo(outMs);
        Assert.Equal(data, outMs.ToArray());
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("samloader-test").FullName;
        public void Dispose() => Directory.Delete(Path, true);
    }

    private static string CreateTarMd5(string dir, string name, params (string Name, byte[] Data)[] files)
    {
        var tarPath = System.IO.Path.Combine(dir, name);
        using (var fs = File.Create(tarPath))
        using (var writer = new TarWriter(fs, TarEntryFormat.Gnu, leaveOpen: true))
        {
            foreach (var (n, d) in files)
            {
                var entry = new GnuTarEntry(TarEntryType.RegularFile, n) { DataStream = new MemoryStream(d) };
                writer.WriteEntry(entry);
            }
        }

        var md5 = Convert.ToHexStringLower(MD5.HashData(File.ReadAllBytes(tarPath)));
        File.AppendAllText(tarPath, $"{md5}  {System.IO.Path.GetFileNameWithoutExtension(name)}\n");
        return tarPath;
    }

    [Fact]
    public void TarIndexFindsEntries()
    {
        using var tmp = new TempDir();
        var longName = "meta-data/" + new string('x', 120) + ".img";
        var tar = CreateTarMd5(tmp.Path, "AP.tar.md5", ("boot.img", new byte[1000]), (longName, new byte[10]));
        var entries = TarIndex.Read(tar);
        Assert.Equal(2, entries.Count);
        Assert.Equal("boot.img", entries[0].Name);
        Assert.Equal(1000, entries[0].Size);
        Assert.Equal(longName, entries[1].Name);
        Assert.Equal(0, entries[0].DataOffset % 512);
    }

    [Fact]
    public void Md5VerifyDetectsCorruption()
    {
        using var tmp = new TempDir();
        var tar = CreateTarMd5(tmp.Path, "BL.tar.md5", ("sboot.bin", Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray()));
        Md5Verifier.VerifyFooter(tar);

        var bytes = File.ReadAllBytes(tar);
        bytes[600] ^= 0xFF;
        File.WriteAllBytes(tar, bytes);
        Assert.Throws<InvalidDataException>(() => Md5Verifier.VerifyFooter(tar));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FlashPackagesWithMockDevice(bool lz4Supported)
    {
        using var tmp = new TempDir();
        var boot = new byte[2 * 1024 * 1024 + 17];
        new Random(42).NextBytes(boot);
        var recovery = new byte[3 * 1024 * 1024 + 5];
        var modem = new byte[100_000];

        var ap = CreateTarMd5(tmp.Path, "AP.tar.md5",
            ("boot.img.lz4", Lz4Encode(boot)),
            ("recovery.img", recovery),
            ("unknown.bin", new byte[10]));
        var cp = CreateTarMd5(tmp.Path, "CP.tar.md5", ("modem.bin", modem));

        var mock = new MockTransport(protocolVersion: 4, lz4: lz4Supported);
        DeviceManager.SharedMock = mock;
        var log = new List<string>();
        var progress = new TestProgress(log);

        OdinOperations.Flash(new DeviceConnectionOptions { Backend = UsbBackend.Mock },
            new FlashOptions { Packages = [ap, cp], RebootMode = RebootMode.Normal, SalesCode = "XAA" }, progress);

        Assert.Equal([10u, 11u, 40u], mock.FlashedPartitions);
        Assert.Equal("XAA", mock.SalesCode);
        Assert.True(mock.RebootRequested);
        Assert.Contains(log, l => l.Contains("Skipping orphan file \"unknown.bin\""));
        Assert.Equal(2, progress.Md5Ok);
        Assert.Equal(["BOOT", "RECOVERY", "RADIO"], progress.Flashed);
        DeviceManager.SharedMock = null;
    }

    [Fact]
    public void FlashSingleFileByPartitionNameAndSizeCheck()
    {
        using var tmp = new TempDir();
        var img = System.IO.Path.Combine(tmp.Path, "custom.img");
        File.WriteAllBytes(img, new byte[4096 * 2048 + 1]); // BOOTLOADER has 2048 UFS blocks -> too small

        var mock = new MockTransport();
        DeviceManager.SharedMock = mock;
        var conn = new DeviceConnectionOptions { Backend = UsbBackend.Mock };

        var ex = Assert.Throws<FlashException>(() => OdinOperations.Flash(conn,
            new FlashOptions { Partitions = [new PartitionFile("BOOTLOADER", img)] }, new TestProgress([])));
        Assert.Contains("too small", ex.Message);

        mock = new MockTransport();
        DeviceManager.SharedMock = mock;
        OdinOperations.Flash(conn,
            new FlashOptions { Partitions = [new PartitionFile("1", img)], SkipSizeCheck = true, RebootMode = RebootMode.None },
            new TestProgress([]));
        Assert.Equal([1u], mock.FlashedPartitions);
        Assert.False(mock.RebootRequested);
        DeviceManager.SharedMock = null;
    }

    [Fact]
    public void DumpPitFromMock()
    {
        var mock = new MockTransport();
        DeviceManager.SharedMock = mock;
        var pit = OdinOperations.ReadPit(new DeviceConnectionOptions { Backend = UsbBackend.Mock }, RebootMode.None,
            new TestProgress([]));
        Assert.Equal(7, pit.Entries.Count);
        Assert.Equal("SUPER", pit.FindById(20)!.PartitionName);
        DeviceManager.SharedMock = null;
    }

    [Theory]
    [InlineData(3u, false)]
    [InlineData(4u, true)]
    public void SuperSizeCheckOnlyFromProtocolV4(uint protocolVersion, bool expectCheck)
    {
        using var tmp = new TempDir();
        var ap = CreateTarMd5(tmp.Path, "AP.tar.md5",
            ("super.img", new byte[8192]),
            ("super_used_size.txt", "1234"u8.ToArray()));

        var mock = new MockTransport(protocolVersion: protocolVersion, lz4: false);
        DeviceManager.SharedMock = mock;
        OdinOperations.Flash(new DeviceConnectionOptions { Backend = UsbBackend.Mock },
            new FlashOptions { Packages = [ap], RebootMode = RebootMode.None }, new TestProgress([]));

        Assert.Equal(expectCheck, mock.SuperSizeChecked != null);
        Assert.Equal([20u], mock.FlashedPartitions);
        DeviceManager.SharedMock = null;
    }

    [Fact]
    public void SessionWithoutRebootIsResumedWithoutHandshake()
    {
        var mock = new MockTransport();
        DeviceManager.SharedMock = mock;
        var progress = new TestProgress([]);

        // DVIF works before the first session.
        Assert.Equal("SM-MOCK1", DeviceManager.QueryDeviceInfo(UsbBackend.Mock, null, progress).Model);

        var state = new DeviceProtocolState();
        var conn = new DeviceConnectionOptions { Backend = UsbBackend.Mock, State = state };
        OdinOperations.ReadPit(conn, RebootMode.None, progress);
        Assert.True(state.HandshakeDone);

        // The device stays in command mode: no DVIF, and the handshake is refused.
        Assert.Throws<OdinException>(() => DeviceManager.QueryDeviceInfo(UsbBackend.Mock, null, progress));

        // Without the remembered state (app restarted) the refused handshake is recognized and the session begins.
        Assert.Equal(7, OdinOperations.ReadPit(new DeviceConnectionOptions { Backend = UsbBackend.Mock }, RebootMode.None,
            progress).Entries.Count);

        // Resumed without a handshake, then rebooted: the next operation needs the handshake again.
        mock.Reset();
        Assert.Equal(7, OdinOperations.ReadPit(conn, RebootMode.Normal, progress).Entries.Count);
        Assert.False(state.HandshakeDone);
        Assert.Equal(7, OdinOperations.ReadPit(conn, RebootMode.None, progress).Entries.Count);
        DeviceManager.SharedMock = null;
    }

    private sealed class TestProgress(List<string> log) : IFlashProgress
    {
        public int Md5Ok;
        public List<string> Flashed { get; } = [];

        public void Log(string message) => log.Add(message);

        public void OnEvent(FlashEvent e)
        {
            if (e.Kind == FlashEventKind.Md5End) Md5Ok++;
            if (e.Kind == FlashEventKind.PartitionEnd) Flashed.Add(e.Name);
        }
    }
}
