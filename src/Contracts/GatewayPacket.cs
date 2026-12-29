using System;
using System.Text.Json.Serialization;

namespace Nmea.Diagnostics;

public sealed partial record MarinePacket
{
    // Gateway clock is a time of day, not an absolute UTC. Keep both time bases.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? ArrivalUtc {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? ClockNote {get;init;}
}
