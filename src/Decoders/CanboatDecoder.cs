using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using static Nmea.Diagnostics.Canboat;

namespace Nmea.Diagnostics;

/// <summary>Reads assembled payloads only. Match on every discriminator before publishing fields.
/// An unknown or ambiguous variant is still a complete message, but has no inferred measurements.</summary>
internal static class CanboatDecoder
{
    internal static SensorReading Decode(int pgn, ReadOnlySpan<byte> data, Catalog? catalog = null, int? destination = null)
    {
        catalog ??= Current;
        var variants = catalog.Variants(pgn);
        Definition? best = null;
        bool ambiguous = false, sizeMatch = false;
        foreach (var d in variants)
        {
            if (!d.Fits(data.Length)) continue;
            sizeMatch = true;
            if (!Matches(d, data)) continue;
            // Validated custom entries may refine a raw-only record with the same selectors.
            if (best == null || d.Matches.Length > best.Matches.Length ||
                d.Source=="Custom" && !best.Interpretable)
            {
                best = d;
                ambiguous = false;
            }
            else if (d.Matches.Length == best.Matches.Length) ambiguous = true;
        }
        if (best == null || ambiguous)
        {
            if (pgn is 61184 or 126720 && data.Length is 2 or 3 && data[0]==0x66 && (data[1]&0xE7)==0x81)
                throw new FormatException("Incomplete Victron register header.");
            if (!sizeMatch && variants.Length == 1 && variants[0].Matches.Length == 0)
                throw new FormatException($"Invalid length for PGN {pgn} ({data.Length} bytes).");
            return new(null, ambiguous ? "Ambiguous layout" : "Unmatched layout", []);
        }
        if (best.Id is "victronVeCanRegister" or "victronVeCanRegisterFast")
            return VictronDecoder.Decode(data, pgn==126720, destination) with { VictronRegister=data[2] | data[3]<<8 };
        return new Reader(best, data, variants.Length > 1, catalog).Read();
    }

    private static bool Matches(Definition d, ReadOnlySpan<byte> data)
    {
        foreach (var f in d.Matches)
            if (f.BitLength is < 1 or > 64 || f.BitOffset + f.BitLength > data.Length * 8 ||
                SensorDecoder.Bits(data, f.BitOffset, f.BitLength) != f.Match) return false;
        return true;
    }

