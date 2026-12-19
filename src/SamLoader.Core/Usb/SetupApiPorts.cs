using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace SamLoader.Core.Usb;

/// <summary>A COM port of a device that is currently plugged in.</summary>
internal sealed record PresentPort(string PortName, ushort? VendorId, ushort? ProductId, string? FriendlyName);

/// <summary>
/// Lists the COM ports of present devices through SetupAPI (replaces the WMI query, which does not
/// work with Native AOT). Covers the "Ports" class (download mode) and the "Modem" class (the
/// Samsung modem of a normally booted phone, used for the reboot-to-download AT command).
/// </summary>
internal static unsafe partial class SetupApiPorts
{
    private static readonly Guid PortsClass = new("4d36e978-e325-11ce-bfc1-08002be10318");
    private static readonly Guid ModemClass = new("4d36e96d-e325-11ce-bfc1-08002be10318");

    private const uint DigcfPresent = 0x2;
    private const uint SpdrpHardwareId = 0x1;
    private const uint SpdrpFriendlyName = 0xC;
    private const uint DicsFlagGlobal = 0x1;
    private const uint DiregDev = 0x1;
    private const int KeyRead = 0x20019;
    private const int ErrorNoMoreItems = 259;
    private static readonly nint InvalidHandle = -1;

    public static List<PresentPort> EnumeratePresent()
    {
        var result = new List<PresentPort>();
        foreach (var cls in (ReadOnlySpan<Guid>)[PortsClass, ModemClass])
            Collect(cls, result);
        return result;
    }

    private static void Collect(Guid cls, List<PresentPort> result)
    {
        var set = SetupDiGetClassDevs(cls, 0, 0, DigcfPresent);
        if (set == InvalidHandle)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            var data = new SpDevInfoData { CbSize = (uint)sizeof(SpDevInfoData) };
            for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref data); i++)
            {
                var port = ReadPortName(set, ref data);
                if (port is null || !port.StartsWith("COM", StringComparison.OrdinalIgnoreCase))
                    continue;

                ushort? vid = null, pid = null;
                foreach (var id in ReadStrings(set, ref data, SpdrpHardwareId))
                {
                    var m = VidPidRegex().Match(id);
                    if (m.Success)
                    {
                        vid = Convert.ToUInt16(m.Groups[1].Value, 16);
                        pid = Convert.ToUInt16(m.Groups[2].Value, 16);
                        break;
                    }
                }

                result.Add(new PresentPort(port, vid, pid, ReadStrings(set, ref data, SpdrpFriendlyName).FirstOrDefault()));
            }

            var error = Marshal.GetLastPInvokeError();
            if (error != ErrorNoMoreItems && error != 0)
                throw new Win32Exception(error);
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
    }

    private static string? ReadPortName(nint set, ref SpDevInfoData data)
    {
        var hkey = SetupDiOpenDevRegKey(set, ref data, DicsFlagGlobal, 0, DiregDev, KeyRead);
        if (hkey == InvalidHandle || hkey == 0)
            return null;
        using var handle = new SafeRegistryHandle(hkey, ownsHandle: true);
        using var key = RegistryKey.FromHandle(handle);
        return key.GetValue("PortName") as string;
    }

    /// <summary>Reads a REG_SZ or REG_MULTI_SZ device property as a list of strings.</summary>
    private static List<string> ReadStrings(nint set, ref SpDevInfoData data, uint property)
    {
        Span<byte> buffer = stackalloc byte[2048];
        fixed (byte* p = buffer)
        {
            if (!SetupDiGetDeviceRegistryProperty(set, ref data, property, out _, p, (uint)buffer.Length, out var required))
                return [];
            var text = Encoding.Unicode.GetString(buffer[..(int)Math.Min(required, (uint)buffer.Length)]);
            return text.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList();
        }
    }

    [GeneratedRegex(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex VidPidRegex();

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDevInfoData
    {
        public uint CbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public nuint Reserved;
    }

    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", SetLastError = true)]
    private static partial nint SetupDiGetClassDevs(in Guid classGuid, nint enumerator, nint hwndParent, uint flags);

    [LibraryImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetupDiEnumDeviceInfo(nint deviceInfoSet, uint memberIndex, ref SpDevInfoData deviceInfoData);

    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceRegistryPropertyW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetupDiGetDeviceRegistryProperty(nint deviceInfoSet, ref SpDevInfoData deviceInfoData,
        uint property, out uint propertyRegDataType, byte* propertyBuffer, uint propertyBufferSize, out uint requiredSize);

    [LibraryImport("setupapi.dll", SetLastError = true)]
    private static partial nint SetupDiOpenDevRegKey(nint deviceInfoSet, ref SpDevInfoData deviceInfoData, uint scope,
        uint hwProfile, uint keyType, int samDesired);

    [LibraryImport("setupapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetupDiDestroyDeviceInfoList(nint deviceInfoSet);
}
