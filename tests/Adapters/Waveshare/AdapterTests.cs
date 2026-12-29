using System;
using System.IO;
using System.Linq;

namespace Nmea.Diagnostics;

public static class AdapterTests
{
    private sealed class Connection(string? failure = null) : ISerialConnection
    {
        private int _purge;
        public int Opens, Configurations;
        public int Disposals { get; private set; }
        private void Step(string operation)
        {
            if (operation == failure) throw new IOException(operation);
        }

        public void Open(string port) { ++Opens; Step("Open"); }
        public void SetSerialOptions(int baud)
        {
            ++Configurations;
            if (baud != 2000000) throw new InvalidOperationException("Lost high-speed serial setting.");
            Step("Serial");
        }
        public void Purge() => Step("Purge" + ++_purge);
        public ReceiveStatus Query() => failure == "Query" ? new(0, NativeError: 1167)
            : new(77, SerialErrors.Overflow | SerialErrors.Overrun | SerialErrors.Parity | SerialErrors.Framing);
        public int Read(byte[] buffer, int count) { Step("Read"); return count; }
        public int WriteConfiguration(byte[] packet)
        {
            Step("Configure");
            return failure == "Short" ? 9 : packet.Length;
        }
        public void Dispose() => Disposals++;
    }

    public static void Run()
    {
        VerifyIdentityChecks();
        byte[] silent = [0xAA,0x55,0x12,5,2,0,0,0,0,0,0,0,0,1,0,0,0,0,0,0x1A];
        byte[] normal = [0xAA,0x55,0x12,5,2,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0x19];
        if (!WaveshareSource.Configuration(CanMode.Silent).SequenceEqual(silent) ||
            !WaveshareSource.Configuration(CanMode.Normal).SequenceEqual(normal))
            throw new InvalidOperationException("Configuration packet mismatch.");

        foreach (string? failure in new string?[] { "Open", "Serial", "Purge1", "Purge2",
            "Configure", "Short", "Query", "Read", null })
        {
            var connection = new Connection(failure);
            var source = new WaveshareSource(() => connection, () => { }, _ => "fixture");
            try
            {
                source.Open(new("COM27"));
                source.Configure(CanMode.Silent);
                var status = source.Query();
                if (failure == "Query")
                {
                    if (status.QueuedBytes != 0 || status.NativeError != 1167)
                        throw new InvalidOperationException("Failed query was masked.");
                }
                else
                {
                    if (status.QueuedBytes != 77 || status.Errors != (SerialErrors)15 || status.NativeError != null)
                        throw new InvalidOperationException("Lost serial errors.");
                    source.Read(new byte[8], 8);
                    if (failure != null) throw new InvalidOperationException("Expected error " + failure);
                }
            }
            catch (IOException ex) when (ex.Message == failure ||
                (failure == "Short" && ex.Message.Contains("9/20"))) { }
            finally
            {
                source.Close();
                source.Dispose();
            }
            if (connection.Disposals != 1) throw new InvalidOperationException("Serial ownership failure " + failure);
        }
    }

    private static void VerifyIdentityChecks()
    {
        const string id = @"USB\VID_0001&PID_0002\FAKE1234";
        var known = new PresentPorts.Device("COM27", id, true);
        if (PresentPorts.Resolve("com27", [known]) != id ||
            PresentPorts.Resolve("COM27", [known, known]) != null ||
            PresentPorts.Resolve("COM27", [known with { UniqueId = false }]) != null ||
            PresentPorts.Resolve("COM27", [known with { InstanceId = @"USB\VID_0001&PID_0002\2&4&5" }]) != null ||
            PresentPorts.Resolve("COM27", [known with { InstanceId = @"ROOT\DEV\OTHER" }]) != null)
            throw new InvalidOperationException("Ambiguous, non-USB or location-dependent identity accepted.");
        try
        {
            _ = PresentPorts.Resolve("COM27", [known with { Port = "COM77" }]);
            throw new InvalidOperationException("An absent port must wait for reappearance.");
        }
        catch (IOException) { }

        foreach (var scenario in new[] { "ambiguous", "changed", "swap", "normal", "verified" })
        {
            var connection = new Connection();
            int probes = 0;
            string? Identify(string port)
            {
                ++probes;
                if (scenario == "ambiguous") return null;
                if (scenario == "changed" || scenario == "swap" && probes > 1) return "WRONG";
                return id;
            }
            using var source = new WaveshareSource(() => connection, () => { }, Identify);
            try
            {
                source.OpenVerified(new("COM27", Mode: scenario == "normal" ? CanMode.Normal : CanMode.Silent), id);
                if (scenario != "verified" || probes != 2 || source.DeviceIdentity != id || connection.Configurations != 1)
                    throw new InvalidOperationException("Unverified port was opened.");
            }
            catch (AdapterIdentityException) when (scenario != "verified")
            {
                int expectedOpens = scenario == "swap" ? 1 : 0;
                if (connection.Configurations != 0 || connection.Opens != expectedOpens ||
                    connection.Disposals != expectedOpens)
                    throw new InvalidOperationException("Wrong device configured or its handle left open.");
            }
        }
    }
}
