using System;

namespace Nmea.Diagnostics;

// Hardware settings are independent of the selected application protocol. The
// width is the adapter request, never a substitute for the actual per-frame IDE.
public sealed record CanBus(int Kbps, bool Extended)
{
    public int? DataKbps { get; init; }
    public static ReadOnlySpan<int> Rates => [125, 250, 500, 1000];
}

public sealed record CanSettings(CanBus Bus, string Profile, uint? Address = null)
{
    public void Validate()
    {
        if (Bus == null || Bus.DataKbps != null && (Profile != "raw" || Bus.DataKbps is not (2000 or 5000)) ||
            !CanBus.Rates.Contains(Bus.Kbps) || Address > 0x1FFFFFFF ||
            string.IsNullOrEmpty(Profile) || Profile.Length > 48 ||
            !System.Text.RegularExpressions.Regex.IsMatch(Profile, @"\A[a-z][a-z0-9-]*\z"))
            throw new ArgumentException("Invalid CAN configuration.");
    }
}
