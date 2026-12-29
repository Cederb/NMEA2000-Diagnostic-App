using System;
using System.Collections.Generic;

namespace Nmea.Diagnostics;

internal sealed record WorkshopCheck(string Test,string Outcome,string Evidence,DateTime Utc,bool Simulated);

internal sealed partial class MarineCentre
{
    readonly List<WorkshopCheck> serviceChecks=[];
    internal void RecordCheck(string test,string outcome,string evidence,DateTime utc,bool simulated)
    {
        if(serviceChecks.Count>=256)serviceChecks.RemoveAt(0);
        serviceChecks.Add(new(test,outcome,evidence,utc,simulated));
    }
}
