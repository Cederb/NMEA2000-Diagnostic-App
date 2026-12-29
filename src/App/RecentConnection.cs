using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace Nmea.Diagnostics;

// One private preference per Windows account. No output destination, agent grant,
// Modbus map or automatic start. A COM number alone never identifies the device.
internal sealed record RecentConnection(InputOptions Options,string? Identity)
{
    public int Version {get;init;}=1;
    public DateTime UsedUtc {get;init;}=DateTime.UtcNow;
    internal static string DefaultPath=>Path.Combine(Path.GetDirectoryName(VesselProfile.DefaultPath)!,"last-input.json");
    static readonly JsonSerializerOptions Format=new(){IgnoreReadOnlyProperties=true,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,MaxDepth=12};
    internal static bool Eligible(InputOptions input)=>!input.NeedsPolling && input.Register==null &&
        input.Protocol!="modbus" && MarineEditor.Interfaces(input.Protocol)
            .Contains(input.YachtModel??input.SerialServer??input.Transport);

    internal static string? Token(string transport,string endpoint)
    {
        static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value.ToUpperInvariant())));
        try
        {
            if(transport=="Kvaser" && KvaserChannel.IsLabel(endpoint))return Hash(endpoint);
            if(transport=="UCAN")
            {
                // A shortened UCAN display label is only a selection hint. Bind
                // to the full serial-based path, and reject location-only IDs.
                var id=UcanDevices.Resolve(endpoint);
                var parts=id.Split('#');
                return parts.Length==4 && !parts[2].Contains('&')?Hash(id):null;
            }
            if(!WaveshareSource.IsPortName(endpoint))return null;
            using var usb=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
            if(usb==null)return null;
            string? found=null;
            foreach(string model in usb.GetSubKeyNames().Where(m=>m.StartsWith("VID_",StringComparison.OrdinalIgnoreCase)))
            {
                using var family=usb.OpenSubKey(model);
                if(family==null)continue;
                foreach(string serial in family.GetSubKeyNames())
                {
                    using var device=family.OpenSubKey(serial+@"\Device Parameters");
                    if(device?.GetValue("PortName") is not string port || !port.Equals(endpoint,StringComparison.OrdinalIgnoreCase))continue;
                    if(found!=null || serial.Contains('&') || serial.Length<3)return null;
                    found=Hash(model+"/"+serial);
                }
            }
            return found;
        }
        catch(Exception){return null;} // Unavailable/ambiguous identifiers require explicit selection.
    }

    internal bool CanSelect(string[] available,string? currentToken)
    {
        if(!Eligible(Options))return false;
        if(Options.SocketAddress()!=null)return true; // Configured endpoint only. Presence is unknown.
        return Options.Transport!="PCAN" && !CanAdapters.Manual(Options.Transport) &&
            available.Count(s=>s==Options.Endpoint)==1 && Identity!=null && Identity==currentToken;
    }
    void Validate()
    {
        if(Version!=1 || Options==null || !Eligible(Options) || UsedUtc.Kind!=DateTimeKind.Utc ||
            Identity!=null&&(Identity.Length!=64||Identity.Any(c=>!char.IsAsciiHexDigit(c))))
            throw new InvalidDataException("Review the last input manually.");
        Options.Validate();
    }
    internal static RecentConnection Load(string path)
    {
        using var file=File.OpenRead(path);
        if(file.Length>16384)throw new InvalidDataException("The saved input exceeds 16 KiB.");
        var result=JsonSerializer.Deserialize<RecentConnection>(file,Format)??throw new InvalidDataException("No saved input.");
        result.Validate();return result;
    }
    internal void Save(string path)
    {
        Validate();
        OutputFiles.Write(path,writer=>writer.Write(JsonSerializer.Serialize(this,Format)));
    }
}

internal sealed partial class MarineCentre
{
    Action? refreshRecent;
    bool keepRecent,restoringQuick,automaticChannel;
    string? lastInputPath;
    RecentConnection? recentInput,displayedInput;
    static string QuickTransport(InputOptions input)=>input.YachtModel??input.SerialServer??input.Transport;
    internal void RestoreQuickConnection(string? path=null)
    {
        keepRecent=true;
        lastInputPath=path??RecentConnection.DefaultPath;
        try
        {
            if(!File.Exists(lastInputPath))return;
            recentInput=RecentConnection.Load(lastInputPath);
            UseLastConnection();
        }
        catch(Exception ex){Message("Last input unavailable · "+ex.GetBaseException().Message,true);}
    }
    void UseLastConnection()
    {
        if(recentInput is not {} saved)return;
        try
        {
            var input=saved.Options;
            string link=QuickTransport(input);
            restoringQuick=true;
            singleProtocol.SelectedIndex=Enumerable.Range(0,singleProtocol.Items.Count).Single(i=>singleProtocol.Items[i] is BusOption option&&option.Key==input.Protocol);
            singleLink.SelectedIndex=Enumerable.Range(0,singleLink.Items.Count).Single(i=>singleLink.Items[i] is BusOption option&&option.Key==link);
            displayedInput=saved;
            ListBusPorts(false);
            if(IsLocal(link) && saved.CanSelect(singlePort.Items.Cast<string>().ToArray(),RecentConnection.Token(link,input.Endpoint)))
            {
                singlePort.SelectedIndex=singlePort.Items.IndexOf(input.Endpoint);
                automaticChannel=true;
            }
            UpdateBusHint();
        }
        catch(Exception ex)
        {
            displayedInput=null;automaticChannel=false;
            Message("Select the input again · "+ex.GetBaseException().Message,true);
        }
        finally{restoringQuick=false;}
    }
    void ForgetQuickConnection()
    {
        try
        {
            if(keepRecent && lastInputPath!=null)File.Delete(lastInputPath);
            recentInput=displayedInput=null;automaticChannel=false;
            singleProtocol.SelectedIndex=0;
            singleLink.SelectedIndex=0;
            ListBusPorts(false);
            refreshRecent?.Invoke();
            Message("Last input forgotten.");
        }
        catch(Exception ex){Message("Could not forget the input · "+ex.GetBaseException().Message,true);}
    }
    void RememberQuickConnection(LiveConnection input)
    {
        if(!keepRecent || !primary || connections.Count!=1 || !RecentConnection.Eligible(input.Options))return;
        try
        {
            var options=input.Options;
            recentInput=new(options,RecentConnection.Token(options.Transport,options.Endpoint));
            recentInput.Save(lastInputPath!);
        }
        catch(Exception ex){Message("Last input could not be saved · "+ex.GetBaseException().Message);}
    }
    InputOptions? RememberedChoice()
    {
        if(displayedInput is not {Options:var options} || options.Protocol!=BusKey || QuickTransport(options)!=BusLink)return null;
        return !IsLocal(BusLink)||singlePort.SelectedIndex>0&&singlePort.Text==options.Endpoint?options:null;
    }
    void CheckRememberedChannel(InputOptions choice)
    {
        if(!automaticChannel || !IsLocal(BusLink) || displayedInput is not {} saved ||
            choice.Endpoint!=saved.Options.Endpoint || choice.Transport!=saved.Options.Transport)return;
        string[] channels=CanAdapters.Drivers.Contains(BusLink)?CanAdapters.Channels(BusLink):WaveshareSource.GetPortNames();
        if(saved.CanSelect(channels,RecentConnection.Token(BusLink,choice.Endpoint)))return;
        automaticChannel=false;
        ListBusPorts(false);
        throw new InvalidOperationException("The remembered channel changed. Select its port again.");
    }
}
