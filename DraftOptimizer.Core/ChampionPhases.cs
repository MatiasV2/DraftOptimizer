namespace DraftOptimizer.Core;

[Flags]
public enum ChampionPhase { None = 0, Early = 1, Mid = 2, Late = 4 }
public sealed record PhaseSample(int Wins, int Games)
{
    public double Rate => 100.0 * Wins / Games;
    public bool Valid => Games >= 0 && Wins >= 0 && Wins <= Games;
}
public sealed record PhaseEntry(int ChampionId, Role Role, PhaseSample? Early, PhaseSample? Mid, PhaseSample? Late);
public sealed record PhaseDataset(string Patch, string Source, string Tier, string Region, List<PhaseEntry> Champions)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Patch) || string.IsNullOrWhiteSpace(Source) || string.IsNullOrWhiteSpace(Tier) || string.IsNullOrWhiteSpace(Region) || Champions == null)
            throw new InvalidDataException("Faltan metadatos o campeones en el archivo de fases.");
        if (Champions.Any(c => c == null || c.ChampionId <= 0 || !Enum.IsDefined(c.Role) || new[] { c.Early, c.Mid, c.Late }.Any(s => s != null && !s.Valid)) ||
            Champions.GroupBy(c => (c.ChampionId, c.Role)).Any(g => g.Count() > 1))
            throw new InvalidDataException("Hay muestras inválidas o campeones repetidos para la misma posición.");
    }
}
public sealed record PhaseClassification(ChampionPhase Phases, string Strength, double Spread);
public static class ChampionPhaseClassifier
{
    public const int MinimumGames = 100;
    public static PhaseClassification? Classify(PhaseEntry entry)
    {
        PhaseSample?[] samples = [entry.Early, entry.Mid, entry.Late];
        if (samples.Any(s => s == null || s.Games < MinimumGames)) return null;
        var rates = samples.Select(s => s!.Rate).ToArray();
        double max = rates.Max(), min = rates.Min();
        var phases = ChampionPhase.None;
        if (max - min >= 2)
            for (int i = 0; i < rates.Length; i++)
                if (max - rates[i] <= 1) phases |= (ChampionPhase)(1 << i);
        var total = samples.Sum(s => s!.Games);
        double overall = 100.0 * samples.Sum(s => s!.Wins) / total;
        return new(phases, overall < 48 ? "Débil" : overall > 52 ? "Fuerte" : "Equilibrado", max - min);
    }
}
