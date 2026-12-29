using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Nmea.Diagnostics;

/// <summary>Enumerate present candleLight WinUSB interfaces. Discovery never opens a device.
/// A short display token avoids putting USB instance paths or serial numbers in recordings.
/// It isn't proof of physical identity and isn't eligible for automatic reconnect.</summary>
internal static class UcanDevices
{
    // candleLight_fw/src/usbd_gs_can.c, Microsoft OS extended properties, interface zero.
    private static readonly Guid InterfaceId = new("c15b4308-04d3-11e6-b3ea-6057189e6443");
    internal static bool IsLabel(string name) => name.Length == 11 && name.StartsWith("UCAN ", StringComparison.Ordinal)
        && name.AsSpan(5).IndexOfAnyExcept("0123456789ABCDEF") < 0;

    internal static string[] Names() => List(Paths()).Select(x => x.Label).Order(StringComparer.Ordinal).ToArray();

    internal static IEnumerable<(string Label, string Path)> List(IEnumerable<string> paths)
    {
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string key = path.ToUpperInvariant();
            string[] parts = key.Split('#');
            if (parts.Length != 4 || parts[0] != @"\\?\USB" || parts[2].Length == 0 ||
                !Guid.TryParse(parts[3], out Guid guid) || guid != InterfaceId) continue;
            // Do not list the DFU interface on composite boards.
            string usbId = parts[1].EndsWith("&MI_00", StringComparison.Ordinal) ? parts[1][..^6] : parts[1];
            if (usbId is not ("VID_1D50&PID_606F" or "VID_1209&PID_2323" or "VID_1CD2&PID_606F" or
                "VID_16D0&PID_10B8" or "VID_16D0&PID_0F30" or "VID_1209&PID_CA01")) continue;
            byte[] fingerprint = SHA256.HashData(Encoding.UTF8.GetBytes(key));
            yield return ("UCAN " + Convert.ToHexString(fingerprint, 0, 3), path);
        }
    }

    internal static string Resolve(string name, IEnumerable<(string Label, string Path)>? devices = null)
    {
        if (!IsLabel(name)) throw new ArgumentException("Select a detected UCAN adapter.");
        var matches = (devices ?? List(Paths())).Where(x => x.Label == name).Take(2).ToArray();
        return matches.Length switch
        {
            1 => matches[0].Path,
            0 => throw new IOException("UCAN is no longer present. Check candleLight and WinUSB, then refresh adapters."),
            _ => throw new IOException("Ambiguous UCAN selection. Connect one board at a time and refresh adapters.")
        };
    }

    private static IEnumerable<string> Paths()
    {
        Guid guid = InterfaceId;
        const int InsufficientBuffer = 122, NoMoreItems = 259;
        const uint PresentInterfaces = 0x02 | 0x10;
        using var set = SetupDiGetClassDevsW(ref guid, 0, 0, PresentInterfaces);
        if (set.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
        for (uint index = 0; ; ++index)
        {
            var data = new DeviceInterface { Size = Marshal.SizeOf<DeviceInterface>() };
            if (!SetupDiEnumDeviceInterfaces(set, 0, ref guid, index, ref data))
            {
                int error = Marshal.GetLastPInvokeError();
                if (error == NoMoreItems) yield break;
                throw new Win32Exception(error);
            }
            SetupDiGetDeviceInterfaceDetailW(set, ref data, 0, 0, out int size, 0);
            int code = Marshal.GetLastPInvokeError();
            if (code != InsufficientBuffer) throw new Win32Exception(code);
            if (size is < 8 or > 65536) throw new IOException("Invalid UCAN device path length.");
            nint detail = Marshal.AllocHGlobal(size);
            string? path;
            try
            {
                // Unicode cbSize includes native alignment. DevicePath starts immediately after the DWORD.
                Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                if (!SetupDiGetDeviceInterfaceDetailW(set, ref data, detail, size, out _, 0))
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                path = Marshal.PtrToStringUni(detail + 4);
            }
            finally { Marshal.FreeHGlobal(detail); }
            if (path != null) yield return path;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInterface { public int Size; public Guid Guid; public uint Flags; public nuint Reserved; }

    private sealed class DeviceSet : SafeHandleZeroOrMinusOneIsInvalid
    {
        public DeviceSet() : base(true) { }
        protected override bool ReleaseHandle() => SetupDiDestroyDeviceInfoList(handle);
    }

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern DeviceSet SetupDiGetClassDevsW(ref Guid guid, nint enumerator, nint window, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(DeviceSet set, nint dev, ref Guid guid, uint index, ref DeviceInterface data);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(DeviceSet set, ref DeviceInterface data, nint detail, int length, out int required, nint dev);
    [DllImport("setupapi.dll")]
    private static extern bool SetupDiDestroyDeviceInfoList(nint set);
}
