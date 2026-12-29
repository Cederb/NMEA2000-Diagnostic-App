using System;

namespace Nmea.Diagnostics;

/// <summary>Reconfiguration resets the controller. A failed mode change retires the session.</summary>
public interface IControllerSource : IFrameSource, IConfigurableSource { }

/// <summary>Binary USB records or a serial protocol with its own incremental decoder.</summary>
public interface IPacketSource : IControllerSource
{
    void ResetDecoder() { }
    int BufferedBytes => 0;
    void Decode(ReadOnlySpan<byte> transfer, Action<ParsedPacket> accept, Action<ParserIssue> reject);
}

/// <summary>Vendor runtimes deliver parsed CAN messages directly on the capture thread.</summary>
public interface IDirectCanSource : IControllerSource
{
    bool Poll(Action<ParsedPacket> accept, Action<ParserIssue> reject);
    ReceiveStatus IFrameSource.Query() => throw new NotSupportedException("Use Poll for native CAN.");
    int IFrameSource.Read(byte[] buffer, int count) => throw new NotSupportedException("Use Poll for native CAN.");
}
