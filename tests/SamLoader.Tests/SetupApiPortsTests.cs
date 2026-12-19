using SamLoader.Core.Usb;

namespace SamLoader.Tests;

public class SetupApiPortsTests
{
    [Fact]
    public void EnumeratesPresentComPortsWithoutThrowing()
    {
        var ports = SetupApiPorts.EnumeratePresent();

        Assert.All(ports, p => Assert.StartsWith("COM", p.PortName, StringComparison.OrdinalIgnoreCase));
        // Every port SetupAPI reports must also be known to the serial port subsystem.
        var known = SerialTransport.GetPortNames();
        Assert.All(ports, p => Assert.Contains(p.PortName, known, StringComparer.OrdinalIgnoreCase));
    }
}