    private ref struct Reader
    {
        private readonly Catalog catalog;
        private readonly Definition definition;
        private readonly ReadOnlySpan<byte> data;
        private readonly ulong[] raw;
        private readonly List<FieldValue> values;
        private readonly HashSet<string> keys = new(StringComparer.Ordinal);
        private readonly List<string> references = [];
        private int bit, target, targetOrder, dynamicBytes;
        private int? instance;
        private Field? dynamicType;
        private readonly bool marineVendor;
        private bool partial;
        private int Remaining => data.Length * 8 - bit;

        internal Reader(Definition d, ReadOnlySpan<byte> payload, bool distinguish, Catalog catalog)
        {
            this.catalog = catalog;
            definition = d;
            data = payload;
            values = new(d.Fields.Length);
            raw = new ulong[d.Fields.Length + 1]; // field orders are one-based
            marineVendor = d.Source == "CANboat" && MarineVendor.Uses(d.Description);
            if (d.Source == "Community") references.Add("Experimental · " + d.Description);
            else if (d.Source == "Custom") references.Add("Custom · " + d.Id);
            else if (distinguish || marineVendor) references.Add(d.Description);
            partial = Array.Exists(d.Missing, m => m is "Fields" or "FieldLengths" or "Resolution" or "MissingCompanyFields" or "Lookups");
        }

        internal SensorReading Read()
        {
            int order = 1;
            var d = definition;
            while (order <= d.Fields.Length)
            {
                if (order == d.RepeatingFieldSet1StartField)
                {
                    Repeat(order,d.RepeatingFieldSet1Size,d.RepeatingFieldSet1CountField,"",true);
                    order += d.RepeatingFieldSet1Size;
                }
                else if (order == d.RepeatingFieldSet2StartField)
                {
                    Repeat(order,d.RepeatingFieldSet2Size,d.RepeatingFieldSet2CountField,"",false);
                    order += d.RepeatingFieldSet2Size;
                }
                else
                {
                    // Older editions can omit the last fields at a defined minimum length.
                    if (Remaining == 0 && d.MinLength != null && d.Length != null) break;
                    ReadField(d.Fields[order++ - 1], "");
                }
            }
            if (Remaining >= 8 && d.PGN == 129540) throw Invalid("inconsistent satellite count");
            if (Remaining > 0 && d.Source == "Community") throw Invalid("unexpected trailing data");
            if (Remaining >= 8) partial = true;
            return new(instance, string.Join(" · ", references), values.ToArray()) { Partial = partial, Opaque = !d.Interpretable };
        }

        private FormatException Invalid(string why) => new($"PGN {definition.PGN} at bit {bit}: {why}.");

        private void Repeat(int first, int size, int countOrder, string parent, bool outer)
        {
            var d = definition;
            bool nested = outer && d.RepeatingFieldSet2Parent == 1;
            ulong count = countOrder == 0 ? 0 : raw[countOrder];
            if (countOrder != 0 && Remaining == 0 && (count == d.Fields[countOrder-1].UnknownValue ||
                count == d.Fields[countOrder-1].ReservedValue || count == d.Fields[countOrder-1].OutOfRangeValue)) return;
            if (count > 512) throw Invalid("invalid repeat count");
            for (int i = 0; countOrder == 0 ? Remaining > 0 : (ulong)i < count; i++)
            {
                int start = bit;
                string prefix = $"{parent}[{i+1}] ";
                if (d.PGN == 129540 && Remaining >= 96)
                {
                    // Keep the same satellite's history when the list is reordered.
                    byte prn = data[bit/8];
                    ulong system = (ulong)(data[bit/8+11] >> 4);
                    string name = Lookup("GNSS_SYSTEM",system) ?? $"System {system}";
                    if (prn < 253) prefix = $"{name} {prn} · ";
                }
                for (int j = first; j < first+size; j++)
                {
                    if (nested && j == d.RepeatingFieldSet2StartField)
                    {
                        Repeat(j,d.RepeatingFieldSet2Size,d.RepeatingFieldSet2CountField,prefix,false);
                        j += d.RepeatingFieldSet2Size-1;
                    }
                    else ReadField(d.Fields[j-1],prefix);
                }
                if (bit <= start) throw Invalid("empty repeating group");
            }
        }

        private void ReadField(Field field, string prefix)
        {
            if (field.Condition == "PGNIsProprietary" &&
                (target >> 8 & 255) is not (239 or 255)) return;
            var f = field;
            int width = f.BitLength;
            if (f.FieldType == "VARIABLE")
            {
                var targets = catalog.Variants(target);
                if (targets.Length != 1 || targetOrder <= 0 || targetOrder > targets[0].Fields.Length)
                    throw Invalid("unresolved referenced field");
                f = targets[0].Fields[targetOrder-1];
                width = f.BitLength;
                if (width == 0 || f.FieldType is "VARIABLE" or "DYNAMIC_FIELD_VALUE" or "INDIRECT_LOOKUP")
                    throw Invalid("unsupported referenced field");
            }
            if (f.FieldType == "DYNAMIC_FIELD_VALUE")
            {
                width = dynamicBytes > 0 ? dynamicBytes * 8 : dynamicType?.BitLength ?? 0;
                if (width <= 0) throw Invalid("unresolved dynamic length");
                f = dynamicType != null && dynamicType.BitLength == width ? dynamicType :
                    f with { FieldType = "BINARY" };
                dynamicType = null;
                dynamicBytes = 0;
            }
            if (f.BitLengthField > 0)
            {
                if (raw[f.BitLengthField] > (ulong)Remaining) throw Invalid("invalid binary length");
                width = (int)raw[f.BitLengthField];
            }
            if (f.FieldType is "STRING_LAU" or "STRING_LZ" && width == 0)
            {
                if (Remaining < 8 || bit % 8 != 0) throw Invalid("missing string length");
                width = (data[bit/8] + (f.FieldType == "STRING_LZ" ? 2 : 0)) * 8;
            }
            if (f.FieldType is "RESERVED" or "SPARE")
            {
                if (width > Remaining && definition.Length == data.Length) throw Invalid("short reserved field");
                bit += Math.Min(width, Remaining);
                return;
            }
            if (width > Remaining || width <= 0 && f.FieldType != "BINARY") throw Invalid($"truncated {f.Name}");
            int start = bit;
            bit += width;
            if (field.FieldType == "VARIABLE") bit = (bit+7) & ~7;
            if (f.FieldType == "BINARY" && definition.PGN == 65240 && f.Id == "uniqueNumber")
                f = f with { FieldType = "NUMBER" };
            if (f.FieldType == "BINARY")
            {
                partial = true;
                // Keep undetermined vendor data inspectable without guessing a physical value.
                if (definition.Source == "Community" && start % 8 == 0 && width % 8 == 0)
                    values.Add(new(prefix + f.Name + " (hex)",0,start,width,false,null,"",FieldValidity.Valid)
                    {
                        Meaning=Convert.ToHexString(data.Slice(start/8,width/8)), IsText=true
                    });
                return;
            }

            string key = prefix + f.Name;
            if (f.Id is "sid" or "sequenceId") return;
            if (values.Count >= 512) throw Invalid("too many fields");
            if (!keys.Add(key))
            {
                int n = 2;
                while (!keys.Add($"{key} ({n})")) n++;
                key += $" ({n})";
            }
            if (f.FieldType is "STRING_FIX" or "STRING_LAU" or "STRING_LZ" or "DECIMAL")
            {
                if (start % 8 != 0 || width % 8 != 0) throw Invalid("unaligned string");
                if (f.Encoding != null) { partial = true; return; }
                string? text = Text(f, data.Slice(start/8,width/8), raw);
                if (prefix == "" && f.PartOfPrimaryKey && !string.IsNullOrEmpty(text))
                    references.Add(f.Name + " " + text.Replace('|',' '));
                values.Add(new(key,0,start,width,false,null,"",string.IsNullOrEmpty(text)
                    ? FieldValidity.Unavailable : FieldValidity.Valid) { Meaning = text, IsText = true });
                return;
            }
            if (width > 64) throw Invalid("unsupported scalar width");
            ulong code = SensorDecoder.Bits(data, start, width);
            raw[field.Order] = code;
            switch (field.FieldType)
            {
                case "PGN": target = (int)code; break;
                case "FIELD_INDEX": targetOrder = (int)code; break;
                case "DYNAMIC_FIELD_KEY": dynamicType = Dynamic(field.LookupFieldTypeEnumeration!,code); break;
                case "DYNAMIC_FIELD_LENGTH":
                    dynamicBytes = (int)code - field.DynamicFieldLengthOverhead;
                    if (dynamicBytes <= 0) throw Invalid("invalid dynamic field size");
                    break;
            }
            if (field.Match != null) return;
            if (field.LookupIndirectEnumerationFieldOrder > field.Order)
            {
                // In the ISO NAME the device function precedes its device class.
                var selector = definition.Fields[field.LookupIndirectEnumerationFieldOrder-1];
                if (selector.BitOffset + selector.BitLength > data.Length*8) throw Invalid("missing selector");
                raw[selector.Order] = SensorDecoder.Bits(data, selector.BitOffset, selector.BitLength);
            }
            FieldValue value = Scalar(f,key,start,width,code,raw,catalog);
            if (prefix == "" && field.PartOfPrimaryKey)
            {
                if (instance == null && f.Id.EndsWith("instance",StringComparison.OrdinalIgnoreCase) && code <= 252)
                    instance = (int)code;
                else references.Add(f.Name + " " + (value.Meaning ?? code.ToString(CultureInfo.InvariantCulture)));
            }
            // Several layouts omit the module, page or output from primary key metadata.
            // Separate them before the stream cache can merge distinct reports.
            else if (prefix == "" && (marineVendor && MarineVendor.Selector(key) ||
                     MarineVendor.LightingSelector(definition.PGN,key)))
                references.Add(key + " " + code.ToString(CultureInfo.InvariantCulture));
            values.Add(value);
        }
    }

