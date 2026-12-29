using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Nmea.Diagnostics;

/// <summary>Choose from present COM interfaces only. The persistent Enum\USB tree can
/// still contain the former owner of a reassigned port. Never use it as identity evidence.</summary>
internal static class PresentPorts
{
    internal readonly record struct Device(string Port, string InstanceId, bool UniqueId);

    internal static string? Find(string port) => Resolve(port, Enumerate());

    // A missing port may reappear later. Ambiguity or an unverified identity requires
    // manual selection, even if a different device previously had the same COM number.
    internal static string? Resolve(string port, IEnumerable<Device> devices)
    {
        Device? match = null;
        foreach (var device in devices)
        {
            if (!string.Equals(port, device.Port, StringComparison.OrdinalIgnoreCase)) continue;
            if (match != null) return null;
            match = device;
        }
        if (match is not Device candidate) throw new IOException($"{port} is not present.");
        if (!candidate.UniqueId || string.IsNullOrWhiteSpace(candidate.InstanceId)) return null;
        string[] fields = candidate.InstanceId.Split('\\');
        if (fields.Length != 3 || !fields[0].Equals("USB", StringComparison.OrdinalIgnoreCase) ||
            !fields[1].StartsWith("VID_", StringComparison.OrdinalIgnoreCase) ||
            !fields[1].Contains("&PID_", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(fields[2]) || fields[2].Contains('&')) return null;
        return candidate.InstanceId;
    }

    private static IEnumerable<Device> Enumerate()
    {
        const uint Present = 0x02, DeviceInterface = 0x10, Capabilities = 0x0F, UniqueId = 0x10;
        const uint GlobalScope = 1, DeviceKey = 1, QueryValue = 1, RegDword = 4;
        const int NoMoreItems = 259;
        Guid comPort = new("86E0D1E0-8089-11D0-9CE4-08003E301F73"); // GUID_DEVINTERFACE_COMPORT
        using var set = SetupDiGetClassDevsW(ref comPort, IntPtr.Zero, IntPtr.Zero, Present | DeviceInterface);
        if (set.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());

        for (uint index = 0; ; ++index)
        {
            var device = new DeviceInfo { Size = (uint)Marshal.SizeOf<DeviceInfo>() };
            if (!SetupDiEnumDeviceInfo(set, index, ref device))
            {
                int code = Marshal.GetLastPInvokeError();
                if (code == NoMoreItems) yield break;
                throw new Win32Exception(code);
            }

            using var handle = SetupDiOpenDevRegKey(set, ref device, GlobalScope, 0, DeviceKey, QueryValue);
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
            using var key = RegistryKey.FromHandle(handle);
            if (key.GetValue("PortName") is not string port || string.IsNullOrWhiteSpace(port)) continue;
            var id = new StringBuilder(512);
            bool identified = SetupDiGetDeviceInstanceIdW(set, ref device, id, (uint)id.Capacity, out _);
            bool unique = SetupDiGetDeviceRegistryPropertyW(set, ref device, Capabilities, out uint type,
                out uint flags, sizeof(uint), out uint size) && type == RegDword &&
                size == sizeof(uint) && (flags & UniqueId) != 0;
            yield return new(port, identified ? id.ToString() : "", unique);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfo
    {
        public uint Size;
        public Guid ClassGuid;
        public uint DevInst;
        public UIntPtr Reserved;
    }

    private sealed class DeviceSet : SafeHandleMinusOneIsInvalid
    {
        public DeviceSet() : base(true) { }
        protected override bool ReleaseHandle() => SetupDiDestroyDeviceInfoList(handle);
    }

    [DllImport("setupapi.dll", SetLastError = true, ExactSpelling = true)]
    private static extern DeviceSet SetupDiGetClassDevsW(ref Guid classGuid, IntPtr enumerator, IntPtr owner, uint flags);
    [DllImport("setupapi.dll", SetLastError = true, ExactSpelling = true)]
    private static extern bool SetupDiEnumDeviceInfo(DeviceSet set, uint index, ref DeviceInfo info);
    [DllImport("setupapi.dll", SetLastError = true, ExactSpelling = true)]
    private static extern SafeRegistryHandle SetupDiOpenDevRegKey(DeviceSet set, ref DeviceInfo info,
        uint scope, uint profile, uint keyType, uint access);
    [DllImport("setupapi.dll", SetLastError = true, ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceInstanceIdW(DeviceSet set, ref DeviceInfo info,
        StringBuilder id, uint capacity, out uint required);
    [DllImport("setupapi.dll", SetLastError = true, ExactSpelling = true)]
    private static extern bool SetupDiGetDeviceRegistryPropertyW(DeviceSet set, ref DeviceInfo info,
        uint property, out uint type, out uint data, uint capacity, out uint required);
    [DllImport("setupapi.dll", ExactSpelling = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
}
