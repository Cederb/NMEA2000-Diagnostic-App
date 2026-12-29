using System;
using System.Collections.Generic;

namespace Nmea.Diagnostics;

internal sealed class ProtocolTrace : IClock
{
    internal static readonly DateTime Start = new(2026,1,1,0,0,0,DateTimeKind.Utc);
    internal static readonly Guid Session = new("00000000-0000-0000-0000-000000000001");
    private static readonly AdapterContext Adapter = new("SIM");
    internal readonly NetworkAnalysis Analysis;
    internal AnalysisSnapshot Current => Analysis.Snapshot();
    private long index;
    internal int UtcShift;
    public DateTime UtcNow => Start.AddMilliseconds(Ticks + UtcShift);
    public long Ticks { get; set; }
    public long Frequency => 1000;

    internal ProtocolTrace(AnalysisOptions? options = null) { Analysis = new(this, options); }
    internal void Tick(long time) { Ticks = time; Analysis.Tick(time); }
    internal Frame Raw(uint id, byte[] payload, bool remote = false) =>
        new(Session, ++index, UtcNow, Ticks, Adapter, id, true, remote, payload.Length, payload);
    internal void Send(uint id, string hex, bool remote = false) =>
        Analysis.Accept(Raw(id, Convert.FromHexString(hex), remote));

    internal static IEnumerable<byte[]> Packets(byte[] bytes, int sequence = 0)
    {
        int position = 0, number = 0;
        while (position < bytes.Length)
        {
            byte[] data = new byte[8];
            Array.Fill(data, (byte)255);
            data[0] = (byte)((sequence << 5) | number);
            int header = number == 0 ? 2 : 1;
            if (number == 0) data[1] = (byte)bytes.Length;
            int n = Math.Min(8 - header, bytes.Length - position);
            Array.Copy(bytes, position, data, header, n);
            position += n;
            number++;
            yield return data;
        }
    }

    internal static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException(detail);
    }
}
