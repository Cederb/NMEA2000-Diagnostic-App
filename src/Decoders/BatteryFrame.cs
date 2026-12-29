using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace Nmea.Diagnostics;

internal sealed partial class BatteryFrame(Frame frame)
{
    internal readonly List<CanReading> Fields = new();
    internal string? Error;
    string device = "Battery";
    ReadOnlySpan<byte> Data => frame.Data.AsSpan();
    uint Id => frame.CanId;
    int Le(int i) => BinaryPrimitives.ReadUInt16LittleEndian(Data[i..]);
    uint LongLe(int i) => BinaryPrimitives.ReadUInt32LittleEndian(Data[i..]);
    int Be(int i) => BinaryPrimitives.ReadUInt16BigEndian(Data[i..]);
    uint LongBe(int i) => BinaryPrimitives.ReadUInt32BigEndian(Data[i..]);
    void Number(string name, double value, string unit = "")
    {
        if (!double.IsFinite(value) || (unit == "%" && value is < 0 or > 100))
            Label(name,"Unavailable");
        else Fields.Add(new(device,name,unit,value,null,null,null,frame));
    }
    void Label(string name, string text, bool? alarm = null) =>
        Fields.Add(new(device,name,"",null,text,null,alarm,frame));
    void State(string name, bool on) => Label(name,on ? "On" : "Off");
    void Alarm(string name, bool set) => Label(name,set ? "Active" : "Clear",set);
    void Cell(int index, double mv)
    {
        if (mv is <= 0 or >= 65535) return;
        Fields.Add(new(device,$"Cell {index:00}","mV",mv,null,index,null,frame));
    }
    void Ascii(string name)
    {
        var text = Encoding.ASCII.GetString(Data).TrimEnd('\0',' ');
        if (text.Length != 0 && !text.AsSpan().ContainsAnyExceptInRange(' ','~')) Label(name,text);
    }
    void Totals(double voltage, double current, double? soc = null)
    {
        Number("Voltage",voltage,"V");
        Number("Current",current,"A");
        if (soc != null) Number("SOC",soc.Value,"%");
    }
    void Extremes(int high, int low)
    {
        Number("Highest cell",high,"mV");
        Number("Lowest cell",low,"mV");
    }
    void Temps(int offset)
    {
        Number("Highest temperature",Data[0]-offset,"°C");
        Number("Highest temperature index",Data[1]);
        Number("Lowest temperature",Data[2]-offset,"°C");
        Number("Lowest temperature index",Data[3]);
    }

    // Only the identifier, IDE and exact supported lengths are used for hints.
    // Actual decoding is opt-in and includes integrity / segment checks.
    internal static bool Matches(string key, Frame f, uint? address)
    {
        uint id = f.CanId;
        int n = f.Dlc;
        if (f.Remote || n == 0) return false;
        if (f.Extended)
        {
            return key switch
            {
                "jk-v21" => n == 8 && (id == 0x18F0F428 || (byte)id >= 0xF4 &&
                    ((id >> 8) == 0x1806E5 || (id & 0xFF00) == 0x2800 &&
                    (id >> 16) is >= 0x18E0 and <= 0x18E6 or >= 0x18F1 and <= 0x18F5)),
                "daly" => n == 8 && (id >> 16) is >= 0x1890 and <= 0x1898 &&
                    (byte)(id >> 8) is 0x20 or 0x40 or 0x80 && (byte)id == 1,
                "vesc" => (id >> 8) switch
                {
                    41 or 43 => n is 4 or 6 or 8,
                    38 or 39 or 40 or 42 or 45 => n == 8,
                    _ => false
                },
                _ => false
            };
        }
        return key switch
        {
            "jk-legacy" or "jk-v21" => n == 8 && (id >> 8) is 2 or 4 or 5 or 7 &&
                ((byte)id == 0xF4 || key == "jk-v21" && (byte)id > 0xF4),
            "jbd" => id is >= 0x100 and <= 0x110 && n == (id == 0x104 ? 4 : 8),
            "rec-q" => id is >= 0x31 and <= 0x38 && n == (id == 0x38 ? 5 : 8),
            "orion-jr" => id == address && n == 8,
            "pytes" => id is >= 0x400 and <= 0x40A && n == (id == 0x408 ? 7 : id == 0x40A ? 5 : 8),
            "pylon" or "sma" or "byd" => id switch
            {
                0x351 or 0x356 => n is 6 or 8,
                0x355 => n is 4 or 6 or 8,
                0x35E => n is 6 or 8,
                0x359 => key == "pylon" && n is 7 or 8,
                0x35C => key == "pylon" && n is 1 or 2 or 8,
                0x35A => n == 8,
                0x372 => key != "sma" && n == 8,
                >= 0x373 and <= 0x378 => key == "byd" && n == 8,
                0x379 => key == "byd" && n is 2 or 8,
                _ => false
            },
            _ => false
        };
    }

    internal void Decode(string key)
    {
        if (Data.IndexOfAnyExcept((byte)0xFF) == -1)
        {
            Error = "All FF payload, no usable data";
            return;
        }
        switch (key)
        {
            case "jk-v21": case "jk-legacy": Jk(key == "jk-v21"); break;
            case "daly": Daly(); break;
            case "jbd": Jbd(); break;
            case "rec-q": Rec(); break;
            case "vesc": Vesc(); break;
            case "orion-jr": Orion(); break;
            case "pytes": Pytes(); break;
            case "pylon": case "sma": case "byd": Inverter(key); break;
        }
    }
}
