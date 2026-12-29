using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class UcanTests
{
    const string Name = "UCAN A123BC";
    static readonly AdapterContext Nmea = new(Name, 0);
    static readonly byte[] Heading = Convert.FromHexString("FFFFFFFF0F12F18908000000011027FFFFFFFFFC");

    sealed class Board : IUcanConnection
    {
        public readonly List<(bool Input, byte Request, string Hex)> Requests = [];
        public readonly ConcurrentQueue<byte[]> Queue = new();
        public uint Flags = 1;
        public byte LastChannel;
        public byte? ShortRequest;
        public volatile bool Unplugged;
        public int Closed;

        public int Control(bool input, byte request, byte[] data)
        {
            Requests.Add((input, request, Convert.ToHexString(data)));
            if (input && request == 5 && data.Length == 12) { data[3] = LastChannel; data[4] = 2; data[8] = 1; }
            else if (input && request == 4 && data.Length == 40) Limits(Flags, 48000000).CopyTo(data, 0);
            else Check(!input && request is 0 or 1 or 2, "Unexpected USB request");
            return request == ShortRequest ? data.Length - 1 : data.Length;
        }

        public int Receive(byte[] buffer)
        {
            if (Unplugged) throw new IOException("USB disconnected");
            if (!Queue.TryDequeue(out var row)) { Thread.Sleep(1); return 0; }
            row.CopyTo(buffer, 0);
            return row.Length;
        }
        public void Dispose() => Closed++;
    }

    static byte[] Limits(uint features, uint clock) =>
        new uint[] { features, clock, 1, 16, 1, 8, 4, 1, 1024, 1 }.SelectMany(BitConverter.GetBytes).ToArray();

    static GsUsbSource Source(Board board) => new(name => { Check(name == Name, "Wrong USB selection"); return board; });

    static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}");
    }

    internal static async Task Run()
    {
        const string path = @"\\?\usb#vid_1d50&pid_606f&mi_00#12345678#{c15b4308-04d3-11e6-b3ea-6057189e6443}";
        // Exercise SetupAPI enumeration and verify imports without opening any USB or serial handle.
        Check(UcanDevices.Names().All(UcanDevices.IsLabel),"Invalid device label");
        foreach (var method in typeof(WinUsbCan).GetMethods(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static))
        {
            if (Attribute.GetCustomAttribute(method,typeof(DllImportAttribute)) is not DllImportAttribute dll) continue;
            var library = NativeLibrary.Load(Path.Combine(Environment.SystemDirectory,dll.Value));
            try { Check(NativeLibrary.TryGetExport(library,method.Name,out _),"Missing Windows API "+method.Name); }
            finally { NativeLibrary.Free(library); }
        }
        var rows = UcanDevices.List([path, path.ToUpperInvariant(), path.Replace("mi_00","mi_01"),
            path.Replace("606f","606e"), path.Replace("c15b","c15a"), "COM3",
            path.Replace("1d50&pid_606f&mi_00","1209&pid_2323")]).ToArray();
        Check(rows.Length == 2 && rows[0].Label != rows[1].Label &&
            rows.All(row => UcanDevices.IsLabel(row.Label)) && UcanDevices.Resolve(rows[0].Label,rows)==path,
            "USB enumeration, deduplication or DFU filtering");
        Reject<IOException>(() => UcanDevices.Resolve(rows[0].Label,[]));
        Reject<IOException>(() => UcanDevices.Resolve(rows[0].Label,[rows[0],rows[0]]));
        Reject<ArgumentException>(() => UcanDevices.Resolve(path,rows));
        Check(CanAdapters.Create(Name) is GsUsbSource && CanAdapters.Baud(Name,2000000)==0 &&
            CanAdapters.Create("COM4") is WaveshareSource && CanAdapters.Baud("COM4",115200)==115200, "Adapter selection");
        Reject<ArgumentException>(() => CanAdapters.Create("UCAN XXXXXX"));
        foreach (var kbps in CanBus.Rates.ToArray())
        foreach (uint clock in new uint[]{36000000,48000000})
        {
            var timing = GsUsbSource.ComputeTiming(Limits(1,clock),kbps);
            uint T(int index) => BinaryPrimitives.ReadUInt32LittleEndian(timing.AsSpan(index*4));
            uint a = T(0)+T(1), b = T(2);
            Check(a is >=1 and <=16 && b is >=1 and <=8 && T(3)==1 && T(4) is >=1 and <=1024 &&
                (1+a+b)*T(4)*kbps*1000 == clock, "Inexact nominal bitrate");
        }
        Reject<IOException>(() => GsUsbSource.ComputeTiming(Limits(1,48000001),250));
        Reject<IOException>(() => GsUsbSource.ComputeTiming(new byte[40],250));
        var board = new Board();
        using (var source = Source(board))
        {
            source.Open(Nmea);
            source.Configure(CanMode.Silent);
            Check(board.Requests.Select(r=>r.Request).SequenceEqual(new byte[]{0,5,4,2,1,2}) &&
                board.Requests[0].Hex=="EFBE0000" && board.Requests[3].Hex=="0000000000000000" &&
                board.Requests[4].Hex=="060000000700000002000000010000000C000000" &&
                board.Requests[5].Hex=="0100000001000000", "48 MHz 250k listen-only handshake");
            Check(source.Query().QueuedBytes==0,"Timeout was not idle");
            source.Configure(CanMode.Normal);
            Check(board.Requests[^1].Hex=="0100000000000000","Explicit Normal mode");
            source.Close();
        }
        Check(board.Closed==1 && board.Requests[^1].Hex=="0000000000000000","Missing reset or duplicate close");
        foreach (var bad in new[]{new Board{Flags=0},new Board{LastChannel=1},new Board{ShortRequest=4},new Board{ShortRequest=1}})
        {
            using (var source = Source(bad))
                Reject<IOException>(() => { source.Open(Nmea); source.Configure(CanMode.Silent); });
            Check(bad.Closed==1 && !bad.Requests.Any(r=>r.Request==2 && r.Hex.StartsWith("01")), "Unsafe mode fallback");
        }
        using (var source = Source(new Board()))
        {
            source.Open(Nmea with {Can=new(new(500,false),"raw")});
            Reject<ArgumentException>(() => source.Configure(CanMode.Normal));
        }

        var frames = new List<ParsedPacket>();
        var errors = new List<ParserIssue>();
        using (var source = Source(new Board()))
        {
            void Decode(int index, byte value)
            {
                var copy = Heading.ToArray();
                copy[index]=value;
                source.Decode(copy,frames.Add,errors.Add);
            }
            Decode(0,0); // transmit echo
            Decode(9,1); // unselected channel
            Decode(8,9); // invalid DLC
            Decode(10,2); // FD
            Decode(7,0); // oversized standard identifier
            Decode(7,0x20); // CAN error
            source.Decode(Heading.AsSpan(0,19),frames.Add,errors.Add);
            Check(frames.Count==0 && errors.Count==6,"Invalid USB traffic became evidence");
            Decode(10,1);
            source.Decode([.. Heading,0x01,0x02,0x03,0x04],frames.Add,errors.Add);
            Check(errors.Last().Code=="CanOverflow" && frames.Count==2 && frames[1].Data.Length==8,"Overflow or timestamp layout");
        }
        await Capture();
        await Battery();
        await MultiInput();
    }

    static async Task Capture()
    {
        var board = new Board();
        await using var live = new CaptureSession(()=>Source(board), SystemClock.Instance, new CaptureProbe());
        Check((await live.ConnectAsync(Nmea)).Success,"UCAN capture connect");
        string path=Path.Combine(Runner.OutputDirectory,"ucan.csv");
        Check((await live.StartRecordingAsync(path)).Success,"UCAN recording");
        board.Queue.Enqueue(Heading);
        board.Queue.Enqueue(Convert.FromHexString("FFFFFFFF2301000003000100AA5501FFFFFFFFFF"));
        board.Queue.Enqueue(Convert.FromHexString("FFFFFFFF23010040050000000000000000000000"));
        Until(()=>live.Latest.Sequence==3,"UCAN frames missed");
        Check(live.Latest.Analysis.Events.Any(e=>e.IsGap && e.Code=="Parser.CanOverflow"),"Missing overflow gap");
        Check((await live.StopRecordingAsync()).Success && TrafficLog.Inspect(path,strict:true).Count==3,"UCAN CSV import");
        var rows=TrafficLog.Read(path,Guid.NewGuid()).Select(x=>x.Frame!).ToArray();
        Check(rows[0].Header?.Pgn==127250 && rows[0].Context==Nmea &&
            rows[1].CanId==0x123 && !rows[1].Extended && rows[1].Data.SequenceEqual(new byte[]{0xaa,0x55,1}) &&
            rows[2].Remote && rows[2].Dlc==5 && rows[2].Data.IsEmpty,"Classic USB CSV round trip");
        board.ShortRequest=1;
        Check(!(await live.SetModeAsync(CanMode.Normal)).Success && live.Latest.State==CaptureState.Faulted &&
            board.Closed==1,"Failed reconfiguration left capture connected");
        board = new Board();
        Check((await live.ConnectAsync(Nmea)).Success,"Manual reconnect");
        board.Unplugged=true;
        Until(()=>live.Latest.State==CaptureState.Faulted,"No unplug failure");
        Check(board.Closed==1 && live.Latest.LastFault!.Contains("USB disconnected"),"USB fault details or cleanup");
    }

    static async Task Battery()
    {
        var board=new Board();
        var can=new CanSettings(new(250,true),"jk-v21");
        var clock=SystemClock.Instance;
        await using var live=new CaptureSession(()=>Source(board),clock,new CanAnalysis(clock,can));
        Check((await live.ConnectAsync(Nmea with {Can=can})).Success,"Battery connect");
        board.Queue.Enqueue(Convert.FromHexString("FFFFFFFFF4020000080000001301D71133006400"));
        board.Queue.Enqueue(Convert.FromHexString("FFFFFFFFF428E09808000000AD0EAB0EA30EA60E"));
        Until(()=>live.Latest.Sequence==2,"Mixed-width battery frames");
        Check(live.Latest.Analysis.Can!.Readings.Count==7 &&
            live.Latest.Analysis.Can.Readings.Single(r=>r.Name=="Voltage").Value==27.5,"Mixed-width battery measurements");
    }

    static async Task MultiInput()
    {
        var board=new Board();
        var input=new InputOptions("Instruments","nmea2000","UCAN",Name,0,0);
        Reject<ArgumentException>(() => (input with {Endpoint="COM1"}).Validate());
        Reject<ArgumentException>(() => (input with {Protocol="ydraw"}).Validate());
        Reject<ArgumentException>(() => (input with {Transport="Waveshare"}).Validate());
        var settings = new CanSettings(new(500,true),"j1939");
        var engine = input with {Protocol="j1939",Can=settings};
        await using (var receiver=new MarineReceiver(engine,_=>Source(board)))
        {
            board.Queue.Enqueue(Convert.FromHexString("FFFFFFFF01F00498080000000102030405060708"));
            MarinePacket? packet=null;
            Until(()=>receiver.Read(out packet),"Missing UCAN input");
            Check(packet?.CanId==0x1804f001 && packet.Can==settings && packet.Gap==null &&
                board.Requests[^1].Hex=="0100000001000000","Multi-input CAN routing");
        }
        Check(board.Closed==1,"Marine receiver did not release UCAN");
    }
}