    private static FieldValue Scalar(Field f, string key, int bit, int width, ulong code, ulong[] raw, Catalog catalog)
    {
        bool signed = f.Signed && (f.Offset == 0 || f.SignedWithOffset);
        var validity = code == f.UnknownValue ? FieldValidity.Unavailable :
            code == f.OutOfRangeValue ? FieldValidity.Error :
            code == f.ReservedValue ? FieldValidity.Reserved : FieldValidity.Valid;
        double number = signed ? (long)(code << (64-width)) >> (64-width) : (double)code;
        number = number * f.Resolution + f.Offset;
        if (f.FieldType == "FLOAT")
        {
            number = BitConverter.UInt32BitsToSingle((uint)code);
            if (!double.IsFinite(number)) validity = FieldValidity.Unavailable;
        }
        // Decimal scales in the generated metadata can round by a few ULP at the limits.
        double tolerance = 1e-12 * Math.Max(1,Math.Abs(number));
        if (validity == FieldValidity.Valid && (number < f.RangeMin - tolerance || number > f.RangeMax + tolerance))
            validity = FieldValidity.Unknown;
        string? meaning = null;
        if (validity == FieldValidity.Valid)
        {
            meaning = f.FieldType switch
            {
                "LOOKUP" when f.Labels != null => f.Labels.GetValueOrDefault(code),
                "LOOKUP" when f.LookupEnumeration != null => Lookup(f.LookupEnumeration,code),
                "INDIRECT_LOOKUP" when f.LookupIndirectEnumeration != null =>
                    Indirect(f.LookupIndirectEnumeration,raw[f.LookupIndirectEnumerationFieldOrder],code),
                "BITLOOKUP" when f.LookupBitEnumeration != null => Flags(f.LookupBitEnumeration,code),
                "DYNAMIC_FIELD_KEY" when f.LookupFieldTypeEnumeration != null => Dynamic(f.LookupFieldTypeEnumeration,code)?.Name,
                "DATE" => DateTime.UnixEpoch.AddDays(number).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
                "TIME" when number < 86400 => TimeSpan.FromSeconds(number).ToString(@"hh\:mm\:ss\.ffff",CultureInfo.InvariantCulture),
                "ISO_NAME" => $"0x{code:X16}",
                "MMSI" => code.ToString("D9",CultureInfo.InvariantCulture),
                "PGN" when PgnCatalog.Name((int)code,catalog) is { Length: >0 } label => $"{code} · {label}",
                _ when width > 53 && !signed && f.Resolution == 1 => code.ToString(CultureInfo.InvariantCulture),
                _ => null
            };
            if (f.LookupEnumeration == "OFF_ON" && meaning == "Error") validity = FieldValidity.Error;
        }
        return new(key,code,bit,width,signed,validity == FieldValidity.Valid ? number : null,
            f.Unit == "deg" ? "°" : f.Unit,validity) { Meaning = meaning };
    }

