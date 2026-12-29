using System;
using System.Collections.Generic;
using System.Linq;

namespace Nmea.Diagnostics;

internal sealed class Binding(long epoch, int address, Frame first)
{
    internal int? Address = address;
    internal long Epoch = epoch;
    internal long Frames, Claims;
    internal readonly DateTime First = first.Utc;
    internal DateTime Last = first.Utc;
    internal DateTime? LastClaim;
    internal long Ticks = first.Ticks;
    internal long? ClaimTicks;
    internal int LastPgn;
    internal AddressClaim? Identity;
    internal string Model = "", Firmware = "", Serial = "", Installation = "";
    internal Dictionary<int,int>? VictronChannelTypes;
    internal readonly List<int> History = [address];
    internal readonly HashSet<int> Observed = [];
    internal int[] AdvertisedTx = [], AdvertisedRx = [];

    internal void Update(Management management)
    {
        switch (management)
        {
            case Product p:
                if (p.Model.Length > 0) Model = p.Model;
                if (p.Serial.Length > 0) Serial = p.Serial;
                if (p.Firmware.Length > 0) Firmware = p.Firmware;
                break;
            case Configuration c when c.Installation.Length > 0: Installation = c.Installation; break;
            case Advertisement a when a.Transmit: AdvertisedTx = a.Pgns; break;
            case Advertisement a: AdvertisedRx = a.Pgns; break;
        }
    }

    internal DeviceSnapshot View(long now, double msPerTick, int inactive, bool connected)
    {
        var id = Identity;
        double age = (now - Ticks) * msPerTick;
        return new(Address, Epoch, id?.Hex ?? "", id == null ? "" : PgnCatalog.Manufacturer(id.Manufacturer),
            id?.Manufacturer, id == null ? "" : PgnCatalog.Class(id.Class),
            id == null ? "" : PgnCatalog.Function(id.Class, id.Function),
            id?.DeviceInstance, id?.FunctionInstance, id?.SystemInstance, id?.Industry, id?.Arbitrary, id?.Unique,
            Model, Serial, Firmware, Installation, Claims, First, Last, LastClaim, age, (now - ClaimTicks)*msPerTick,
            connected && Address != null && age < inactive, History.ToArray(), Observed.Order().ToArray(),
            AdvertisedTx.ToArray(), AdvertisedRx.ToArray());
    }
}

internal sealed class DeviceRegistry(Action<int, long> retire, Action<Frame, string, string> eventSink)
{
    private readonly Dictionary<int, Binding> addresses = [];
    private readonly Dictionary<ulong, Binding> names = [];
    private long epoch;

    internal long Epoch(int address) => addresses.TryGetValue(address, out var current) ? current.Epoch : 0;

    internal Binding? Current(int source,long epoch) =>
        addresses.TryGetValue(source,out var binding) && binding.Epoch==epoch ? binding : null;

    internal void ForgetChannelTypes()
    {
        foreach (var binding in addresses.Values) binding.VictronChannelTypes=null;
    }

    internal void Metadata(int source, long epoch, Management management)
    {
        if (addresses.TryGetValue(source, out var current) && current.Epoch == epoch)
            current.Update(management);
    }

    internal void Clear()
    {
        addresses.Clear();
        names.Clear();
        epoch = 0;
    }

    private void Retire(Binding owner)
    {
        int address = owner.Address!.Value;
        retire(address, owner.Epoch);
        addresses.Remove(address);
        owner.Address = null;
        owner.VictronChannelTypes = null;
    }

    internal Binding Traffic(Frame f, AddressClaim? claim, long staleTicks)
    {
        int address = f.Header!.Source;
        addresses.TryGetValue(address, out var owner);
        string? change = null;
        bool active = false;
        if (claim != null)
        {
            if (owner is { Identity: null } && f.Ticks - owner.Ticks >= staleTicks)
            {
                Retire(owner);
                owner = null;
            }
            if (owner?.Identity is { } previous && previous.Name != claim.Name)
            {
                active = f.Ticks - owner.Ticks < staleTicks;
                Retire(owner);
                change = $"Source {address} changed from {previous.Hex} to {claim.Hex}.";
                owner = null;
            }
            if (names.TryGetValue(claim.Name, out var known) && known != owner)
            {
                if (owner != null) Retire(owner);
                if (known.Address != null) Retire(known);
                int old = known.History[^1];
                known.History.Add(address);
                if (known.History.Count > 32) known.History.RemoveAt(0);
                known.Epoch = ++epoch;
                known.Address = address;
                known.Frames = 0;
                addresses[address] = owner = known;
                eventSink(f, "AddressMove", $"{claim.Hex} moved from {old} to {address}.");
            }
        }
        owner ??= addresses[address] = new(++epoch, address, f);
        if (change != null) eventSink(f, active ? "PossibleConflict" : "AddressReuse", change);
        owner.Frames++;
        owner.Ticks = f.Ticks;
        owner.Last = f.Utc;
        owner.LastPgn = f.Header.Pgn;
        if (owner.Observed.Count < 512) owner.Observed.Add(owner.LastPgn);
        else if (!owner.Observed.Contains(owner.LastPgn)) eventSink(f, "ObservedLimit", $"PGN list full at {address}.");
        if (claim != null)
        {
            owner.Identity = claim;
            owner.Claims++;
            owner.LastClaim = f.Utc;
            owner.ClaimTicks = f.Ticks;
            names[claim.Name] = owner;
            if (names.Count > 512)
            {
                var old = names.Where(x => x.Value.Address == null).MinBy(x => x.Value.Ticks);
                names.Remove(old.Key);
                eventSink(f, "IdentityEvicted", $"Expired {old.Value.Identity!.Hex} from retired identity history.");
            }
        }
        return owner;
    }

    internal DeviceSnapshot[] Devices(long now, double msPerTick, int inactive, bool connected) =>
        addresses.Values.Concat(names.Values.Where(x => x.Address == null))
            .OrderBy(x => x.Address ?? 256).Select(x => x.View(now, msPerTick, inactive, connected)).ToArray();

    internal SourceSnapshot[] Sources(long now, double msPerTick, int inactive, bool connected) =>
        addresses.Values.OrderBy(x => x.Address).Select(x => new SourceSnapshot(x.Address!.Value, x.Frames,
            x.LastPgn, x.Last, (now - x.Ticks) * msPerTick, connected && (now - x.Ticks) * msPerTick < inactive,
            x.Identity?.Hex ?? "", x.Epoch)).ToArray();
}
