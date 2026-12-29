using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Nmea.Diagnostics;

// One decoder and one framer per input. The transport never chooses a transmit
// protocol from an observed signature.
public static class SerialProfiles
{
    public const string Raw="serialraw";
    public static readonly string[] Keys=[Raw,..PowerSerial.Keys,..MarineSerial.Keys];
    public static bool Known(string key)=>Keys.Contains(key);
    public static string Label(string key)=>key==Raw?"Raw serial · hex and ASCII":
        PowerSerial.Keys.Contains(key)?PowerSerial.Label(key):MarineSerial.Label(key);
    public static int Baud(string key)=>key==Raw?9600:PowerSerial.Keys.Contains(key)?PowerSerial.Baud(key):MarineSerial.Baud(key);
    public static string Format(string key)=>key==Raw?"8N1":PowerSerial.Keys.Contains(key)?PowerSerial.Format(key):MarineSerial.Format(key);
    public static ISerialFramer Framer(string key,SerialFraming? settings=null)=>key==Raw?new SerialCapture(settings??new()):
        PowerSerial.Keys.Contains(key)?PowerSerial.Framer(key):MarineSerial.Framer(key);
    public static IMarineDecoder Create(string key)=>key==Raw?new SerialObservation():
        PowerSerial.Keys.Contains(key)?PowerSerial.Create(key):MarineSerial.Create(key);

    sealed class SerialObservation : IMarineDecoder
    {
        public DecodedPacket Decode(MarinePacket p)=>new("Serial",$"{p.Data.Length} B · {Suggest(p.Data)}",[]);
    }

    public static string Ascii(ReadOnlySpan<byte> bytes)
    {
        var b=new StringBuilder(bytes.Length);
        foreach(byte x in bytes)b.Append(x switch{10=>"\\n",13=>"\\r",9=>"\\t",>=32 and <=126=>((char)x).ToString(),_=>"·"});
        return b.ToString();
    }

    // Only give strong indications on recognizable framing. Even a valid checksum
    // need not mean that the connected device uses the suggested protocol.
    public static string Suggest(ReadOnlySpan<byte> data)
    {
        if(data.Length==0)return "Empty";
        if(YachtRaw.TryParse(data,out _,out _,out _))return "Yacht Devices RAW · receive line";
        if(data.Length>=5 && data[0] is >=1 and <=247 && (data[1]&127) is >=1 and <=4 &&
            ModbusMeter.ValidRtuCrc(data))return $"Modbus RTU candidate · unit {data[0]} · CRC OK";
        if(data[0] is 36 or 33)
        {
            int star=data.IndexOf((byte)'*');
            if(star>2 && star+3<=data.Length && byte.TryParse(Encoding.ASCII.GetString(data.Slice(star+1,2)),
                NumberStyles.HexNumber,CultureInfo.InvariantCulture,out byte expected))
            {
                byte check=0;
                foreach(byte c in data[1..star])check^=c;
                if(check==expected)return "NMEA 0183 / AIS candidate · XOR OK";
            }
        }
        if(data.StartsWith("NW"u8)||data.StartsWith("U"u8) && data.Length>=4 && data[1]==0xaa && data[2]==0xeb && data[3]==0x90)return "Possible JK BMS";
        if(data.IndexOf("Checksum\t"u8)>=0)return "Possible VE.Direct TEXT";
        if(data[0]==':' && data.Length>=4)return "Possible VE.Direct HEX or Modbus ASCII";
        if(data[0]=='~' && data.Length>12)return "Possible Pylontech RS485";
        if(data[0]==0xac && data[^1]==0xad)return "Possible Torqeedo TQ Bus";
        if(data[0]==2 && data.IndexOf((byte)3)>0 && data.Contains((byte)','))return "Possible Gill ASCII";
        int printable=0;
        foreach(byte c in data)if(c is 9 or 10 or 13 or >=32 and <=126)printable++;
        return printable*10>=data.Length*9?"Text · unknown protocol":"Binary · unknown protocol";
    }

}

public sealed record SerialFraming(string Mode="Idle",int Size=32,int IdleMs=40)
{
    public static readonly string[] Modes=["Idle","Line feed","Carriage return","Fixed length","Read chunks","Byte delimiter"];
    public void Validate()
    {
        if(!Modes.Contains(Mode) || IdleMs is <5 or >5000 || (Mode=="Byte delimiter"? Size is <0 or >255:Size is <1 or >4096))
            throw new ArgumentException("Choose an idle interval of 5–5000 ms, length of 1–4096 bytes or delimiter from 0 to 255.");
    }
}

public sealed class SerialCapture : ISerialFramer
{
    readonly SerialFraming settings;
    readonly byte[] pending=new byte[4096];
    int used;
    public SerialCapture(SerialFraming settings){settings.Validate();this.settings=settings;}
    public void Feed(ReadOnlySpan<byte> data,Action<byte[]> publish,Action<string> gap)
    {
        foreach(byte b in data)
        {
            pending[used++]=b;
            if(used==pending.Length || settings.Mode switch
            {
                "Fixed length"=>used==settings.Size,"Byte delimiter"=>b==settings.Size,
                "Line feed"=>b==10,"Carriage return"=>b==13,_=>false
            })Flush(publish);
        }
        if(settings.Mode=="Read chunks")Flush(publish);
    }
    public void Idle(Action<byte[]> publish,Action<string> gap)
    {
        if(settings.Mode=="Idle")Flush(publish);
    }
    public void Break(Action<byte[]> publish,Action<string> gap)=>Flush(publish);
    public void Flush(Action<byte[]> publish)
    {
        if(used!=0){publish(pending[..used]);used=0;}
    }
}

public static class YachtRaw
{
    public static bool TryParse(ReadOnlySpan<byte> bytes,out TimeSpan time,out uint id,out byte[] payload)
    {
        time=default;id=0;payload=[];
        if(bytes.Length is <23 or >100)return false;
        var f=Encoding.ASCII.GetString(bytes).Trim().Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(f.Length is <3 or >11 || f[1]!="R" || !TimeSpan.TryParseExact(f[0],@"hh\:mm\:ss\.fff",CultureInfo.InvariantCulture,out time) ||
            f[2].Length!=8 || !uint.TryParse(f[2],NumberStyles.HexNumber,CultureInfo.InvariantCulture,out id) || id>0x1fffffff ||
            f.Skip(3).Any(s=>s.Length!=2 || !s.All(char.IsAsciiHexDigit)))return false;
        payload=Convert.FromHexString(string.Concat(f.Skip(3)));
        return true;
    }
}
