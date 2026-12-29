using System;
using System.Threading;

namespace Nmea.Diagnostics;

// Only a local review can open an output. A delegated session retains that
// same handle for the duration of a bounded set of exchanges.
internal interface IOutputPort : IDisposable
{
    void Open(InputOptions target,CancellationToken cancel);
    void Send(MarinePacket packet,CancellationToken cancel);
}

internal interface IExchangePort : IOutputPort
{
    // Attach before Open. Only the driver thread produces observations.
    void Observe(OutputInbox inbox);
    bool Poll(CancellationToken cancel);
}
