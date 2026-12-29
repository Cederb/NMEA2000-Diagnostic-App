using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;

namespace Nmea.Diagnostics;

/// <summary>Classic CAN on channel 0 of candleLight / gs_usb. The monitor has no CAN send method.</summary>
internal sealed class GsUsbSource : IPacketSource
{
    private const byte HostFormat = 0, BitTiming = 1, Mode = 2, TimingLimits = 4, DeviceConfig = 5;
    private const uint ListenOnly = 1;
    private readonly Func<string, IUcanConnection> connect;
    private readonly byte[] packet = new byte[64];
    private IUcanConnection? connection;
    private int buffered;
    private bool silentOnly, running;
    private uint features;
    public string? AdapterDetails { get; private set; }
    private byte[] timing = [];

    internal GsUsbSource() : this(name => new WinUsbCan(name)) { }
    internal GsUsbSource(Func<string, IUcanConnection> connect) => this.connect = connect;
    private IUcanConnection Usb => connection ?? throw new InvalidOperationException("UCAN is closed.");

    public void Open(AdapterContext context)=>OpenCore(context,context.Can?.Bus.Kbps??250);
    internal void OpenOutputController(string name,int nominalKbps)=>OpenCore(new(name,0,CanMode.Normal),nominalKbps);

    private void OpenCore(AdapterContext context,int nominalKbps)
    {
        if (connection != null) throw new InvalidOperationException("UCAN already open.");
        if (!UcanDevices.IsLabel(context.Port)) throw new ArgumentException("Select a detected UCAN adapter.");
        context.Can?.Validate();
        if (context.Can?.Bus.DataKbps != null) throw new ArgumentException("This gs_usb driver uses classic CAN.");
        silentOnly = context.Can != null;
        if (context.Mode is not (CanMode.Silent or CanMode.Normal) || silentOnly && context.Mode != CanMode.Silent)
            throw new ArgumentException("Invalid UCAN mode. CAN profiles require silent mode.");
        connection = connect(context.Port);
        try
        {
            Transfer(false, HostFormat, Words(0xbeef));
            var config = Transfer(true, DeviceConfig, new byte[12]);
            if (config[3] != 0) throw new IOException("UCAN requires a single-channel candleLight board.");
            var limits = Transfer(true, TimingLimits, new byte[40]);
            features = BinaryPrimitives.ReadUInt32LittleEndian(limits);
            uint software = BinaryPrimitives.ReadUInt32LittleEndian(config.AsSpan(4));
            uint hardware = BinaryPrimitives.ReadUInt32LittleEndian(config.AsSpan(8));
            uint clock = BinaryPrimitives.ReadUInt32LittleEndian(limits.AsSpan(4));
            AdapterDetails = $"{Usb.Product} · gs_usb · FW {software} · HW {hardware} · {clock / 1000000.0:g} MHz · " +
                $"Listen-only {((features & ListenOnly)!=0?"yes":"no")} · FD hardware {((features & 256)!=0?"yes":"unreported")}";
            timing = ComputeTiming(limits, nominalKbps);
        }
        catch { Close(); throw; }
    }

    private byte[] Transfer(bool input, byte request, byte[] bytes)
    {
        if (Usb.Control(input, request, bytes) != bytes.Length)
            throw new IOException($"Incomplete UCAN configuration response for request {request}.");
        return bytes;
    }

    public void Configure(CanMode mode)=>ConfigureCore(mode,default);
    internal void ConfigureOutput(CancellationToken cancel)=>ConfigureCore(CanMode.Normal,cancel);
    private void ConfigureCore(CanMode mode,CancellationToken cancel)
    {
        if (mode is not (CanMode.Silent or CanMode.Normal) || silentOnly && mode != CanMode.Silent)
            throw new ArgumentException("Invalid UCAN mode. CAN profiles require silent mode.");
        if (mode == CanMode.Silent && (features & ListenOnly) == 0)
            throw new IOException("UCAN firmware does not advertise listen-only support. Silent capture refused.");
        buffered = 0;
        Transfer(false, Mode, Words(0, 0)); // Reset before changing bit timing.
        running = false;
        cancel.ThrowIfCancellationRequested();
        Transfer(false, BitTiming, timing);
        cancel.ThrowIfCancellationRequested();
        running = true; // Even a failed or short START may have reached the device. Reset on release.
        Transfer(false, Mode, Words(1, mode == CanMode.Silent ? ListenOnly : 0));
    }

