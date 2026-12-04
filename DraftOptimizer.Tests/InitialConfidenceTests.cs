using DraftOptimizer;
using DraftOptimizer.Core;

static class InitialConfidenceTests
{
    public static void Run(Action<bool, string> check)
    {
        using var data = new Dataset("""
        {"version":"16.22.1","date":"test","championData":{
          "103":{"id":"Ahri","name":"Ahri","statsByRole":{"0":{"games":300,"wins":180,"matchup":{},"synergy":{}},"2":{"games":200,"wins":100,"matchup":{},"synergy":{}}}},
          "238":{"id":"Zed","name":"Zed","statsByRole":{"0":{"games":10000,"wins":5400,"matchup":{},"synergy":{}},"2":{"games":0,"wins":0,"matchup":{},"synergy":{}}}}
        }}
        """);
        var empty = new DraftSession { LocalPlayerCellId = 2, MyTeam = [new() { CellId = 2, AssignedPosition = "middle" }], Actions = [[new() { ActorCellId = 2, Id = 9, Type = "pick", IsInProgress = true }]] };
        var global = data.Suggest(Role.Middle, empty, data, [103, 238], false);
        var ahri = global.Single(s => s.Champion.Id == 103);
        check(ahri.Games == 200 && Math.Abs(ahri.BaseWinrate - .5) < 1e-12, "Confianza inicial usa solo victorias y partidas del rol seleccionado");
        check(Math.Abs(ahri.Score - 100 * WinrateConfidence.Wilson99(100, 200).Lower) < 1e-10, "Puntaje inicial usa Wilson con victorias y partidas totales, no promedio de winrates");
        check(global.Count == 1 && global[0].Champion.Id == 103, "Partidas de otro rol no habilitan un campeón sin muestra en el rol seleccionado");
        check(global.All(s => s.UsesGlobalConfidence && s.HasConfidence && s.DraftAnalysis == null), "Draft vacío usa modo global incluso con dataset de contexto cargado");
        var top = data.Suggest(Role.Top, empty, data, [103, 238], false);
        check(top.Single(s => s.Champion.Id == 103).Games == 300 && Math.Abs(top.Single(s => s.Champion.Id == 103).Score - 100 * WinrateConfidence.Wilson99(180, 300).Lower) < 1e-10 && top.Single(s => s.Champion.Id == 238).Games == 10000, "Cambiar de rol invalida la caché y usa exclusivamente la muestra de ese rol");
        var ranked = ConfidencePlacement.RankSuggestions(top);
        check(ranked[top[0].Champion.Id] is { Rank: 1, ColorPosition: 0, Total: 2 } &&
            ranked[top[1].Champion.Id] is { Rank: 2, ColorPosition: 1 },
            "El color recorre la escala completa de mayor a menor confianza global");
        var tied = ConfidencePlacement.RankSuggestions([top[0], top[1] with { Score = top[0].Score }]);
        check(tied[top[0].Champion.Id] == tied[top[1].Champion.Id], "Un empate de confianza conserva puesto y color");
        var filtered = DraftComputation.CalculateAsync(data, null, Role.Top, empty, [top[1].Champion.Id], false, false, default)
            .GetAwaiter().GetResult();
        check(filtered.Suggestions.Count == 1 && filtered.Placements[top[1].Champion.Id] == ranked[top[1].Champion.Id],
            "La disponibilidad no convierte al único campeón visible en el primero del ranking global");
        var noClient = data.Suggest(Role.Middle, null, null);
        check(noClient.Select(s => s.Score).SequenceEqual(global.Select(s => s.Score)), "Sin cliente se muestra el mismo orden inicial de confianza global");
        var row = new ChampionListItem(ahri.Champion); row.Update(ahri.Champion, Role.Middle, false, true, ahri, true);
        row.SetConfidencePlacement(ranked[top[0].Champion.Id]);
        check(row.ConfidenceRank == "#1" && row.ConfidenceColor == "#46D49B", "El primer retrato muestra un indicador verde");
        row.SetConfidencePlacement(ranked[top[1].Champion.Id]);
        check(row.ConfidenceRank == "#2" && row.ConfidenceColor == "#F27179", "El último retrato muestra un indicador rojo");
        row.SetConfidencePlacement(null);
        check(row.ConfidenceRank == "—" && row.ConfidenceColor == "#A6B5C9", "Sin datos de confianza el indicador es neutro");
        check(row.Label.Split('\n')[0] == $"WR {ahri.BaseWinrate:P1} · {ahri.Games:N0} partidas · confianza {ahri.Score:F1}", "La fila muestra WR, partidas y confianza con etiquetas cortas");
        empty.Actions[0][0].ChampionId = 103; empty.MyTeam[0].ChampionId = 103;
        check(data.Suggest(Role.Middle, empty, data, [103], false).Single().UsesGlobalConfidence, "La preselección local del primer turno no crea una composición ficticia");
        empty.TheirTeam.Add(new() { CellId = 5, ChampionId = 238, AssignedPosition = "top" });
        var contextual = data.Suggest(Role.Middle, empty, data, [103], false).Single();
        check(contextual.HasDraftConfidence && !contextual.UsesGlobalConfidence && contextual.Games == 200, "Primer rival activa confianza del draft usando estadísticas de la posición seleccionada");
        var weakerDraft = contextual with { Champion = top.Single(s => s.Champion.Id == 238).Champion, BaseWinrate = .90, Score = contextual.Score - 1 };
        var placements = ConfidencePlacement.RankSuggestions([contextual, weakerDraft]);
        row.Update(ahri.Champion, Role.Middle, false, true, contextual, true);
        row.SetConfidencePlacement(placements[103]);
        check(placements[238] is { Rank: 2, ColorPosition: 1 } && row.ConfidenceRank == "#1" &&
            row.ConfidenceColor == "#46D49B" && row.ConfidenceTooltip.Contains("Confianza del draft"),
            "El puesto y el color del retrato siguen el puntaje del draft aunque el otro campeón tenga más WR base");
        var draftWork = DraftComputation.CalculateAsync(data, data, Role.Middle, empty, [103], false, false, default)
            .GetAwaiter().GetResult();
        check(draftWork.Placements[103].Score == contextual.Score && draftWork.Placements[103].Score != ahri.Score,
            "Al aparecer picks, el cálculo publica el puntaje contextual para el retrato");
        var missingWork = DraftComputation.CalculateAsync(data, null, Role.Middle, empty, [103], false, false, default)
            .GetAwaiter().GetResult();
        check(missingWork.Placements.Count == 0, "Sin confianza contextual, el retrato queda sin puesto");
        var missing = data.Suggest(Role.Middle, empty, null, [103], false).Single();
        check(!missing.HasConfidence && !missing.UsesGlobalConfidence, "Picks existentes sin contexto no reciben un puntaje global engañoso");
        empty.TheirTeam.Clear();
        check(data.Suggest(Role.Middle, empty, null, [103], false).Single().UsesGlobalConfidence, "Eliminar el último rival invalida la caché y restaura el criterio global");
        empty.MyTeam[0].ChampionId = 0; empty.MyTeam[0].ChampionPickIntent = 103;
        empty.TheirTeam.Add(new() { CellId = 5, ChampionPickIntent = 238 });
        check(!empty.HasCompositionPicks && data.Suggest(Role.Middle, empty, data, [103], false).Single().UsesGlobalConfidence, "Intenciones de preselección sin picks no desactivan la confianza global inicial");
        empty.Actions[0][0].Completed = true; empty.Actions[0][0].IsInProgress = false;
        check(empty.HasCompositionPicks, "Un pick local confirmado sí cuenta como campeón seleccionado");
    }
}

