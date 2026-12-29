using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Nmea.Diagnostics;

// Hardware controls are only needed on a serial output port. Keep receive-only
// adapters and ordinary Modbus listeners independent of BREAK generation.
internal interface IStreamSerialOutput : IRs485Port, ISerialOutputQueue
{
    void SetBreak(bool active);
}

internal interface ISerialOutputQueue
{
    int PendingBytes();
    void AbortWrite();
}

internal sealed partial class Win32SerialConnection : IStreamSerialOutput
{
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool SetCommBreak(SafeFileHandle file);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool ClearCommBreak(SafeFileHandle file);

    void IStreamSerialOutput.SetBreak(bool active)
    {
        if(!(active?SetCommBreak(Handle):ClearCommBreak(Handle)))
            throw LastError(active?"SetCommBreak":"ClearCommBreak");
    }

    int ISerialOutputQueue.PendingBytes()
    {
        if(!ClearCommError(Handle,out var errors,out var status))throw LastError("ClearCommError");
        if(errors!=0)throw new IOException($"Serial line error · {(SerialErrors)errors}");
        return checked((int)status.Outgoing);
    }

    void ISerialOutputQueue.AbortWrite()
    {
        const uint txAbort=1,txClear=4;
        if(!PurgeComm(Handle,txAbort|txClear))throw LastError("PurgeComm");
    }
}
