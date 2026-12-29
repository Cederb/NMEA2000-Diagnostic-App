using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Nmea.Diagnostics;

public sealed record LogRow(long Number, long Ticks, Frame? Frame, string? Warning, bool Gap);
public sealed record LogInfo(string Path, long Count, long Duration, DateTime StartUtc,
    int WarningCount, IReadOnlyList<string> Warnings)
{
    // Range exports and rotated segments retain their original elapsed timestamps.
    public CanSettings? RecordedCan { get; init; }
    public bool ContainsDemo { get; init; }
    public long FirstTicks { get; init; }
    public double Seconds => (double)Duration / TimeSpan.TicksPerSecond;
}

// Each pass is streaming, with a bound on record length including multiline quoted fields.
public static class TrafficLog
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static readonly string[] TimestampFormats =
    [
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", "yyyy-MM-dd'T'HH:mm:ss'Z'",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", "yyyy-MM-dd'T'HH:mm:sszzz"
    ];
    static readonly string[] Required = ["timestamp_utc","elapsed_seconds","adapter_port","serial_baud",
        "mode","can_id","frame_type","remote","dlc","data"];

    public static LogInfo Inspect(string path, CancellationToken token = default, bool strict = false)
    {
        long frames = 0, duration = 0, firstTicks = 0;
        var start = DateTime.UnixEpoch;
        CanSettings? recorded = null;
        bool demo=false;
        int errors = 0;
        var examples = new List<string>();
        foreach (var row in Read(path, Guid.Empty, token))
        {
            if (row.Warning is { } warning)
            {
                if (strict) throw new InvalidDataException(warning);
                if (errors++ < 10) examples.Add(warning);
            }
            if (row.Frame is not { } f) continue;
            demo |= f.Context.Port is "DEMO" or "SYNTHETIC";
            if (frames++ == 0)
            {
                recorded = f.Context.Can;
                firstTicks = row.Ticks;
                start = f.Utc.AddTicks(-firstTicks);
            }
            if (recorded != f.Context.Can) throw new InvalidDataException("Mixed CAN profiles in one log.");
            duration = row.Ticks;
        }
        return new(Path.GetFullPath(path),frames,duration,start,errors,examples)
            { FirstTicks = firstTicks, RecordedCan = recorded, ContainsDemo=demo };
    }

    public static IEnumerable<LogRow> Read(string path, Guid session, CancellationToken token = default)
    {
        using var file = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan);
        using var reader = new StreamReader(file,new UTF8Encoding(false,true),true,65536);
        var columns = Record(reader) ?? throw new InvalidDataException("A CSV header is required.");
        var index = new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        for (int i=0; i<columns.Length; i++)
            if (!index.TryAdd(columns[i].Trim(),i)) throw new InvalidDataException("Duplicate CSV column.");
        foreach (var name in Required)
            if (!index.ContainsKey(name)) throw new InvalidDataException("Missing column " + name);
        string[] canColumns = ["can_profile","can_kbps","can_width","can_address"];
        bool hasCan = canColumns.Any(index.ContainsKey);
        if (hasCan && !canColumns.All(index.ContainsKey)) throw new InvalidDataException("Missing CAN settings columns.");
        string[] fdColumns = ["can_data_kbps","can_fd","can_brs","can_esi"];
        bool hasFd = fdColumns.Any(index.ContainsKey);
        if (hasFd && (!hasCan || !fdColumns.All(index.ContainsKey))) throw new InvalidDataException("Incomplete CAN FD settings.");
        long number = 1, ticks = 0, sequence = 0, latestSafeTick = DateTime.MaxValue.Ticks;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            number++;
            string[]? fields = null;
            string? problem = null;
            try { fields = Record(reader); }
            catch (InvalidDataException ex) { problem = ex.Message; }
            if (fields == null)
            {
                if (problem != null) yield return new(number,ticks,null,$"Row {number} · {problem} Reading stopped.",true);
                yield break;
            }
            Frame? frame = null;
            bool lost = false;
            try
            {
                if (fields.Length != columns.Length) throw new FormatException("Unexpected column count.");
                string Get(string key) => fields[index[key]];
                decimal elapsed = decimal.Parse(Get("elapsed_seconds"),NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,Inv);
                if (elapsed < 0 || elapsed > 316224000m)
                    throw new FormatException("Elapsed time outside the supported range.");
                long next = (long)decimal.Round(elapsed * TimeSpan.TicksPerSecond,0);
                if (next < ticks) problem = "Backwards time clamped to preserve arrival order.";
                next = Math.Max(next,ticks);
                // Never fill in missing dates from the computer's current day. The virtual
                // clock starts at the first valid UTC time minus its original elapsed offset.
                if (!DateTimeOffset.TryParseExact(Get("timestamp_utc"),TimestampFormats,Inv,
                    DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out var stamp)
                    || stamp.UtcTicks < next || next > latestSafeTick)
                    throw new FormatException("Invalid UTC timestamp or virtual clock overflow.");
                bool ext = Get("frame_type") switch { "extended" => true, "standard" => false, _ => throw new FormatException("Unknown frame type.") };
                bool rtr = Get("remote") switch { "1" => true, "0" => false, _ => throw new FormatException("Invalid remote flag.") };
                string idText = Get("can_id");
                uint id = uint.Parse(idText.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? idText.AsSpan(2) : idText.AsSpan(),NumberStyles.AllowHexSpecifier,Inv);
                int dlc = int.Parse(Get("dlc"),Inv);
                var hex = Get("data").Replace(" ","",StringComparison.Ordinal);
                if (hex.Length > (hasFd ? 128 : 16)) throw new FormatException("Oversized CAN payload.");
                CanFrameFlags Bit(string name, CanFrameFlags flag) => Get(name) switch
                { "0" => CanFrameFlags.None, "1" => flag, _ => throw new FormatException("Invalid CAN FD flag.") };
                var flags = hasFd ? Bit("can_fd",CanFrameFlags.Fd) | Bit("can_brs",CanFrameFlags.BitRateSwitch) |
                    Bit("can_esi",CanFrameFlags.ErrorStateIndicator) : CanFrameFlags.None;
                var data = Convert.FromHexString(hex);
                var mode = Get("mode") switch { "Silent"=>CanMode.Silent,"Normal"=>CanMode.Normal,"Gateway"=>CanMode.Gateway,_=>throw new FormatException("Unknown logged mode.") };
                var context = new AdapterContext(Get("adapter_port"),int.Parse(Get("serial_baud"),Inv),mode);
                if (hasCan)
                {
                    bool width = Get("can_width") switch { "11" => false, "29" => true, _ => throw new FormatException() };
                    var can = new CanSettings(new(int.Parse(Get("can_kbps"),Inv),width), Get("can_profile"),
                        Get("can_address") == "" ? null : uint.Parse(Get("can_address"),NumberStyles.HexNumber,Inv));
                    if (hasFd) can=can with { Bus=can.Bus with {DataKbps=int.Parse(Get("can_data_kbps"),Inv)} };
                    can.Validate();
                    context = context with { Can = can };
                }
                frame = new Frame(session,sequence+1,stamp.UtcDateTime,next,context,id,ext,rtr,dlc,data,flags);
                if (sequence == 0) latestSafeTick = DateTime.MaxValue.Ticks - (stamp.UtcTicks - next);
                ticks = next;
                sequence++;
                var h = frame.Header;
                bool Different(string key,string? expected) => index.TryGetValue(key,out int k) && fields[k] != (expected ?? "");
                if (Different("pgn",h?.Pgn.ToString(Inv)) || Different("source",h?.Source.ToString(Inv)) ||
                    Different("priority",h?.Priority.ToString(Inv)) || Different("destination",h == null ? "" : h.Destination?.ToString(Inv) ?? "global"))
                    problem = "Derived fields differ from the raw CAN identifier. Raw identifier used.";
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or OverflowException)
            {
                lost = true;
                problem = "Invalid frame or timing data. Row skipped.";
            }
            yield return new(number,ticks,frame,problem == null ? null : $"Row {number} · {problem}",lost);
        }
    }

    static string[]? Record(TextReader reader)
    {
        var fields = new List<string>(15);
        var text = new StringBuilder();
        bool quoted = false, closed = false;
        for (int size=0; size<65536; size++)
        {
            var c = reader.Read();
            if (c < 0)
            {
                if (quoted) throw new InvalidDataException("Truncated quoted field.");
                if (size == 0) return null;
                fields.Add(text.ToString());
                return fields.ToArray();
            }
            if (quoted)
            {
                if (c != '"') text.Append((char)c);
                else if (reader.Peek() == '"') { reader.Read(); text.Append('"'); size++; }
                else { quoted = false; closed = true; }
                continue;
            }
            if (c is ',' or '\r' or '\n')
            {
                fields.Add(text.ToString());
                if (c != ',')
                {
                    if (c == '\r' && reader.Peek() == '\n') reader.Read();
                    return fields.ToArray();
                }
                if (fields.Count >= 128) throw new InvalidDataException("Too many CSV fields.");
                text.Clear();
                closed = false;
            }
            else if (closed) throw new InvalidDataException("Unexpected text after a closing quote.");
            else if (c == '"')
            {
                if (text.Length != 0) throw new InvalidDataException("Ambiguous quoting.");
                quoted = true;
            }
            else text.Append((char)c);
        }
        throw new InvalidDataException("CSV record exceeds 64 KiB.");
    }
}