    private static readonly UTF8Encoding Utf8 = new(false,true);
    private static readonly UnicodeEncoding Utf16 = new(false,false,true);
    private static string? Text(Field f, ReadOnlySpan<byte> bytes, ulong[] raw)
    {
        if (f.FieldType == "DECIMAL")
        {
            var digits = new StringBuilder();
            foreach (byte pair in bytes)
            {
                if (pair > 99) return null;
                digits.Append(pair.ToString("D2",CultureInfo.InvariantCulture));
            }
            if (digits[^1] == '0' && (f.TrailingZeroIsDigitField == 0 ||
                raw[f.TrailingZeroIsDigitField] != f.TrailingZeroIsDigitValue)) digits.Length--;
            return digits.ToString();
        }
        bool unicode = false;
        if (f.FieldType == "STRING_LAU")
        {
            if (bytes.Length < 2 || bytes[1] > 1) throw new FormatException("Invalid LAU string header.");
            unicode = bytes[1] == 0;
            bytes = bytes[2..];
        }
        if (f.FieldType == "STRING_LZ")
        {
            if (bytes[0]+2 > bytes.Length || bytes[bytes[0]+1] != 0) throw new FormatException("Invalid LZ terminator.");
            bytes = bytes.Slice(1,bytes[0]);
        }
        string text;
        if (unicode) text = Utf16.GetString(bytes);
        else
        {
            int stop = bytes.IndexOfAny((byte)0,(byte)255);
            if (stop >= 0) bytes = bytes[..stop];
            try { text = Utf8.GetString(bytes); }
            catch (DecoderFallbackException) { text = Encoding.Latin1.GetString(bytes); }
        }
        return text.TrimEnd('\0',' ','@').Replace('\r',' ').Replace('\n',' ').Replace('\0',' ');
    }
}