    private static byte[] Words(params uint[] words)
    {
        byte[] bytes = new byte[words.Length * 4];
        for (int i = 0; i < words.Length; ++i)
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), words[i]);
        return bytes;
    }

    // Use the advertised CAN clock and controller limits. Require an exact nominal rate,
    // prefer the closest sample point, then the largest number of time quanta per bit.
    internal static byte[] ComputeTiming(byte[] limits, int kbps)
    {
        if (limits.Length != 40 || !CanBus.Rates.Contains(kbps)) throw new ArgumentException("Invalid UCAN timing parameters.");
        uint Word(int index) => BinaryPrimitives.ReadUInt32LittleEndian(limits.AsSpan(4 * index));
        uint clock = Word(1), min1 = Word(2), max1 = Word(3), min2 = Word(4), max2 = Word(5);
        uint minBrp = Word(7), maxBrp = Word(8), step = Word(9);
        if (clock == 0 || min1 == 0 || min1 > max1 || max1 > 256 || min2 == 0 || min2 > max2 ||
            max2 > 128 || Word(6) == 0 || minBrp == 0 || minBrp > maxBrp || step == 0)
            throw new IOException("UCAN reported invalid controller timing limits.");
        double target = kbps == 1000 ? 0.75 : 0.875, best = double.MaxValue;
        uint seg1 = 0, seg2 = 0, prescaler = 0;
        for (uint a = min1; a <= max1; ++a)
        for (uint b = min2; b <= max2; ++b)
        {
            uint total = 1 + a + b, frequency = total * (uint)kbps * 1000;
            uint brp = clock / frequency;
            if (clock % frequency != 0 || brp < minBrp || brp > maxBrp || (brp - minBrp) % step != 0) continue;
            double distance = Math.Abs((1.0 + a) / total - target);
            if (distance > best || distance == best && a + b <= seg1 + seg2) continue;
            (best, seg1, seg2, prescaler) = (distance, a, b, brp);
        }
        if (prescaler == 0) throw new IOException($"UCAN cannot produce exactly {kbps} kbit/s.");
        return Words(seg1 / 2, seg1 - seg1 / 2, seg2, 1, prescaler);
    }

    public ReceiveStatus Query()
    {
        if (!running) throw new InvalidOperationException("Configure UCAN before receiving.");
        if (buffered == 0) buffered = Usb.Receive(packet);
        if ((uint)buffered > packet.Length) throw new IOException("Invalid UCAN transfer length.");
        return new(buffered);
    }

    public int Read(byte[] buffer, int count)
    {
        if ((uint)count > buffer.Length || count < buffered) throw new ArgumentOutOfRangeException(nameof(count));
        int size = buffered;
        packet.AsSpan(0, size).CopyTo(buffer);
        buffered = 0;
        return size;
    }

    public void Decode(ReadOnlySpan<byte> transfer, Action<ParsedPacket> accept, Action<ParserIssue> reject)
    {
        // A USB short packet delimits one gs_host_frame. Times are assigned by the capture clock.
        if (transfer.Length is not (20 or 24))
        {
            reject(new("UsbLength", "Unexpected UCAN transfer length.", transfer.Length));
            return;
        }
        if (transfer[9] != 0)
        {
            reject(new("UsbChannel", "Unexpected UCAN channel.", transfer.Length));
            return;
        }
        if ((transfer[10] & 1) != 0) reject(new("CanOverflow", "UCAN receive overflow. Frames were lost.", 0));
        if (BinaryPrimitives.ReadUInt32LittleEndian(transfer) != uint.MaxValue) return; // Local TX echo.
        uint raw = BinaryPrimitives.ReadUInt32LittleEndian(transfer[4..]);
        if ((raw & 0x20000000) != 0)
        {
            reject(new("CanError", $"UCAN controller reported CAN error 0x{raw & 0x1fffffff:X8}.", transfer.Length));
            return;
        }
        bool extended = (raw & 0x80000000) != 0, remote = (raw & 0x40000000) != 0;
        uint id = raw & 0x1fffffff;
        int dlc = transfer[8];
        if ((transfer[10] & 0xfe) != 0 || dlc > 8 || !extended && id > 0x7ff)
        {
            reject(new("CanFormat", "Unsupported or malformed UCAN frame. Classic CAN only.", transfer.Length));
            return;
        }
        accept(new(id, extended, remote, dlc, remote ? [] : transfer.Slice(12, dlc).ToArray()));
    }

    public void Close()
    {
        if (connection == null) return;
        try { if (running) Transfer(false, Mode, Words(0, 0)); }
        finally
        {
            var current = connection;
            connection = null;
            running = false;
            buffered = 0;
            current.Dispose();
        }
    }

    public void Dispose() => Close();
}
