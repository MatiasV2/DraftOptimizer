namespace DraftOptimizer.Core;

public sealed record DraftComputationResult(List<Suggestion> Suggestions, DraftComposition? Composition, DraftAnalysisResult? Analysis)
{
    public IReadOnlyDictionary<int, ConfidencePlacement> Placements { get; init; } =
        new Dictionary<int, ConfidencePlacement>();
}

public static class DraftComputation
{
    // Capture leases before scheduling: replacing the catalogue cannot dispose a worker's JSON.
    public static async Task<DraftComputationResult> CalculateAsync(Dataset data, Dataset? context, Role role,
        DraftSession? snapshot, HashSet<int>? pickable, bool includeLocalSelection, bool summary, CancellationToken ct, bool calculateSuggestions = true, bool directMatchup = false)
    {
        using var dataLease = data.Retain();
        using var contextLease = context?.Retain();
        return await Task.Run(() =>
        {
            List<Suggestion> suggestions = calculateSuggestions ? data.Suggest(role, snapshot, context, pickable, includeLocalSelection, ct, directMatchup) : [];
            ct.ThrowIfCancellationRequested();
            var composition = summary && snapshot != null ? DraftRoleInference.Infer(data, context, snapshot) : null;
            var analysis = composition != null && context != null && snapshot!.HasCompositionPicks
                ? new DraftAnalyzer(data, context).Analyze(composition.Allies, composition.Enemies) : null;
            ct.ThrowIfCancellationRequested();
            var result = new DraftComputationResult(suggestions, composition, analysis);
            if (!calculateSuggestions) return result;
            var placements = snapshot?.HasCompositionPicks == true
                ? ConfidencePlacement.RankSuggestions(suggestions)
                : data.GlobalConfidenceByRole(role, ct);
            return result with { Placements = placements };
        }, ct).ConfigureAwait(false);
    }
}

