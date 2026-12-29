using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace Nmea.Diagnostics;

/// <summary>CANable and LAWICEL use different open commands. Never try the other dialect
/// automatically. Only configuration commands can reach the serial connection.</summary>
internal sealed class SlcanSource(bool canable, Func<ISerialConnection>? factory=null) : IPacketSource
{
    private ISerialConnection? serial;
    private ISerialConnection Port => serial ?? throw new InvalidOperationException("Serial CAN adapter is closed.");
    private CanSettings? can;
    private bool opened, discard;
    private readonly byte[] line = new byte[150];
    private readonly byte[] single = new byte[1];
    public int BufferedBytes { get; private set; }
    public string? AdapterDetails { get; private set; }

    internal void SetDecodeProfile(CanSettings? settings)=>can=settings;

    public void Open(AdapterContext context)
    {
        if (serial != null) throw new InvalidOperationException("Already open.");
        string prefix = canable ? "CANable " : "SLCAN ";
        if (!context.Port.StartsWith(prefix,StringComparison.Ordinal) || !WaveshareSource.IsPortName(context.Port[prefix.Length..]))
            throw new ArgumentException("Select the serial CAN firmware and COM port.");
        can = context.Can;
        can?.Validate();
        if (!canable && can?.Bus.DataKbps != null) throw new ArgumentException("FD requires CANable 2.0 firmware.");
        serial = factory?.Invoke() ?? new Win32SerialConnection();
        try
        {
            Port.Open(context.Port[prefix.Length..]);
            Port.SetSerialOptions(context.Baud);
            Port.Purge();
        }
        catch { Close(); throw; }
    }

