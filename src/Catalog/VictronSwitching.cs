using System.Collections.Generic;

namespace Nmea.Diagnostics;

public static partial class VictronRegisters
{
    // Page DF. Values, extrema and measurements share a signed decimal exponent.
    private static void AddSwitching(Dictionary<int,Register> r)
    {
        void Add(int id,string name,params Part[] parts) => r.Add(id,new(id,name,parts));
        Part Fuse(string name) => new(name,8,NA:255,Label:FuseRating);
        Part Control(string name) => new(name,2,Label:Names("No change","On","Off","No change"));

        Add(0xDF00,"Channel capabilities",Channel(),Flag("Option labels"),Flag("Unit"),Flag("Measurement"),
            Flag("Light control"),Flag("Primary label"),new("",3));
        Add(0xDF01,"Module state",Flag("Overtemperature"),Flag("Temperature warning"),Flag("Channel fault"),
            Flag("Channel tripped"),Flag("Undervoltage"),new("",11),Flag("Channel requests supported"),
            new("",3),Flag("Channel labels supported"),Flag("Watch supported"),new("",10));
        Add(0xDF02,"Channel count",new Part("Number of channels",8));
        Add(0xDF03,"Fuse limits",Channel(),Fuse("Lower fuse limit"),Fuse("Upper fuse limit"));
        r.Add(0xDF04,new(0xDF04,"Legacy UI visibility",[],"Deprecated. See 0xDF08.",Opaque:true));
        Add(0xDF05,"Channel supported types",Channel(),Flag("Dropdown"),Flag("Basic slider"),Flag("Numeric input"),
            Flag("Three-way"),Flag("Bilge pump"),Flag("RGB"),Flag("CCT"),Flag("RGBW"),new("",11),
            Flag("Temperature input"),Flag("Ranged input"),Flag("Unbounded input"),Flag("Discrete input"),new("",1));
        Add(0xDF06,"Channel mode",Channel(),new("Channel type",8,NA:255,Label:ChannelType),Fuse("Fuse rating"),
            Flag("Momentary"),Flag("Toggle"),Flag("Dimming"),new("",2),Flag("Parallel"),
            Flag("Temperature setpoint"),Flag("Multi-step"));
        // The channel type can change. Never assert a fault from an ambiguous port-state bit.
        Add(0xDF07,"Channel status",Channel(),Flag("Output state / input fault"),Flag("Output tripped / input battery low"),
            Flag("Output overtemperature"),Flag("Output active"),Flag("Output short"),Flag("Output disabled"),
            Flag("Output bypassed"),Flag("Output externally controlled"),new("",16));
        Add(0xDF08,"Channel control",Channel(),new("PWM",8,"%",NA:255,Max:100),Control("State"),Control("Auto mode"),
            new("",3),Flag("Extended value"),new("Visibility",5,Label:v=>v switch {
                0=>"No change",1=>"Hidden",3=>"All",5=>"Local",9=>"Remote",17=>"Watch",_=>null }),new("",3));
        foreach (var (id,name) in new[]{ (0xDF09,"Channel value"),(0xDF0E,"Channel minimum"),
            (0xDF0F,"Channel maximum"),(0xDF10,"Channel measurement") })
            r.Add(id,new(id,name,[Channel(),new("Exponent",8,Signed:true),new(name,32,Signed:true)],
                "The signed value is multiplied by 10 raised to the signed exponent. Units depend on the channel label."));
        Add(0xDF0D,"Channel step",Channel(),new("Step size",24,Scale:.001));
        Add(0xDF11,"Channel light control",Channel(),new("Intensity",8,"%",Max:100),new("Red",8),new("Green",8),
            new("Blue",8),new("White brightness",8,"%",Max:100),new("Color temperature",16,"K (CCT)"));
        Add(0xDF12,"Channel request",Channel(),Flag("Request DF00"),Flag("Request DF05"),Flag("Request DF06"),
            Flag("Request DF07"),Flag("Request DF08"),Flag("Request DF09"),Flag("Request DF0D"),Flag("Request DF0E"),
            Flag("Request DF0F"),Flag("Request DF10"),Flag("Request DF11"),new("",13));
        Add(0xDF13,"Channel output limits",Channel(),new("Minimum output",12,"%",.025,NA:4095,Max:100),
            new("Maximum output",12,"%",.025,NA:4095,Max:100));
        r.Add(0xE3E2,new(0xE3E2,"Venus OS language",[],TextLimit:2));
    }

    private static string? ChannelType(uint value) => value switch {
        0=>"Momentary",1=>"Toggle",2=>"Dimming",5=>"Parallel",6=>"Temperature setpoint",7=>"Multi-step",
        8=>"Dropdown",9=>"Basic slider",10=>"Numeric input",11=>"Three-way",12=>"Bilge pump",
        13=>"RGB",14=>"CCT",15=>"RGBW",128=>"Discrete input",129=>"Unbounded input",
        130=>"Ranged input",131=>"Temperature input",_=>null
    };
    private static string? FuseRating(uint code) => code switch {
        >=1 and <=7=>$"{code} A",8=>"10 A",9=>"15 A",10=>"20 A",11=>"30 A",
        12=>"8 A",13=>"9 A",>=14 and <=17=>$"{code-3} A",_=>null
    };
}
