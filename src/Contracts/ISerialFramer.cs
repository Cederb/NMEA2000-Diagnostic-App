using System;

namespace Nmea.Diagnostics;

public interface ISerialFramer
{
    void Feed(ReadOnlySpan<byte> data,Action<byte[]> publish,Action<string> gap);
    void Break(Action<byte[]> publish,Action<string> gap)=>Idle(publish,gap);
    void Idle(Action<byte[]> publish,Action<string> gap);
}
