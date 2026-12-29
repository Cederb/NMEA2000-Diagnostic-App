using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

namespace Nmea.Diagnostics;

// Synthetic USB byte stream. No native device handles or transmit support.
public sealed class DemoSource : IFrameSource, IConfigurableSource
{
    readonly bool vessel;
    public DemoSource() : this(false) { }
    public DemoSource(bool vessel) => this.vessel=vessel;
    readonly Queue<byte> bytes = new();
    readonly Stopwatch watch = new();
    int sample;
    public string DeviceIdentity => "NMEA-DIAGNOSTICS-DEMO";
    public void Open(AdapterContext context)
    {
        if (watch.IsRunning) throw new InvalidOperationException("Demo already open.");
        bytes.Clear();
        sample = 0;
        watch.Restart();
    }
    public void Configure(CanMode mode)
    {
        if (!watch.IsRunning) throw new InvalidOperationException("Demo closed.");
        if (mode != CanMode.Silent) throw new NotSupportedException("Demo is passive.");
    }
    public void Close() { watch.Stop(); bytes.Clear(); }
    public void Dispose() => Close();
    public ReceiveStatus Query()
    {
        if (!watch.IsRunning) throw new InvalidOperationException("Demo closed.");
        if (watch.ElapsedMilliseconds >= sample*100L && bytes.Count < 4096) Sample(sample++);
        return new(bytes.Count);
    }
    public int Read(byte[] buffer,int count)
    {
        if (!watch.IsRunning) throw new InvalidOperationException("Demo closed.");
        var length = Math.Min(73,Math.Min(bytes.Count,Math.Min(buffer.Length,count)));
        for (int i=0;i<length;i++) buffer[i]=bytes.Dequeue();
        return length;
    }
    void Packet(int source,int pgn,byte[] data)
    {
        uint id = (uint)((pgn<<8)|source|0x18000000|(pgn==60928 ? 0xFF00 : 0));
        bytes.Enqueue(0xAA);
        bytes.Enqueue((byte)(0xE0|data.Length));
        for (int i=0;i<4;i++) bytes.Enqueue((byte)(id>>(8*i)));
        foreach (byte value in data) bytes.Enqueue(value);
        bytes.Enqueue(0x55);
    }
    void Device(int address, int maker,int kind,int function,string model,int burst)
    {
        ulong name=0xC000000000000000UL | ((ulong)kind<<49) | ((ulong)function<<40) | ((ulong)maker<<21) | (uint)address;
        Packet(address,60928,BitConverter.GetBytes(name));
        byte[] product = new byte[134];
        BinaryPrimitives.WriteUInt16LittleEndian(product,2100);
        BinaryPrimitives.WriteUInt16LittleEndian(product.AsSpan(2),(ushort)(100+address));
        Encoding.ASCII.GetBytes(model).CopyTo(product,4);
        Encoding.ASCII.GetBytes("2.0 Demo").CopyTo(product,36);
        Encoding.ASCII.GetBytes("A").CopyTo(product,68);
        Encoding.ASCII.GetBytes($"SIM-{address:000}").CopyTo(product,100);
        FastPacket(address,126996,product,burst);
    }
    void FastPacket(int address,int pgn,byte[] payload,int burst)
    {
        for (int i=0,offset=0;offset<payload.Length;i++)
        {
            byte[] data = new byte[8];
            Array.Fill(data,(byte)255);
            data[0]=(byte)(((burst&7)<<5)|i);
            if (i==0) data[1]=(byte)payload.Length;
            int dest = i==0?2:1, n=Math.Min(8-dest,payload.Length-offset);
            Array.Copy(payload,offset,data,dest,n);
            Packet(address,pgn,data);
            offset+=n;
        }
    }
    // Two propulsion sources, one multi-instance tank monitor and the remaining
    // onboard systems. Exercise the real frame parser, address claims and fast packets.
    void VesselSample(int index,byte sid,double t)
    {
        static void Word(byte[] b,int at,int number)=>
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(at),unchecked((ushort)number));
        static void Dword(byte[] b,int at,int number)=>
            BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(at),number);

        int burst=index/5;
        int wave=(int)(55*Math.Sin(t*0.7));
        for(int i=0;i<2;i++)
        {
            int address=70+i;
            bool warning=i==0 && index%300 is >=160 and <240;
            byte[] speed=[(byte)i,0,0,0,0,3,255,255];
            Word(speed,1,(1850+wave-40*i)*4);
            Word(speed,3,1180+wave-15*i);
            Packet(address,127488,speed);
            byte[] engine=new byte[26];
            engine[0]=(byte)i;
            Word(engine,1,warning ? 1020+wave : 4020+wave-35*i);
            Word(engine,3,3652+wave/10);
            Word(engine,5,warning ? 37815 : 35715+wave-100*i);
            Word(engine,7,2780-10*i);
            Word(engine,9,460+wave/3-20*i);
            Dword(engine,11,7200000+(int)t-50400*i);
            Word(engine,15,1130);
            Word(engine,17,332);
            engine[19]=255;
            engine[20]=warning?(byte)0x06:(byte)0;
            engine[24]=(byte)(71+wave/12-4*i);
            engine[25]=(byte)(64+wave/10-3*i);
            FastPacket(address,127489,engine,burst);
            byte[] gear=[(byte)i,0xFC,0,0,0,0,0,255];
            Word(gear,2,12200+wave);
            Word(gear,4,3400+wave/10);
            Packet(address,127493,gear);
        }
        foreach(var (id,level,capacity) in new[]{(0,68,580),(0x11,43,260),(0x22,18,90)})
        {
            byte[] tank=[(byte)id,0,0,0,0,0,0,255];
            Word(tank,1,level*250+wave);
            Dword(tank,3,capacity*10);
            Packet(72,127505,tank);
        }
        byte[] ac=[255,255,230,0,0,25,9,0];
        Packet(73,65030,ac);
        byte[] steering=[0,0xFF,0xFF,0x7F,0,0,255,255];
        Word(steering,4,(int)(460*Math.Sin(t*0.37)));
        Packet(74,127245,steering);
        Packet(76,127501,[0,0x51,0x40,0x14,0,0,0,0]);
        Packet(76,127751,[sid,0,240,0,0x4C,0x04,0,255]);
        byte[] waterSpeed=[sid,0,0,0,0,0,0xF0,255];
        Word(waterSpeed,1,531+wave/4);
        Word(waterSpeed,3,545+wave/4);
        Packet(35,128259,waterSpeed);
        if(index%300<140 || index%300>=260)
        {
            byte[] course=[sid,0xFC,0,0,0,0,255,255];
            Word(course,2,(int)(32000+2400*Math.Sin(t*0.24)));
            Word(course,4,545+wave/4);
            Packet(15,129026,course);
        }
        if(index%20==0)
        {
            byte[] target=new byte[28];
            target[0]=1;
            Dword(target,1,999123456);
            Dword(target,5,180100000+(int)t*150);
            Dword(target,9,593100000-(int)t*200);
            target[13]=(byte)(((int)t%60)<<2);
            Word(target,14,24260);
            Word(target,16,507);
            Word(target,21,24200);
            target[25]=0xC0;
            target[27]=sid;
            FastPacket(75,129038,target,index/20);
        }
    }

    void Sample(int index)
    {
        if (index%300==0)
        {
            Device(15,229,60,145,"Coastal GNSS",index/300);
            Device(35,1851,60,140,"Depth & heading",index/300);
            Device(44,1857,85,130,"Masthead wind",index/300);
            Device(64,358,50,140,"House battery",index/300);
            if(vessel)
            {
                Device(70,174,50,160,"Port engine",index/300);
                Device(71,174,50,160,"Starboard engine",index/300);
                Device(72,1857,50,150,"Tank monitor",index/300);
                Device(73,358,50,130,"AC generator",index/300);
                Device(74,229,40,150,"Steering",index/300);
                Device(75,1851,80,170,"AIS receiver",index/300);
                Device(76,358,50,140,"DC distribution",index/300);
            }
        }
        byte sid=(byte)(index%250);
        double t=index*0.1;
        if(vessel && index%5==0) VesselSample(index,sid,t);
        byte[] Words(int x,int y,int z,byte flags=0xFC) =>
            [sid,(byte)x,(byte)(x>>8),(byte)y,(byte)(y>>8),(byte)z,(byte)(z>>8),flags];
        int heading=(int)(32000+2400*Math.Sin(t*0.24));
        Packet(35,127250,Words(heading,0x7fff,0x7fff));
        if (index%300<140 || index%300>=260)
        {
            Packet(15,127250,Words(heading+85,0x7fff,0x7fff));
            var pos = new byte[8];
            BinaryPrimitives.WriteInt32LittleEndian(pos,593000000+(int)(t*120));
            BinaryPrimitives.WriteInt32LittleEndian(pos.AsSpan(4),180000000+(int)(t*60));
            Packet(15,129025,pos);
        }
        if (index%2==0)
        {
            var wind=Words((int)(645+105*Math.Cos(t)),(int)(9100+1300*Math.Sin(t)),0xFFFA,255);
            Packet(44,130306,wind);
        }
        if (index%10==0)
            Packet(35,127257,Words((int)(220*Math.Sin(t)),(int)(270*Math.Cos(t)),(int)(710*Math.Sin(t*.7)),255));
        if (index%15==0)
            FastPacket(64,127506,[sid,0,0,86,96,0x78,0,25,0,172,0],index/15);
        if (index%20==0)
        {
            Packet(44,130313,Words(0x100,(int)(15500+400*Math.Cos(t/8)),0x7fff,255));
            int mk=(int)(288150+500*Math.Sin(t/30));
            Packet(44,130316,[sid,0,1,(byte)mk,(byte)(mk>>8),(byte)(mk>>16),255,255]);
        }
        if (index%5==0)
        {
            var depth=Words((int)(940+200*Math.Sin(t/6)),0,0x7fff,255);
            Packet(35,128267,depth);
            var batt=Words((int)(1290+12*Math.Sin(t/8)),(int)(-34+19*Math.Cos(t)),29615,sid);
            batt[0]=0;
            Packet(64,127508,batt);
        }
    }
}
