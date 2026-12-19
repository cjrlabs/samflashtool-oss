using System.Net;
using System.Net.Sockets;
using System.Text;
using SamLoader.Core.Adb;

namespace SamLoader.Tests;

public class AdbTests
{
    private const string SamsungGetprop = """
        [gsm.version.baseband]: [S931BXXUDDZJB,S931BXXUDDZJB]
        [ril.official_cscver]: [S931BOXMDDZJB]
        [ro.boot.bootloader]: [S931BXXUDDZJB]
        [ro.build.PDA]: [S931BXXUDDZJB]
        [ro.build.version.release]: [17]
        [ro.build.version.security_patch]: [2026-10-01]
        [ro.csc.sales_code]: [dbt]
        [ro.product.manufacturer]: [samsung]
        [ro.product.model]: [SM-S931B]
        [ro.serialno]: [R5CX12345AB]
        [ro.weird.multi]: [a]: [b]

        """;

    [Fact]
    public void ParsesDeviceList()
    {
        var list = AdbDevice.ParseList(
            "R5CX12345AB            device usb:1-4 product:pa1xeea model:SM_S931B device:pa1x transport_id:3\n" +
            "R5CY99999ZZ            unauthorized usb:1-5 transport_id:4\n" +
            "0123456789ABCDEF       no permissions (user in plugdev group); see [http://developer.android.com/tools/device.html] usb:1-6\n");

        Assert.Equal(3, list.Count);
        Assert.True(list[0].IsReady);
        Assert.Equal("SM-S931B", list[0].Model);
        Assert.Equal("pa1xeea", list[0].Product);
        Assert.True(list[1].IsUnauthorized);
        Assert.Null(list[1].Model);
        Assert.Equal("no permissions", list[2].State);
    }

    [Fact]
    public void ReadsSamsungProperties()
    {
        var info = AndroidDeviceInfo.FromGetprop("R5CX12345AB", SamsungGetprop.ReplaceLineEndings("\r\n"));

        Assert.True(info.IsSamsung);
        Assert.Equal("SM-S931B", info.Model);
        Assert.Equal("DBT", info.SalesCode);
        Assert.Equal("S931BXXUDDZJB", info.Pda);
        Assert.Equal("S931BOXMDDZJB", info.CscVersion);
        Assert.Equal("S931BXXUDDZJB", info.Baseband);
        Assert.Equal("17", info.AndroidVersion);
        Assert.Equal("2026-10-01", info.SecurityPatch);
        Assert.Equal(13, info.BootloaderRevision);
        Assert.Equal("S931BXXUDDZJB/S931BOXMDDZJB/S931BXXUDDZJB/S931BXXUDDZJB", info.FullVersion);
        Assert.False(info.IsCustomRom);
    }

    [Theory]
    [InlineData("[ro.lineage.build.version]: [22.1]\n[ro.build.PDA]: []\n", "LineageOS 22.1")]
    [InlineData("[ro.modversion]: [crDroid 11.2]\n", "crDroid 11.2")]
    [InlineData("", null)]
    public void DetectsCustomRom(string extra, string? name)
    {
        var info = AndroidDeviceInfo.FromGetprop("X", "[ro.product.manufacturer]: [samsung]\n[ro.product.model]: [SM-T505]\n" + extra);

        Assert.True(info.IsCustomRom); // samsung without ro.build.PDA is never stock
        Assert.Equal(name, info.CustomRomName);
    }

    [Fact]
    public async Task TalksToAdbServer()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var requests = new List<string>();

        var server = Task.Run(async () =>
        {
            for (var i = 0; i < 3; i++)
            {
                using var socket = await listener.AcceptTcpClientAsync();
                var stream = socket.GetStream();
                while (true)
                {
                    var request = await ReadRequest(stream);
                    if (request == null)
                        break;
                    requests.Add(request);
                    if (request == "host:devices-l")
                    {
                        await Write(stream, "OKAY");
                        var body = "R5CX12345AB device model:SM_S931B\n";
                        await Write(stream, body.Length.ToString("X4") + body);
                        break;
                    }
                    if (request.StartsWith("host:transport:", StringComparison.Ordinal))
                    {
                        await Write(stream, "OKAY");
                        continue;
                    }
                    if (request.StartsWith("shell:", StringComparison.Ordinal))
                    {
                        await Write(stream, "OKAY" + "[ro.product.model]: [SM-S931B]\n");
                        break;
                    }
                    if (request == "reboot:download")
                    {
                        await Write(stream, "FAIL" + "000Bnot allowed");
                        break;
                    }
                }
            }
        });

        var client = new AdbClient("127.0.0.1", port);
        var devices = await client.ListDevicesAsync();
        var props = await client.ShellAsync("R5CX12345AB", "getprop");
        var error = await Assert.ThrowsAsync<AdbException>(() => client.RebootAsync("R5CX12345AB", "download"));
        await server;

        Assert.Equal("SM-S931B", Assert.Single(devices).Model);
        Assert.Contains("SM-S931B", props);
        Assert.Equal("not allowed", error.Message);
        Assert.Equal(["host:devices-l", "host:transport:R5CX12345AB", "shell:getprop", "host:transport:R5CX12345AB", "reboot:download"], requests);
    }

    private static async Task<string?> ReadRequest(NetworkStream stream)
    {
        var header = new byte[4];
        if (await stream.ReadAtLeastAsync(header, 4, throwOnEndOfStream: false) < 4)
            return null;
        var body = new byte[Convert.ToInt32(Encoding.ASCII.GetString(header), 16)];
        await stream.ReadExactlyAsync(body);
        return Encoding.UTF8.GetString(body);
    }

    private static Task Write(NetworkStream stream, string text) => stream.WriteAsync(Encoding.UTF8.GetBytes(text)).AsTask();
}
