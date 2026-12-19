using SamLoader.Core.Fus;

namespace SamLoader.Tests;

public class FirmwareVersionTests
{
    private static string TestData(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "test-data", name));

    [Theory]
    [InlineData("S931BXXUDDZJB/S931BOXMDDZJB/S931BXXUDDZJB/S931BXXUDDZJB", FirmwareUpdateKind.Feature, 13, 3, 2026, 10, 'B')]
    [InlineData("S931BXXSDDZJ1", FirmwareUpdateKind.Security, 13, 3, 2026, 10, '1')]
    [InlineData("S931U1UES1AYBC", FirmwareUpdateKind.Security, 1, 0, 2025, 2, 'C')]
    [InlineData("S931U1UEU5BYI3", FirmwareUpdateKind.Feature, 5, 1, 2025, 9, '3')]
    public void DecodesBuildString(string version, FirmwareUpdateKind kind, int bit, int major, int year, int month, char build)
    {
        var v = FirmwareVersion.TryParse(version)!;
        Assert.Equal(kind, v.Kind);
        Assert.Equal(bit, v.BootloaderRevision);
        Assert.Equal(major, v.MajorRevision);
        Assert.Equal(year, v.Year);
        Assert.Equal(month, v.Month);
        Assert.Equal(build, v.Build);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("S931BXX?????")]
    public void RejectsGarbage(string version) => Assert.Null(FirmwareVersion.TryParse(version));

    [Theory]
    [InlineData("AP_S931BXXUDDZJB_S931BXXUDDZJB_MQB116275201_REV00_user_low_ship_MULTI_CERT_meta_OS17.tar.md5", 17)]
    [InlineData("AP_G991BXXU5CVF1_CL24139245_QB52813567_REV00_user_low_ship_MULTI_CERT_meta_OS12.tar.md5", 12)]
    [InlineData("BL_S931BXXUDDZJB_S931BXXUDDZJB_MQB116275201_REV00_user_low_ship_MULTI_CERT.tar.md5", null)]
    public void AndroidVersionFromFileName(string name, int? expected) =>
        Assert.Equal(expected, FirmwareVersion.AndroidVersionFromFileName(name));

    [Theory]
    [InlineData("V(Android 15)", 15)]
    [InlineData("Android 16", 16)]
    [InlineData("Z(Android 99)", null)]
    [InlineData(null, null)]
    public void AndroidVersionFromOsName(string? name, int? expected) =>
        Assert.Equal(expected, FirmwareVersion.AndroidVersionFromOsName(name));

    [Fact]
    public void HistoryCarriesAndroidVersionDateAndName()
    {
        var info = FusXml.ParseHistoryXml(TestData("history.xml"))!;
        Assert.Equal("Galaxy S25 (SM-S931U1)", info.DisplayName);
        var first = info.Releases["S931U1UES1AYBC/S931U1OYM1AYBC/S931U1UES1AYBC/S931U1UES1AYBC"];
        Assert.Equal(15, first.AndroidVersion);
        Assert.Equal(new DateTime(2025, 3, 25, 5, 1, 3, DateTimeKind.Utc), first.ReleaseDate);
        Assert.True(info.Releases.ContainsKey(info.Latest));
    }

    [Fact]
    public void VersionXmlCarriesAndroidVersionOfLatest()
    {
        var info = FusXml.ParseVersionXml(TestData("version.xml"))!;
        Assert.Equal(16, info.Releases[info.Latest].AndroidVersion);
    }

    [Theory]
    [InlineData("@#MODEL=SM-T505;VER=8;", 8)]
    [InlineData("@#MODEL=SM-S931B;VER=S931BXXUDDZJB;", 13)]
    [InlineData("@#MODEL=SM-S931B;", null)]
    public void ReadsBootloaderRevisionFromDvif(string response, int? expected)
    {
        Assert.Equal(expected, SamLoader.Core.Odin.DeviceInfo.Parse(response).BootloaderRevision);
    }
}