    private void Command(string text)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(text+"\r");
        if (Port.WriteConfiguration(bytes)!=bytes.Length) throw new IOException("Incomplete serial CAN configuration write.");
    }

    // Consume only the configuration reply. Frames immediately following it stay in the input queue.
    private string Reply(bool version=false, bool closed=false)
    {
        var clock=Stopwatch.StartNew();
        var value=new StringBuilder();
        while (clock.ElapsedMilliseconds < 750)
        {
            var q=Port.Query();
            if(q.Errors!=0 || q.NativeError.HasValue) throw new IOException("Serial CAN configuration failed. Check the port.");
            if(q.QueuedBytes==0 || Port.Read(single,1)==0) { Thread.Sleep(2);continue; }
            byte b=single[0];
            if(b==7)
            {
                if(closed)return "";
                throw new IOException("Adapter rejected the serial CAN configuration.");
            }
            if(b==13)
            {
                if(!version && value.Length==0 || version && value.Length>0)return value.ToString();
                value.Clear();continue;
            }
            if(b==10) continue;
            if(b<32 || b>126 || value.Length>=240)throw new IOException("Invalid serial CAN reply.");
            value.Append((char)b);
        }
        throw new IOException("No serial CAN reply. Check the firmware selection and serial speed.");
    }

    private void CheckRejection()
    {
        // Stock CANable doesn't send positive acknowledgements. Stop on any explicit rejection.
        Thread.Sleep(20);
        var q=Port.Query();
        if(q.Errors!=0 || q.NativeError.HasValue || q.QueuedBytes>16)
            throw new IOException("Unexpected CANable configuration response.");
        for(int i=0;i<q.QueuedBytes;i++)
            if(Port.Read(single,1)!=1 || single[0] is not (10 or 13))
                throw new IOException("CANable rejected configuration. Channel left closed.");
    }

    internal static string Rate(int kbps)=>kbps switch
    { 125=>"S4",250=>"S5",500=>"S6",1000=>"S8",_=>throw new ArgumentException("Invalid CAN speed.") };

    internal static bool VerifyCanable(string version,bool requireFd)
    {
        bool second=version.Contains("canable2",StringComparison.OrdinalIgnoreCase) ||
            version.Contains("canable-2",StringComparison.OrdinalIgnoreCase);
        if(!version.Contains("canable",StringComparison.OrdinalIgnoreCase))
            throw new IOException("CANable firmware not identified. Refusing to open the CAN channel.");
        if(requireFd && !second)throw new IOException("CAN FD requires recognized CANable 2.0 firmware.");
        return second;
    }

    public void Configure(CanMode mode)
    {
        if (mode is not (CanMode.Silent or CanMode.Normal) || can!=null && mode!=CanMode.Silent)
            throw new ArgumentException("CAN profiles require silent mode.");
        string rate = Rate(can?.Bus.Kbps ?? 250);
        Command("C");
        opened=false;
        if(!canable)Reply(closed:true);
        Thread.Sleep(30);
        Port.Purge();
        ResetDecoder();
        if(canable)
        {
            // On a generic SLCAN device O could open in normal mode. Check identity before M1/O.
            Command("V");
            string version=Reply(version:true);
            bool second=VerifyCanable(version,can?.Bus.DataKbps!=null);
            string revision=version.Split(' ')[0];
            if(revision.Length>24 || revision.Contains('/') || revision.Contains('@'))revision="identified";
            AdapterDetails=(second?"CANable 2.0":"CANable")+" · FW "+revision+" · mode unverified";
            Command(rate);CheckRejection();
            if(can?.Bus.DataKbps is int data) { Command(data==2000?"Y2":"Y5");CheckRejection(); }
            Command(mode==CanMode.Silent?"M1":"M0");CheckRejection();
            opened=true;
            Command("O");
        }
        else
        {
            Command(rate);Reply();
            opened=true;
            Command(mode==CanMode.Silent?"L":"O");Reply();
            AdapterDetails="SLCAN · configuration accepted";
        }
    }

    public ReceiveStatus Query()=>Port.Query();
    public int Read(byte[] buffer,int count)=>Port.Read(buffer,count);
    public void ResetDecoder(){ BufferedBytes=0;discard=false; }

    public void Decode(ReadOnlySpan<byte> transfer,Action<ParsedPacket> accept,Action<ParserIssue> reject)
    {
        foreach(byte b in transfer)
        {
            if(b==7)
            {
                ResetDecoder();
                throw new IOException("SLCAN reported a rejected command. Check firmware and mode.");
            }
            if(b==13)
            {
                if(!discard && BufferedBytes!=0)Parse(line.AsSpan(0,BufferedBytes),accept,reject);
                ResetDecoder();
            }
            else if(discard || b==10 && BufferedBytes==0)continue;
            else if(BufferedBytes==line.Length)
            {
                discard=true;
                reject(new("SlcanLength","Oversized SLCAN record.",BufferedBytes));
            }
            else line[BufferedBytes++]=b;
        }
    }

    private void Parse(ReadOnlySpan<byte> bytes,Action<ParsedPacket> accept,Action<ParserIssue> reject)
    {
        int n=bytes.Length;
        void Invalid()=>reject(new("SlcanFormat","Invalid or unsupported SLCAN record.",n));
        static bool Hex(ReadOnlySpan<byte> input,out uint value)
        {
            value=0;
            foreach(byte b in input)
            {
                int digit=b is >=48 and <=57 ? b-48 : (b|32) is >=97 and <=102 ? (b|32)-87 : -1;
                if(digit<0)return false;
                value=(value<<4)|(uint)digit;
            }
            return true;
        }
        char type=(char)bytes[0];
        if(type=='F' && n==3 && Hex(bytes[1..],out uint status))
        {
            if(status!=0)reject(new("CanStatus",$"SLCAN controller status 0x{status:X2}. Input may be incomplete.",0));
            return;
        }
        bool extended=char.IsAsciiLetterUpper(type);
        char kind=char.ToLowerInvariant(type);
        bool remote=kind=='r',fd=kind is 'b' or 'd';
        int pos=extended?9:4;
        if((!fd && !remote && kind!='t') || fd && can?.Bus.DataKbps==null || n<=pos ||
            !Hex(bytes[1..pos],out uint id) || id>(extended?0x1fffffffu:0x7ffu) ||
            !Hex(bytes.Slice(pos,1),out uint dlc) || !fd && dlc>8){Invalid();return;}
        pos++;
        int length=remote?0:CanFd.Length((int)dlc);
        int tail=n-pos-length*2;
        // Some CANable revisions include dummy bytes for RTR. Never expose these as data.
        if(remote && canable && tail==dlc*2 && Hex(bytes[pos..],out _))tail=0;
        if(tail!=0 && (tail!=4 || !Hex(bytes[^4..],out _))){Invalid();return;}
        byte[] data=new byte[length];
        for(int i=0;i<length;i++)
        {
            if(!Hex(bytes.Slice(pos+i*2,2),out uint value)){Invalid();return;}
            data[i]=(byte)value;
        }
        var flags=fd ? CanFrameFlags.Fd : CanFrameFlags.None;
        if(kind=='b')flags|=CanFrameFlags.BitRateSwitch;
        accept(new(id,extended,remote,(int)dlc,data,flags));
    }

    public void Close()
    {
        if(serial==null)return;
        try { if(opened)Command("C"); }
        finally { var port=serial; serial=null;opened=false;ResetDecoder();port.Dispose(); }
    }
    public void Dispose()=>Close();
}
