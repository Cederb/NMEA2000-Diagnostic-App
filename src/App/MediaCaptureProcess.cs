using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Nmea.Diagnostics;

internal static class MediaCaptureProcess
{
    // A dedicated reader for each pipe keeps device I/O off the desktop,
    // capture and writer threads. Closing the job interrupts partial reads.
    internal static Task<T> Run<T>(ProcessStartInfo start,bool listing,CancellationToken cancel,Func<Stream,Action,T> read)
        =>Task.Factory.StartNew(()=>ReadChild(start,listing,cancel,read),
            cancel,TaskCreationOptions.LongRunning,TaskScheduler.Default);

    static T ReadChild<T>(ProcessStartInfo start,bool listing,CancellationToken cancel,Func<Stream,Action,T> read)
    {
        cancel.ThrowIfCancellationRequested();
        using var job=Job();
        using var process=new Process {StartInfo=start};
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using(FFmpegBundle.LockImage(start.FileName))
            if(!process.Start())throw new IOException("Unable to start FFmpeg.");
        try
        {
            if(!AssignProcessToJobObject(job,process.SafeHandle))
            {
                int error=Marshal.GetLastWin32Error();
                if(!process.HasExited)throw new Win32Exception(error,"Unable to supervise FFmpeg. Capture stopped.");
            }
            using var onCancel=cancel.Register(job.Dispose);
            using var onTimeout=deadline.Token.Register(job.Dispose);
            Stream pipe=listing ? process.StandardError.BaseStream : process.StandardOutput.BaseStream;
            Stream other=listing ? process.StandardOutput.BaseStream : process.StandardError.BaseStream;
            // Stderr may contain private device names. Drain without recording it.
            Task drain=other.CopyToAsync(Stream.Null);
            try
            {
                var result=read(pipe,()=>deadline.CancelAfter(TimeSpan.FromSeconds(5)));
                if(!process.WaitForExit(2000))throw new TimeoutException("FFmpeg did not finish listing devices.");
                return result;
            }
            finally
            {
                job.Dispose();
                if(!drain.IsCompleted)Task.WhenAny(drain,Task.Delay(1000)).GetAwaiter().GetResult();
                if(drain.IsFaulted)_=drain.Exception;
                cancel.ThrowIfCancellationRequested();
                if(deadline.IsCancellationRequested)
                    throw new TimeoutException("FFmpeg timed out. Check the device connection, permissions and other applications.");
            }
        }
        catch(EndOfStreamException)
        {
            throw new IOException("Stream ended. Check Windows privacy settings, device availability and FFmpeg support.");
        }
        finally
        {
            // Also covers the short interval before the child joined the job.
            if(!process.HasExited)
            {
                try { process.Kill(entireProcessTree:true); }
                catch(InvalidOperationException) when(process.HasExited) { }
                catch(Win32Exception) when(process.HasExited) { }
                process.WaitForExit(2000);
            }
        }
    }

    // Each process gets a private non-inheritable Windows job. Its final handle
    // closes on application exit, including an unexpected desktop termination.
    static SafeFileHandle Job()
    {
        const uint killOnClose=0x2000;
        const int extendedLimitInformation=9;
        var limits=new ExtendedLimits {Flags=killOnClose};
        var job=CreateJobObjectW(IntPtr.Zero,null);
        if(!job.IsInvalid && SetInformationJobObject(job,extendedLimitInformation,ref limits,Marshal.SizeOf<ExtendedLimits>()))
            return job;
        var error=new Win32Exception(Marshal.GetLastWin32Error(),"Unable to set up supervised media capture.");
        job.Dispose();
        throw error;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ExtendedLimits
    {
        public long ProcessTime,JobTime;
        public uint Flags;
        public nuint MinimumWorkingSet,MaximumWorkingSet;
        public uint ProcessLimit;
        public nuint Affinity;
        public uint PriorityClass,SchedulingClass;
        public ulong ReadOperations,WriteOperations,OtherOperations,ReadBytes,WriteBytes,OtherBytes;
        public nuint ProcessMemory,JobMemory,PeakProcessMemory,PeakJobMemory;
    }

    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern SafeFileHandle CreateJobObjectW(IntPtr attributes,string? name);

    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool SetInformationJobObject(SafeFileHandle job,int infoClass,ref ExtendedLimits limits,int length);

    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool AssignProcessToJobObject(SafeFileHandle job,SafeProcessHandle process);
}
