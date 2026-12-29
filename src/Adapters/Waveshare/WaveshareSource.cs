using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Nmea.Diagnostics;

/// <summary>Passive CAN receiver. The only possible writes are the adapter's configuration packets.</summary>
public sealed class WaveshareSource : IFrameSource, IConfigurableSource, IVerifiedReconnect
{
    private readonly Func<ISerialConnection> _factory;
    private readonly Action _settle;
    private readonly Func<string, string?> _identify;
    private ISerialConnection? _connection;
    public string? DeviceIdentity { get; private set; }

    public WaveshareSource() : this(() => new Win32SerialConnection(), () => Thread.Sleep(100), PresentPorts.Find) { }

    internal WaveshareSource(Func<ISerialConnection> factory, Action settle, Func<string, string?> identify)
    {
        _factory = factory;
        _settle = settle;
        _identify = identify;
    }

    internal static bool IsPortName(string port) => port.Length is >= 4 and <= 8 &&
        port.StartsWith("COM", StringComparison.OrdinalIgnoreCase) && port[3] != '0' &&
        port.AsSpan(3).IndexOfAnyExceptInRange('0', '9') < 0;

    public static string[] GetPortNames()
    {
        using var ports = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
        if (ports is null) return [];
        return ports.GetValueNames().Select(name => ports.GetValue(name)).OfType<string>()
            .Where(IsPortName).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(port => port.Length).ThenBy(port => port, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private string? Identify(string port, string? expected)
    {
        try
        {
            string? found = _identify(port);
            if (expected != null && !string.Equals(expected, found, StringComparison.OrdinalIgnoreCase))
                throw new AdapterIdentityException();
            return found;
        }
        catch (Exception ex) when (expected == null &&
            ex is UnauthorizedAccessException or IOException or Win32Exception or System.Security.SecurityException)
        {
            // Explicit manual selection remains possible when identity cannot be verified.
            return null;
        }
    }

    public void Open(AdapterContext context) => OpenCore(context, null);

    public void OpenVerified(AdapterContext context, string expectedIdentity)
    {
        if (string.IsNullOrWhiteSpace(expectedIdentity) || context.Mode != CanMode.Silent)
            throw new AdapterIdentityException();
        OpenCore(context, expectedIdentity);
    }

    private CanBus? _bus;
    internal bool Seeed { get; init; }
    public string AdapterDetails => Seeed ? "Seeed Studio · variable frames" : "Waveshare USB-CAN-A";

    private void OpenCore(AdapterContext context, string? expected)
    {
        if (_connection != null) throw new InvalidOperationException("The adapter is already open.");
        if (Seeed && context.Port.StartsWith("Seeed ",StringComparison.Ordinal)) context=context with { Port=context.Port[6..] };
        if (context.Port.StartsWith("Wave ",StringComparison.Ordinal)) context=context with { Port=context.Port[5..] };
        if (!IsPortName(context.Port)) throw new ArgumentException("Select a valid COM port.");
        if (context.Baud is not (2000000 or 1228800 or 115200 or 38400 or 19200 or 9600))
            throw new ArgumentException("Unsupported adapter baud rate.");
        context.Can?.Validate();
        _bus = context.Can?.Bus;
        if (_bus?.DataKbps != null) throw new ArgumentException("This serial adapter uses classic CAN.");
        if (expected != null) Identify(context.Port, expected);
        var connection = _factory();
        try
        {
            connection.Open(context.Port);
            string? identity = Identify(context.Port, expected);
            connection.SetSerialOptions(context.Baud);
            connection.Purge();
            _settle();
            connection.Purge();
            DeviceIdentity = identity;
            _connection = connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private ISerialConnection Port => _connection ?? throw new InvalidOperationException("The adapter is closed.");
    public ReceiveStatus Query() => Port.Query();

    public int Read(byte[] buffer, int count)
    {
        if ((uint)count > buffer.Length) throw new ArgumentOutOfRangeException(nameof(count));
        return Port.Read(buffer, count);
    }

    public static byte[] Configuration(CanMode mode, CanBus? bus = null)
    {
        if (mode is not (CanMode.Silent or CanMode.Normal)) throw new ArgumentOutOfRangeException(nameof(mode));
        byte[] packet = new byte[20];
        packet[0] = 0xAA;
        packet[1] = 0x55;
        packet[2] = 0x12; // Variable-length protocol
        if (bus != null && mode != CanMode.Silent)
            throw new InvalidOperationException("CAN profiles require silent mode.");
        packet[3] = (bus?.Kbps ?? 250) switch
        {
            125 => 7, 250 => 5, 500 => 3, 1000 => 1,
            _ => throw new ArgumentException("Unsupported CAN bitrate.")
        };
        packet[4] = bus?.Extended == false ? (byte)1 : (byte)2;
        packet[13] = mode == CanMode.Silent ? (byte)1 : (byte)0;
        for (int i = 2; i < 19; ++i) packet[19] = unchecked((byte)(packet[19] + packet[i]));
        return packet;
    }

    public void Configure(CanMode mode)
    {
        byte[] packet = Configuration(mode, _bus);
        if (Seeed)
        {
            packet[13] = mode == CanMode.Silent ? (byte)2 : (byte)0;
            packet[14] = 1;
            packet[19] = 0;
            for (int i = 2; i < 19; ++i) packet[19] = unchecked((byte)(packet[19] + packet[i]));
        }
        int written = Port.WriteConfiguration(packet);
        if (written != packet.Length)
            throw new IOException($"Incomplete adapter configuration ({written}/{packet.Length} bytes). Mode unverified.");
    }

    public void Close()
    {
        var connection = _connection;
        _connection = null;
        DeviceIdentity = null;
        connection?.Dispose();
    }

    public void Dispose() => Close();
}

internal interface ISerialConnection : IDisposable
{
    void Open(string port);
    void SetSerialOptions(int baud);
    void Purge();
    ReceiveStatus Query();
    int Read(byte[] buffer, int count);
    int WriteConfiguration(byte[] packet);
}

// Only the explicitly opened output path obtains this writer. Capture keeps ISerialConnection.
internal interface ICanSerialOutput : ISerialConnection, ISerialOutputQueue
{
    int WriteFrame(byte[] frame);
}

internal interface IRs485Port : IDisposable
{
    void Open(string port);
    void ConfigureRs485(int baud, string format);
    ReceiveStatus Query();
    int Read(byte[] buffer, int count);
    int Write(byte[] request);
}

internal sealed partial class Win32SerialConnection : ICanSerialOutput, IRs485Port
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Dcb
    {
        public uint Size, BaudRate, Flags;
        public ushort Reserved, XonLimit, XoffLimit;
        public byte ByteSize, Parity, StopBits;
        public sbyte Xon, Xoff, Error, Eof, Event;
        public ushort Reserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Timeouts
    {
        public uint Interval, ReadMultiplier, ReadConstant, WriteMultiplier, WriteConstant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ComStat
    {
        public uint Flags, Incoming, Outgoing;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string fileName, uint access, uint share,
        IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetCommState(SafeFileHandle file, ref Dcb dcb);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetCommState(SafeFileHandle file, ref Dcb dcb);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetCommTimeouts(SafeFileHandle file, ref Timeouts timeouts);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PurgeComm(SafeFileHandle file, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ClearCommError(SafeFileHandle file, out uint errors, out ComStat status);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(SafeFileHandle file, [Out] byte[] data, uint length, out uint read, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(SafeFileHandle file, byte[] data, uint length, out uint written, IntPtr overlapped);

    private SafeFileHandle? _handle;
    private SafeFileHandle Handle => _handle ?? throw new ObjectDisposedException(nameof(Win32SerialConnection));

    private static Win32Exception LastError(string operation)
    {
        int code = Marshal.GetLastPInvokeError();
        return new Win32Exception(code, $"{operation} failed ({code}): {new Win32Exception(code).Message}");
    }

    public void Open(string port)
    {
        _handle = CreateFile(@"\\.\" + port, 0xC0000000, 0, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (_handle.IsInvalid) throw LastError($"Open {port}");
    }

    public void SetSerialOptions(int baud) => Configure(baud, 0x1011, 8, 0, 0); // Original DTR and RTS behavior.

    public void ConfigureRs485(int baud, string format)
    {
        // Auto-direction adapters. Binary, no flow control or host-driven RTS/DTR.
        byte parity = format[1] switch { 'N' => 0, 'O' => 1, 'E' => 2, _ => throw new ArgumentException("Invalid parity.") };
        Configure(baud, parity == 0 ? 1u : 3u, (byte)(format[0] - '0'), parity, (byte)(format[2] == '2' ? 2 : 0));
    }

    int IRs485Port.Write(byte[] request) => WriteConfiguration(request);

    private void Configure(int baud, uint flags, byte bits, byte parity, byte stopBits)
    {
        var dcb = new Dcb { Size = (uint)Marshal.SizeOf<Dcb>() };
        if (!GetCommState(Handle, ref dcb)) throw LastError("GetCommState");
        dcb.BaudRate = (uint)baud;
        dcb.Flags = flags;
        dcb.ByteSize = bits;
        dcb.Parity = parity;
        dcb.StopBits = stopBits;
        if (!SetCommState(Handle, ref dcb)) throw LastError("SetCommState");
        var timeouts = new Timeouts { Interval = 1, ReadConstant = 1, WriteConstant = 500 };
        if (!SetCommTimeouts(Handle, ref timeouts)) throw LastError("SetCommTimeouts");
    }

    public void Purge()
    {
        if (!PurgeComm(Handle, 0xF)) throw LastError("PurgeComm");
    }

    public ReceiveStatus Query()
    {
        if (!ClearCommError(Handle, out uint errors, out var status))
            return new(0, SerialErrors.None, Marshal.GetLastPInvokeError());
        return new(checked((int)status.Incoming), (SerialErrors)errors);
    }

    public int Read(byte[] buffer, int count)
    {
        if (!ReadFile(Handle, buffer, (uint)count, out uint read, IntPtr.Zero)) throw LastError("ReadFile");
        return (int)read;
    }

    int ICanSerialOutput.WriteFrame(byte[] frame) => WriteConfiguration(frame);

    public int WriteConfiguration(byte[] packet)
    {
        if (!WriteFile(Handle, packet, (uint)packet.Length, out uint written, IntPtr.Zero))
            throw LastError("WriteFile");
        return (int)written;
    }

    public void Dispose()
    {
        _handle?.Dispose();
        _handle = null;
    }
}
