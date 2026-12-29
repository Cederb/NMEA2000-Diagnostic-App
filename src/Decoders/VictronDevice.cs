using System;
using System.Collections.Generic;

namespace Nmea.Diagnostics;

// Product-dependent interpretations belong to the current address binding, never to a
// global PGN definition. In particular a command is not evidence that a mode changed.
internal static class VictronDevice
{
    internal static void Apply(Binding? device,Header header,SensorReading reading)
    {
        if (device==null) return;
        var fields=reading.Fields;
        if (header.Pgn==127501)
        {
            if (device.Identity is { Manufacturer:358, Industry:4 } && fields.Length==29)
                LabelBank(device.Model,fields);
            return;
        }
        if (header.Destination!=255 || device.Identity is { Manufacturer:not 358 } or { Industry:not 4 }) return;
        switch (reading.VictronRegister)
        {
            // Standard Product Information, if available, takes priority over an interface's own VREGs.
            case 0x010A when device.Serial.Length==0:
                device.Serial=fields[1].Meaning ?? "";
                break;
            case 0x010B when device.Model.Length==0:
                device.Model=fields[1].Meaning ?? "";
                break;
            case 0x0102 when device.Firmware.Length==0 && reading.Instance==0:
                device.Firmware=fields[^1].Meaning ?? "";
                break;
            case 0xDF06 when reading.Instance is int channel:
                int code=(int)fields[2].Raw;
                if (code==255 || fields[2].Meaning==null) device.VictronChannelTypes?.Remove(channel);
                else (device.VictronChannelTypes ??= new Dictionary<int,int>())[channel]=code;
                break;
            case 0xDF07 when reading.Instance is int index &&
                device.VictronChannelTypes?.TryGetValue(index,out int type)==true:
                bool input=type>=128;
                fields[2]=fields[2] with { Key=input ? "Input fault" : "Output state" };
                fields[3]=fields[3] with { Key=input ? "Sensor battery low" : "Output tripped" };
                if (input)
                    for (int i=4;i<fields.Length;i++)
                        fields[i]=fields[i] with { Key=$"Unused input bit {i-2}", Value=null, Meaning=null, Validity=FieldValidity.Reserved };
                break;
        }
    }

    private static readonly string[] Charger=["Relay","Alarm","Low voltage","High voltage","Solar activity"];
    private static readonly string[] Shunt=["Low voltage","High voltage","Low state of charge","Low fused voltage",
        "High fused voltage","Fuse blown","High battery temperature","Low battery temperature","High internal temperature"];
    private static readonly string[] Warnings=["Low battery warning","Low battery alarm","Temperature warning",
        "Temperature alarm","Overload warning","Overload alarm","Ripple warning","Ripple alarm"];
    private static readonly string[] Lamps=["Mains","Absorption","Bulk","Float","Inverter","Overload","Low battery","Temperature"];

    // Victron's switch-bank page and VE.Bus interface manual. Retain the indicator index,
    // instance and wire validity. Unknown models keep the standard switch-bank interpretation.
    private static void LabelBank(string model,FieldValue[] fields)
    {
        bool Has(string term) => model.Contains(term,StringComparison.OrdinalIgnoreCase);
        void Label(int n,string label) => fields[n]=fields[n] with { Key=$"Indicator{n} · {label}" };
        if (Has("Lynx Shunt"))
        {
            for (int i=0;i<Shunt.Length;i++) Label(i+1,Shunt[i]);
        }
        else if (Has("Skylla-i") || Has("BlueSolar") && (Has("150/70") || Has("150/85")))
        {
            int count=Has("BlueSolar")?5:4;
            for (int i=0;i<count;i++) Label(i+1,Charger[i]);
        }
        else if (Has("VE.Bus") && (Has("NMEA") || Has("VE.Can")))
        {
            // The two bank instances are configurable. Require both the default instance
            // and the distinctive unused/active indicator pattern to label them.
            bool unused=true;
            for (int n=1;n<=4;n++) unused &= fields[n].Validity==FieldValidity.Unavailable;
            if (fields[0].Raw==0 && unused)
                for (int i=0;i<Warnings.Length;i++) Label(i+5,Warnings[i]);
            else if (fields[0].Raw==1 && !unused)
                for (int i=0;i<Lamps.Length;i++)
                {
                    Label(i*2+1,Lamps[i]+" LED on");
                    Label(i*2+2,Lamps[i]+" LED blink");
                }
        }
    }
}
