using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Nmea.Diagnostics;

internal interface IUcanConnection : IDisposable
{
    string Product => "candleLight";
    int Control(bool input, byte request, byte[] data);
    int Receive(byte[] buffer);
}

internal interface IUcanTransmitConnection : IUcanConnection
{
    int Transmit(byte[] bytes);
}

/// <summary>Single-channel candleLight. Bulk OUT requires a separate explicit output open.</summary>
internal sealed class WinUsbCan : IUcanTransmitConnection
{
    private readonly SafeFileHandle file;
    private readonly UsbHandle usb;
    private readonly byte inputPipe,outputPipe;

    internal WinUsbCan(string name,bool output=false)
    {
        const uint ReadWrite = 0xc0000000, OpenExisting = 3, Overlapped = 0x40000000;
        file = CreateFileW(UcanDevices.Resolve(name), ReadWrite, 0, 0, OpenExisting, Overlapped, 0);
        try
        {
            if (file.IsInvalid) throw Failure("open failed. Check WinUSB and close other CAN tools");
            if (!WinUsb_Initialize(file, out usb)) throw Failure("initialization failed. Check the WinUSB driver");
            if (!WinUsb_QueryInterfaceSettings(usb, 0, out var descriptor)) throw Failure("interface query failed");
            if (descriptor.Number != 0 || descriptor.Class != 0xff)
                throw new IOException("UCAN requires the candleLight CAN interface on USB interface 0.");
            for (byte i = 0; i < descriptor.Endpoints; ++i)
            {
                if (!WinUsb_QueryPipe(usb, 0, i, out var pipe)) throw Failure("endpoint query failed");
                if (pipe.Type != 2) continue;
                if ((pipe.Id & 0x80) == 0)
                {
                    if(!output)continue;
                    if(outputPipe!=0 || pipe.PacketSize!=64 || pipe.Id==0)
                        throw new IOException("Unsupported candleLight bulk output layout.");
                    outputPipe=pipe.Id;
                    continue;
                }
                if (inputPipe != 0 || pipe.PacketSize != 64)
                    throw new IOException("Unsupported candleLight bulk input layout.");
                inputPipe = pipe.Id;
            }
            if (inputPipe == 0) throw new IOException("No UCAN bulk input endpoint. Check candleLight firmware.");
            if(output && outputPipe==0)throw new IOException("No UCAN bulk output endpoint.");
            SetTimeout(0,output?200u:800u);
            SetTimeout(inputPipe, 10);
            if(output)SetTimeout(outputPipe,100);
        }
        catch
        {
            usb?.Dispose();
            file.Dispose();
            throw;
        }
    }

    public string Product
    {
        get
        {
            // Product and manufacturer only. Never request the USB serial descriptor.
            var descriptor=new byte[18];
            if(!WinUsb_GetDescriptor(usb,1,0,0,descriptor,18,out int read) || read!=18)return "candleLight";
            string Read(byte index)
            {
                var bytes=new byte[255];
                if(index==0 || index==descriptor[16] || !WinUsb_GetDescriptor(usb,3,index,0x409,bytes,bytes.Length,out int n)
                    || n<4 || bytes[1]!=3 || bytes[0]!=n || (n&1)!=0)return "";
                string text=System.Text.Encoding.Unicode.GetString(bytes,2,Math.Min(96,n-2)).Trim();
                foreach(char c in text)if(char.IsControl(c))return "";
                return text;
            }
            string label=(Read(descriptor[14])+" "+Read(descriptor[15])).Trim();
            return label.Length==0?"candleLight":label;
        }
    }

    private void SetTimeout(byte pipe, uint milliseconds)
    {
        const uint PipeTransferTimeout = 3;
        if (!WinUsb_SetPipePolicy(usb, pipe, PipeTransferTimeout, sizeof(uint), ref milliseconds))
            throw Failure("could not set a finite USB timeout");
    }

    private static Win32Exception Failure(string action, int? error = null)
    {
        int code = error ?? Marshal.GetLastPInvokeError();
        return new Win32Exception(code, $"UCAN {action} ({code}). {new Win32Exception(code).Message}");
    }

    public int Control(bool input, byte request, byte[] data)
    {
        // Vendor request, interface recipient. wValue selects channel zero, wIndex is the interface.
        var setup = new Setup { Type = (byte)(input ? 0xc1 : 0x41), Request = request, Length = checked((ushort)data.Length) };
        if (!WinUsb_ControlTransfer(usb, setup, data, data.Length, out int actual, 0))
            throw Failure($"configuration request {request} failed");
        return actual;
    }

    public int Receive(byte[] buffer)
    {
        if (WinUsb_ReadPipe(usb, inputPipe, buffer, buffer.Length, out int actual, 0)) return actual;
        int code = Marshal.GetLastPInvokeError();
        if (code == 121) return 0; // ERROR_SEM_TIMEOUT is an idle bus.
        throw Failure("read failed", code);
    }

    public int Transmit(byte[] bytes)
    {
        if(outputPipe==0 || bytes.Length!=20)throw new InvalidOperationException("UCAN classic output is unavailable.");
        if(!WinUsb_WritePipe(usb,outputPipe,bytes,bytes.Length,out int actual,0))throw Failure("write failed");
        return actual;
    }

    public void Dispose()
    {
        usb.Dispose();
        file.Dispose();
    }

    private sealed class UsbHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public UsbHandle() : base(true) { }
        protected override bool ReleaseHandle() => WinUsb_Free(handle);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Setup { public byte Type, Request; public ushort Value, Index, Length; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Descriptor { public byte Length, Type, Number, Alternate, Endpoints, Class, Subclass, Protocol, Name; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Pipe { public int Type; public byte Id; public ushort PacketSize; public byte Interval; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_Initialize(SafeFileHandle file, out UsbHandle usb);
    [DllImport("winusb.dll")]
    private static extern bool WinUsb_Free(nint usb);
    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_GetDescriptor(UsbHandle usb,byte type,byte index,ushort language,[Out] byte[] value,int length,out int actual);
    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_QueryInterfaceSettings(UsbHandle usb, byte alternate, out Descriptor descriptor);
    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_QueryPipe(UsbHandle usb, byte alternate, byte index, out Pipe pipe);
    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_SetPipePolicy(UsbHandle usb, byte pipe, uint policy, uint size, ref uint timeout);
    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_ControlTransfer(UsbHandle usb, Setup setup, [In, Out] byte[] bytes, int length, out int actual, nint overlapped);
    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_ReadPipe(UsbHandle usb, byte pipe, [Out] byte[] bytes, int length, out int actual, nint overlapped);
    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_WritePipe(UsbHandle usb, byte pipe, [In] byte[] bytes, int length, out int actual, nint overlapped);
}
