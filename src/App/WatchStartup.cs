using System;
using System.IO;
using Microsoft.Win32;

namespace Nmea.Diagnostics;

// Registration is per-user. Only the interactive settings path can change it.
// Keep the exact opt-ins in one atomic state file, independent of imported profiles.
internal sealed class WatchStartup(string root,Action<bool> register)
{
    internal static string LocalRoot=>Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData),"NMEA2000Diagnostics");
    internal static WatchStartup Local()=>new(Path.Combine(LocalRoot,"Watch"),Register);
    const string Key=@"Software\Microsoft\Windows\CurrentVersion\Run",Name="NMEA2000DiagnosticsWatch";
    static void Register(bool enable)
    {
        if(!enable){using var existing=Registry.CurrentUser.OpenSubKey(Key,true);existing?.DeleteValue(Name,false);return;}
        string path=Environment.ProcessPath??throw new InvalidOperationException("Cannot locate the portable executable.");
        if(!string.Equals(Path.GetFileNameWithoutExtension(path),"NMEA2000Diagnostics",StringComparison.OrdinalIgnoreCase)
            &&!Path.GetFileNameWithoutExtension(path).StartsWith("NMEA2000Diagnostics-",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Enable sign-in startup from a published Diagnostics executable.");
        string command="\""+path+"\" --watch-signin";
        if(command.Length>259)throw new IOException("Place the executable in a shorter local path to launch at sign-in.");
        using var entry=Registry.CurrentUser.CreateSubKey(Key);
        entry.SetValue(Name,command,RegistryValueKind.String);
    }
    string Settings=>Path.Combine(root,"automatic.json");
    string Interrupted=>Path.Combine(root,"interrupted.json");
    internal IDisposable Claim()
    {
        Directory.CreateDirectory(root);
        try{return new FileStream(Path.Combine(root,"active.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
        catch(IOException){throw new IOException("Another watch owns this profile or the settings folder is unavailable.");}
    }
    static void Save(string path,string content)
    {
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllText(temp,content);File.Move(temp,path,true);}
        finally{File.Delete(temp);}
    }
    static WatchProfile? Read(string file)
    {
        if(!File.Exists(file))return null;
        var info=new FileInfo(file);
        if(info.Length>WatchProfile.MaximumSize||info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Check the automatic monitoring profile.");
        return WatchProfile.Parse(File.ReadAllText(file));
    }
    internal WatchProfile? Profile=>Read(Settings);
    internal WatchProfile? Candidate(bool signIn)
    {
        var profile=Profile;
        if(signIn)return profile?.StartAtSignIn==true?profile:null;
        return profile?.Resume==true&&Read(Interrupted)?.ToJson()==profile.ToJson()?profile:null;
    }
    internal void Apply(WatchProfile profile)
    {
        profile.Validate();
        if(!profile.StartAtSignIn&&!profile.Resume){Disable();return;}
        string content=profile.ToJson();
        bool hadLogin=Profile?.StartAtSignIn==true;
        Finish();
        if(profile.StartAtSignIn||hadLogin)register(profile.StartAtSignIn);
        try{Save(Settings,content);}
        catch{if(profile.StartAtSignIn!=hadLogin)register(hadLogin);throw;}
    }
    internal void Started(WatchProfile profile)
    {
        if(profile.Resume)Save(Interrupted,profile.ToJson());
    }
    internal void Finish()=>File.Delete(Interrupted);
    internal void Disable()
    {
        Finish();
        if(File.Exists(Settings))
        {
            register(false);
            File.Delete(Settings);
        }
    }
}
