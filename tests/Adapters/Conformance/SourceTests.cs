using System;
using System.Linq;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class SourceTests
{
    internal static void Run()
    {
        foreach (IFrameSource device in new IFrameSource[]{new DemoSource(),new ScriptedSource()})
        {
            using var source=device;
            source.Open(new("SIM"));
            ((IConfigurableSource)source).Configure(CanMode.Silent);
            if(source is ScriptedSource fake) fake.Feed(Convert.FromHexString("AAE820FFEE18010203040506070855"));
            int available=source.Query().QueuedBytes;
            Require(available>=15,"missing first claim");
            byte[] batch=new byte[9];
            var parser=new WaveshareParser();
            var trace=new ProtocolTrace();
            while(available>0)
            {
                int read=source.Read(batch,Math.Min(available,batch.Length));
                Require(read>0 && read<=9,"short read contract");
                parser.Feed(batch.AsSpan(0,read),p=>trace.Analysis.Accept(trace.Raw(p.CanId,p.Data)));
                available-=read;
            }
            Require(trace.Current.Devices.Any(d=>d.ClaimCount==1),"input-independent analysis");
            if (source is DemoSource)
            {
                Require(trace.Current.Devices.Count(d=>d.Model!="")==4,"demo inventory");
                try { ((IConfigurableSource)source).Configure(CanMode.Normal); throw new Exception("Unsupported mode"); }
                catch(NotSupportedException) {}
            }
            source.Close(); source.Close();
        }
    }
}
