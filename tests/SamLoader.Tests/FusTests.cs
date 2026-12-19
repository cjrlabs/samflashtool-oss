using System.Security.Cryptography;
using System.Text;
using SamLoader.Core.Fus;

namespace SamLoader.Tests;

public class FusTests
{
    private static string TestData(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "test-data", name));

    [Fact]
    public void ParseVersionXml()
    {
        var info = FusXml.ParseVersionXml(TestData("version.xml"))!;
        Assert.Equal("S931U1UESACZE1/S931U1OYMACZE1/S931U1UESACZE1/S931U1UESACZE1", info.Latest);
        Assert.Equal(15, info.Previous.Count);
        Assert.Equal("S931U1UES8BZBB/S931U1OYM8BZBB/S931U1UES8BZBB/S931U1UES8BZBB", info.Previous[0]);
        Assert.Equal("S931U1UEU1AYB3/S931U1OYM1AYB3/S931U1UEU1AYB3/S931U1UEU1AYB3", info.Previous[13]);
        Assert.Equal("S931U1UEU1AYA1/S931U1OYM1AYA1/S931U1UEU1AYA1/S931U1UEU1AYA1", info.Previous[14]);
        Assert.Empty(info.Beta);
    }

    [Fact]
    public void ParseHistoryXml()
    {
        var info = FusXml.ParseHistoryXml(TestData("history.xml"))!;
        Assert.Equal("S931U1UEUACZF1/S931U1OYMACZF1/S931U1UEUACZF1/S931U1UEUACZF1", info.Latest);
        Assert.Equal(18, info.Previous.Count);
        Assert.Equal("S931U1UEU1AYA1/S931U1OYM1AYA1/S931U1UEU1AYA1/S931U1UEU1AYA1", info.Previous[17]);
        Assert.Equal("S931U1UEU1AYB3/S931U1OYM1AYB3/S931U1UEU1AYB3/S931U1UEU1AYB3", info.Previous[16]);
        Assert.Equal("S931U1UEU9CZDP/S931U1OYM9CZDP/S931U1UEU9CZDP/S931U1UEU9CZDP", info.Previous[1]);
        Assert.Equal(11, info.Beta.Count);
        Assert.Equal("S931U1UEU7ZYL8/S931U1OYM7ZYL8/S931U1UEU7CYL8/S931U1UEU7ZYL8", info.Beta[10]);
        Assert.Equal("S931U1UES9BZBH/S931U1OYM9BZBH/S931U1UES9BZBH/S931U1UES9BZBHZ", info.Beta[0]);
    }

    [Fact]
    public void ParseBinaryInformEnc2()
    {
        const string xml = """
            <FUSMsg>
            <FUSBody>
                <Results><Status>S00</Status></Results>
                <Put>
                    <BINARY_NAME><Data>GT-I9305_XSP_10_20140109111610_rk8g0x6leq_fac.zip.enc2</Data></BINARY_NAME>
                    <BINARY_BYTE_SIZE><Data>1029656336</Data></BINARY_BYTE_SIZE>
                    <BINARY_LOCAL_CODE><Data>XSP</Data></BINARY_LOCAL_CODE>
                    <BINARY_MODEL_NAME><Data>GT-I9305</Data></BINARY_MODEL_NAME>
                    <BINARY_SW_VERSION><Data>I9305XXUEML8/I9305QLBEML4/I9305XXUEMK1/I9305XXUEML8</Data></BINARY_SW_VERSION>
                    <DEVICE_MODEL_TYPE><Data>9</Data></DEVICE_MODEL_TYPE>
                    <MODEL_PATH><Data>/neofus/9/</Data></MODEL_PATH>
                    <LOGIC_VALUE_FACTORY><Data></Data></LOGIC_VALUE_FACTORY>
                    <LOGIC_VALUE_HOME><Data></Data></LOGIC_VALUE_HOME>
                </Put>
            </FUSBody>
            </FUSMsg>
            """;
        var info = BinaryInform.Parse(xml)!;
        Assert.Equal("GT-I9305_XSP_10_20140109111610_rk8g0x6leq_fac.zip.enc2", info.Filename);
        Assert.Equal("GT-I9305_XSP_10_20140109111610_rk8g0x6leq_fac.zip", info.DecryptedFilename);
        Assert.Equal(1029656336, info.Size);
        Assert.Equal("XSP", info.Region);
        Assert.Equal("9", info.ModelType);
        Assert.Equal("/neofus/9/", info.Path);
        Assert.Equal(MD5.HashData("XSP:GT-I9305:I9305XXUEML8/I9305QLBEML4/I9305XXUEMK1/I9305XXUEML8"u8.ToArray()), info.Key);
    }

    [Fact]
    public void ParseBinaryInformEnc4()
    {
        const string xml = """
            <FUSMsg>
            <FUSBody>
                <Results><Status>S00</Status></Results>
                <Put>
                    <BINARY_NAME><Data>SM-S931U1_1_20240101000000_abcdefghij_fac.zip.enc4</Data></BINARY_NAME>
                    <BINARY_BYTE_SIZE><Data>5000000000</Data></BINARY_BYTE_SIZE>
                    <BINARY_LOCAL_CODE><Data>XAA</Data></BINARY_LOCAL_CODE>
                    <BINARY_MODEL_NAME><Data>SM-S931U1</Data></BINARY_MODEL_NAME>
                    <BINARY_SW_VERSION><Data>S931U1UEU1AWF1/S931U1OYM1AWF1/S931U1UEU1AWF1/S931U1UEU1AWF1</Data></BINARY_SW_VERSION>
                    <DEVICE_MODEL_TYPE><Data>9</Data></DEVICE_MODEL_TYPE>
                    <MODEL_PATH><Data>/neofus/9/</Data></MODEL_PATH>
                    <LOGIC_VALUE_FACTORY><Data>1234567890abcdef</Data></LOGIC_VALUE_FACTORY>
                </Put>
            </FUSBody>
            </FUSMsg>
            """;
        var info = BinaryInform.Parse(xml)!;
        Assert.Equal(5000000000, info.Size);
        Assert.Equal("XAA", info.Region);
        var expected = FusXml.GetLogicCheck("S931U1UEU1AWF1/S931U1OYM1AWF1/S931U1UEU1AWF1/S931U1UEU1AWF1", "1234567890abcdef");
        Assert.Equal(MD5.HashData(Encoding.UTF8.GetBytes(expected)), info.Key);
    }

    [Fact]
    public void BinaryInformRejectsErrorStatus()
    {
        const string xml = "<FUSMsg><FUSBody><Results><Status>408</Status></Results></FUSBody></FUSMsg>";
        Assert.Null(BinaryInform.Parse(xml));
    }

    [Fact]
    public void DecryptNonceIsDeterministicHex()
    {
        var a = FusAuth.DecryptNonce("abcdefghijklmnop");
        Assert.Equal(32, a.Length);
        Assert.Equal(a, FusAuth.DecryptNonce("abcdefghijklmnopqrstuvwxyz"));
    }

    [Fact]
    public void NormalizeVersion()
    {
        Assert.Equal("A/B/C/A", FusXml.NormalizeVersion("A/B/C"));
        Assert.Equal("A/B/A/D", FusXml.NormalizeVersion("A/B//D"));
    }
}
