using System;
using System.Linq;

namespace Nmea.Diagnostics;

public static class ContractTests
{
    public static void Run()
    {
        Guid session = Guid.NewGuid();
        var context = new AdapterContext("TEST");
        byte[] source = { 1, 2, 3, 4, 5, 6, 7, 8 };
        var first = new Frame(session, 1, DateTime.UnixEpoch, 0, context, 0x18EEFF20, true, false, 8, source);
        source[0] = 9;
        var second = new Frame(session, 2, DateTime.UnixEpoch, 1000, context with { Mode = CanMode.Normal },
            0x18EEFF21, true, false, 8, source);
        if (!first.Data.SequenceEqual(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }) ||
            second.Data[0] != 9 || first.Header != new Header(6, 60928, 32, 255) ||
            second.Header?.Source != 33 || second.Sequence != first.Sequence + 1 ||
            first.Context.Mode != CanMode.Silent || second.Context.Mode != CanMode.Normal)
            throw new InvalidOperationException("Frame ownership or addressing failed.");
        if (Header.Decode(0x09F1120F, true) != new Header(2, 127250, 15, null) ||
            Header.Decode(0x123, false) != null)
            throw new InvalidOperationException("PDU2 or standard addressing failed.");
        try
        {
            _ = new Frame(session, 3, DateTime.UnixEpoch, 1001, context, 0x38EEFF20, true, false, 8, source);
            throw new InvalidOperationException("Invalid CAN identifier accepted.");
        }
        catch (ArgumentOutOfRangeException) { }
    }
}
