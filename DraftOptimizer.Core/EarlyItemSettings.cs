using System.Globalization;
using System.Text.Json;

namespace DraftOptimizer.Core;

public sealed record EarlyItemFilter(double PickPercent = 5, int MinimumGames = 200)
{
    public int RequiredGames(int championGames) => (int)Math.Max(MinimumGames,
        Math.Ceiling(Math.Max(0, championGames) * (PickPercent / 100)));

    public void Validate()
    {
        if (!double.IsFinite(PickPercent) || PickPercent is < 0 or > 100 || MinimumGames < 1)
            throw new ArgumentOutOfRangeException(nameof(PickPercent), "Early items: porcentaje entre 0 y 100 y mínimo de partidas positivo.");
    }
}

public static class EarlyItemSettings
{
    private static EarlyItemFilter _current = new();
    public static EarlyItemFilter Current => Volatile.Read(ref _current);
    public static bool Configure(EarlyItemFilter settings)
    {
        settings.Validate();
        return Interlocked.Exchange(ref _current, settings) != settings;
    }

    // Missing fields preserve the last valid values for existing Firestore documents.
    public static EarlyItemFilter ReadFirestore(JsonElement fields, EarlyItemFilter previous)
    {
        double Number(string key, double fallback)
        {
            if (!fields.TryGetProperty(key, out var field)) return fallback;
            return field.TryGetProperty("doubleValue", out var number) ? number.GetDouble()
                : double.Parse(field.GetProperty("integerValue").GetString()!, CultureInfo.InvariantCulture);
        }
        var percent = Number("earlyItemPickPercent", previous.PickPercent);
        var minimum = Number("earlyItemMinimumGames", previous.MinimumGames);
        if (!double.IsFinite(minimum) || minimum < 1 || minimum > int.MaxValue || minimum != Math.Truncate(minimum))
            throw new ArgumentOutOfRangeException(nameof(minimum));
        var settings = new EarlyItemFilter(percent, (int)minimum);
        settings.Validate();
        return settings;
    }
}
