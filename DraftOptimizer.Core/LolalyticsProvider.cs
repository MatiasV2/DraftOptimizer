using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DraftOptimizer.Core;

public sealed class LolalyticsProvider(HttpClient http)
{
    public const string DefaultTier = "diamond_plus";
    public const string AramTier = "emerald_plus";
    public static string PageUrl(Champion champion, Role role, string patch) =>
        $"https://lolalytics.com/lol/{champion.Slug}/build/?lane={role.ToString().ToLowerInvariant()}&tier={DefaultTier}&region=all&patch={Uri.EscapeDataString(string.Join('.', patch.Split('.').Take(2)))}";
    public async Task<BuildProfile> GetAsync(Champion champion, Role role, string patch, CancellationToken ct = default)
    {
        var options = await LoadBuildOptionsAsync(champion, role, patch, false, ct).ConfigureAwait(false);
        var profile = options.Recommended.Profile;
        profile.Name = $"{champion.Name} - {role}";
        return profile;
    }
    public async Task<BuildRecommendationOptions> GetOptionsAsync(Champion champion, Role role, string patch, CancellationToken ct = default)
    {
        var options = await LoadBuildOptionsAsync(champion, role, patch, false, ct).ConfigureAwait(false);
        options.Popular.Profile.Name = $"{champion.Name} - {role} - más popular";
        options.HighestWinrate.Profile.Name = $"{champion.Name} - {role} - mejor WR";
        return options;
    }
    private async Task<BuildRecommendationOptions> LoadBuildOptionsAsync(Champion champion, Role role, string patch, bool isAram, CancellationToken ct)
    {
        var tier = isAram ? AramTier : DefaultTier;
        var lane = isAram ? "all" : role.ToString().ToLowerInvariant();
        var queue = isAram ? "aram" : "ranked";
        var version = isAram ? Uri.EscapeDataString(string.Join('.', patch.Split('.').Take(2))) : "7";
        var url = $"https://a1.lolalytics.com/mega/?ep=build-itemset&v=1&patch={version}&c={champion.Slug}&lane={lane}&tier={tier}&queue={queue}&region=all";
        var page = isAram ? AramPageUrl(champion, patch) : PageUrl(champion, role, patch);
        var pageTask = AutomaticRetry.RunAsync(token => http.GetStringAsync(page, token), ct);
        var setsTask = AutomaticRetry.RunAsync(token => http.GetStringAsync(url, token), ct);
        await Task.WhenAll(pageTask, setsTask).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var sets = JsonNode.Parse(setsTask.Result)?["itemSets"] as JsonObject
                ?? throw new InvalidDataException("Lolalytics no entregó el listado de conjuntos de objetos.");
            return ParsePageOptions(pageTask.Result, champion.Id, role, patch, tier, isAram, sets);
        }, ct).ConfigureAwait(false);
    }

    public async Task<BuildOption> GetExperimentalRunePageAsync(Champion champion, Role role, Dataset catalog,
        BuildRecommendationOptions options, CancellationToken ct = default)
    {
        using var lease = catalog.Retain();
        var keystone = SelectKeystone(catalog, options.IndividualRuneStats);
        var url = PageUrl(champion, role, catalog.Patch) + $"&keystone={keystone.Rune.Id}";
        var html = await AutomaticRetry.RunAsync(token => http.GetStringAsync(url, token), ct).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var filtered = ParsePageOptions(html, champion.Id, role, catalog.Patch, expectedTier: DefaultTier);
            var profile = AssembleRunePage(catalog, options.SelectRunes().Profile, keystone.Path, keystone.Rune.Id,
                filtered.IndividualRuneStats);
            return ScoreGeneratedRunes(profile, options, filtered);
        }, ct).ConfigureAwait(false);
    }

    internal static BuildOption ScoreGeneratedRunes(BuildProfile profile, BuildRecommendationOptions options,
        BuildRecommendationOptions filtered)
    {
        // A page's joint result is usable only when the observed rune selections match the assembled page.
        var measured = new[] { options.Popular, options.HighestWinrate, filtered.Popular, filtered.HighestWinrate }
            .Where(option => option.RuneConfidence.HasValue && option.Profile.PrimaryStyleId == profile.PrimaryStyleId &&
                option.Profile.SubStyleId == profile.SubStyleId &&
                option.Profile.Perks.Take(4).SequenceEqual(profile.Perks.Take(4)) &&
                option.Profile.Perks.Skip(4).Take(2).Order().SequenceEqual(profile.Perks.Skip(4).Take(2).Order()) &&
                option.Profile.Perks.Skip(6).SequenceEqual(profile.Perks.Skip(6)))
            .OrderByDescending(option => option.RuneGames).FirstOrDefault();
        return new(profile, measured?.RuneWinrate, measured?.RuneGames, measured?.RuneConfidence,
            null, null, null, measured?.RuneConfidence?.Lower ?? 0);
    }

    private sealed record RuneEvidence(int Id, int Games, double Lower);
    private const int MinimumRuneGames = 200;

    private static RuneEvidence? ReadRune(JsonObject? stats, Choice rune, int index, string suffix = "", int minimum = MinimumRuneGames)
    {
        var key = rune.Id.ToString(CultureInfo.InvariantCulture) + suffix;
        if (stats?[key] is not JsonArray rows || index >= rows.Count || rows[index] is not JsonArray { Count: >= 3 } row ||
            row[1] is not JsonValue rateValue || !rateValue.TryGetValue<double>(out var rate) || !double.IsFinite(rate) || rate is < 0 or > 100 ||
            row[2] is not JsonValue gamesValue || !gamesValue.TryGetValue<int>(out var games) || games < minimum)
            return null;
        return new(rune.Id, games, WinrateConfidence.Wilson(rate / 100 * games, games).Lower);
    }

    private static IOrderedEnumerable<RuneEvidence> RankRunes(IEnumerable<RuneEvidence?> candidates) =>
        candidates.OfType<RuneEvidence>().OrderByDescending(rune => rune.Lower)
            .ThenByDescending(rune => rune.Games).ThenBy(rune => rune.Id);

    internal static (int Path, Choice Rune) SelectKeystone(Dataset catalog, JsonObject? stats)
    {
        var choices = catalog.Choices("runePathData").SelectMany(path => catalog.Runes(path.Id, 0)
            .Select(rune => (Path: path.Id, Rune: rune))).ToArray();
        var best = RankRunes(choices.Select(choice => ReadRune(stats, choice.Rune, 0))).FirstOrDefault()
            ?? throw new InvalidDataException($"Lolalytics no entregó una piedra angular con {MinimumRuneGames} partidas.");
        return choices.Single(choice => choice.Rune.Id == best.Id);
    }

    internal static BuildProfile AssembleRunePage(Dataset catalog, BuildProfile template, int primaryPath, int keystone,
        JsonObject? filteredStats)
    {
        var paths = catalog.Choices("runePathData");
        var keystones = paths.SelectMany(path => catalog.Runes(path.Id, 0));
        if (!keystones.Any(rune => rune.Id == keystone && ReadRune(filteredStats, rune, 0) != null) ||
            keystones.Any(rune => rune.Id != keystone && ReadRune(filteredStats, rune, 0, minimum: 1) != null))
            throw new InvalidDataException("Lolalytics no confirmó las estadísticas filtradas por la piedra angular.");

        RuneEvidence Best(IEnumerable<Choice> choices, string slot, string suffix = "") =>
            RankRunes(choices.Select(rune => ReadRune(filteredStats, rune, 0, suffix))).FirstOrDefault()
            ?? throw new InvalidDataException($"Faltan runas con {MinimumRuneGames} partidas para {slot}.");

        var primary = Enumerable.Range(1, 3).Select(slot =>
            Best(catalog.Runes(primaryPath, slot), $"la fila primaria {slot}").Id).ToArray();
        var secondary = paths.Where(path => path.Id != primaryPath).Select(path => (
            Path: path.Id,
            Runes: RankRunes(Enumerable.Range(1, 3).Select(slot =>
                RankRunes(catalog.Runes(path.Id, slot).Select(rune => ReadRune(filteredStats, rune, 1))).FirstOrDefault()))
                .Take(2).ToArray()))
            .Where(path => path.Runes.Length == 2)
            .OrderByDescending(path => path.Runes[1].Lower)
            .ThenByDescending(path => path.Runes[0].Lower)
            .ThenBy(path => path.Path)
            .FirstOrDefault();
        if (secondary.Runes == null)
            throw new InvalidDataException($"Faltan dos runas secundarias de filas distintas con {MinimumRuneGames} partidas.");

        var shards = Enumerable.Range(0, 3).Select(slot =>
            Best(catalog.Shards(slot), $"el fragmento {slot + 1}", slot == 1 ? "f" : "").Id).ToArray();
        var profile = Json.Read<BuildProfile>(Json.Write(template));
        profile.Id = Guid.NewGuid();
        profile.Name = "Runas por confianza";
        profile.Source = $"Lolalytics · runas individuales filtradas por piedra angular · Wilson {WinrateConfidence.LevelLabel} · mínimo {MinimumRuneGames} partidas";
        profile.PrimaryStyleId = primaryPath;
        profile.SubStyleId = secondary.Path;
        profile.Perks = [keystone, ..primary, ..secondary.Runes.Select(rune => rune.Id).OrderBy(catalog.RuneSlot), ..shards];
        catalog.Validate(profile);
        return profile;
    }

    public static string AramPageUrl(Champion champion, string patch) =>
        $"https://lolalytics.com/lol/{champion.Slug}/aram/build/?tier={AramTier}&region=all&patch={Uri.EscapeDataString(string.Join('.', patch.Split('.').Take(2)))}";
    public async Task<BuildProfile> GetAramAsync(Champion champion, string patch, CancellationToken ct = default)
    {
        var options = await LoadBuildOptionsAsync(champion, Role.Middle, patch, true, ct).ConfigureAwait(false);
        var profile = options.Recommended.Profile;
        profile.Name = $"{champion.Name} - ARAM";
        return profile;
    }
    public async Task<Suggestion> GetAramStatsAsync(Champion champion, string patch, CancellationToken ct = default)
    {
        var html = await AutomaticRetry.RunAsync(token => http.GetStringAsync(AramPageUrl(champion, patch), token), ct).ConfigureAwait(false);
        var visible = System.Net.WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", " "));
        var winrate = Regex.Match(visible, @"has\s+(?:a\s+)?([\d.]+)%\s+win rate\b", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(3));
        var games = 0;
        if (winrate.Success)
        {
            var afterHeadline = visible[(winrate.Index + winrate.Length)..];
            var window = afterHeadline[..Math.Min(afterHeadline.Length, 5000)];
            var gamesMatch = Regex.Match(window, @"([\d,]+)\s+Games?\b", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(3));
            if (gamesMatch.Success) int.TryParse(gamesMatch.Groups[1].Value.Replace(",", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out games);
        }
        if (!winrate.Success || !double.TryParse(winrate.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var wr) || games <= 0)
            throw new InvalidDataException($"Lolalytics no entregó estadísticas ARAM legibles para {champion.Name}.");
        var rate = wr / 100d;
        var interval = WinrateConfidence.Wilson(rate * games, games);
        return new(champion, rate, games, interval.Lower * 100, 0) { GlobalConfidenceInterval = interval, IsAram = true };
    }
    public static BuildProfile ParsePage(string html, int championId, Role role, string patch, string? expectedTier = null, bool isAram = false)
        => ParsePageOptions(html, championId, role, patch, expectedTier, isAram).Recommended.Profile;

    public static BuildRecommendationOptions ParsePageOptions(string html, int championId, Role role, string patch, string? expectedTier = null, bool isAram = false, JsonObject? itemSets = null)
    {
        var script = Regex.Match(html, "<script\\s+type=[\"']qwik/json[\"'][^>]*>([\\s\\S]*?)</script>", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(3));
        if (!script.Success) throw new InvalidDataException("Lolalytics no entregó datos legibles. Abre la página o usa un perfil personalizado.");
        using var doc = JsonDocument.Parse(script.Groups[1].Value);
        var objects = doc.RootElement.GetProperty("objs");
        int dataIndex = -1;
        for (int i = 0; i < objects.GetArrayLength(); i++)
        {
            var obj = objects[i];
            // Lolalytics omits lane-enemy and analysis fields on ARAM pages; summary is the
            // stable payload on both modes. Header is optional in newer page variants.
            if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty("summary", out _)) { dataIndex = i; break; }
        }
        if (dataIndex < 0) throw new InvalidDataException("Cambió el formato de Lolalytics; usa la configuración personalizada.");
        JsonNode? Expand(JsonElement value, int depth)
        {
            if (depth > 40) throw new InvalidDataException("Estructura Lolalytics no compatible.");
            if (value.ValueKind == JsonValueKind.Object)
            {
                var node = new JsonObject();
                foreach (var prop in value.EnumerateObject()) node[prop.Name] = Reference(prop.Value, depth + 1);
                return node;
            }
            if (value.ValueKind == JsonValueKind.Array)
            {
                var node = new JsonArray();
                foreach (var element in value.EnumerateArray()) node.Add(Reference(element, depth + 1));
                return node;
            }
            return JsonNode.Parse(value.GetRawText());
        }
        JsonNode? Reference(JsonElement value, int depth)
        {
            if (value.ValueKind != JsonValueKind.String) return Expand(value, depth + 1);
            var str = value.GetString()!;
            int index = 0;
            foreach (var ch in str)
            {
                int digit = ch is >= '0' and <= '9' ? ch - '0' : ch is >= 'a' and <= 'z' ? ch - 'a' + 10 : -1;
                if (digit < 0) throw new InvalidDataException("Referencia Lolalytics no compatible.");
                index = checked(index * 36 + digit);
            }
            if (index >= objects.GetArrayLength()) throw new InvalidDataException("Referencia fuera de rango.");
            return Expand(objects[index], depth);
        }
        // Expand only build fields; unrelated framework state may contain cyclic references.
        var raw = objects[dataIndex];
        var summary = Reference(raw.GetProperty("summary"), 0)!;
        var header = raw.TryGetProperty("header", out var headerValue) ? Reference(headerValue, 0) : null;
        var actualPatch = header?["patch"]?.ToString() ?? patch;
        var expectedPatch = string.Join('.', patch.Split('.').Take(2));
        var expectedLane = isAram ? "aram" : role.ToString().ToLowerInvariant();
        var headerChampion = int.TryParse(header?["cid"]?.ToString(), out var parsedChampion) ? parsedChampion : championId;
        var headerLane = header?["lane"]?.ToString();
        if (headerChampion != championId || (!isAram && headerLane != expectedLane) || (isAram && headerLane is not null && headerLane is not ("aram" or "all")) || string.Join('.', actualPatch.Split('.').Take(2)) != expectedPatch)
            throw new InvalidDataException("Lolalytics respondió con otro campeón, rol o parche.");
        if (expectedTier != null && !isAram)
        {
            bool matched = objects.EnumerateArray().Any(obj => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty("tier", out var t) &&
                obj.TryGetProperty("region", out var r) && obj.TryGetProperty("patch", out var p) && obj.TryGetProperty("lane", out var l) &&
                Reference(t, 0)?.ToString() == expectedTier && Reference(r, 0)?.ToString() == "all" &&
                Reference(p, 0)?.ToString() == expectedPatch && Reference(l, 0)?.ToString() == expectedLane);
            if (!matched) throw new InvalidDataException("Lolalytics no confirmó los filtros Diamante+, región, posición y parche solicitados.");
        }
        if (expectedTier != null && !isAram && !raw.TryGetProperty("item1", out _)) throw new InvalidDataException("Lolalytics no proporcionó muestras por posición de compra para calcular la confianza.");
        var details = new JsonObject { ["itemSets"] = itemSets?.DeepClone() };
        details["championGames"] = header?["n"]?.DeepClone();
        foreach (var field in new[] { "boots", "item1", "item2", "item3", "item4", "item5", "startSet", "earlyItem", "winningItem" })
            if (raw.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String) details[field] = Reference(value, 0);
        var options = ParseBuildOptions(summary, championId, role, actualPatch, details, isAram);
        return options with
        {
            IndividualRuneStats = raw.TryGetProperty("runes", out var runes) && Reference(runes, 0) is JsonObject runeData
                ? runeData["stats"] as JsonObject : null
        };
    }
    public static BuildRecommendationOptions ParseBuildOptions(JsonNode summary, int championId, Role role, string patch, JsonNode? details = null, bool isAram = false)
    {
        BuildOption ParseOption(string variant, string label)
        {
            var data = summary[variant] ?? (variant == "pick" ? summary["pick"] : null)
                ?? throw new InvalidDataException($"Lolalytics no entregó la opción {label}.");
            var profile = ParseSummary(summary, championId, role, patch, details, isAram, variant);
            profile.Name = $"{profile.Name} · {label}";
            static (double Rate, int Games)? Stats(JsonNode? node)
            {
                if (node == null || !double.TryParse(node["wr"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var wr) ||
                    !int.TryParse(node["n"]?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var games) || games <= 0 || !double.IsFinite(wr) || wr is < 0 or > 100) return null;
                return (wr / 100d, games);
            }
            var runeStats = Stats(data["runes"]);
            var coreStats = Stats(data["items"]?["core"]);
            if (runeStats == null && coreStats == null) throw new InvalidDataException($"Lolalytics no entregó winrate y partidas para {label}.");
            WinrateInterval? RuneInterval((double Rate, int Games)? stats) => stats is { } value ? WinrateConfidence.Wilson(value.Rate * value.Games, value.Games) : null;
            var runeConfidence = RuneInterval(runeStats);
            var buildConfidence = RuneInterval(coreStats);
            var score = new[] { runeConfidence?.Lower, buildConfidence?.Lower }.Where(x => x.HasValue).Min()!.Value;
            return new(profile, runeStats?.Rate, runeStats?.Games, runeConfidence, coreStats?.Rate, coreStats?.Games, buildConfidence, score);
        }
        return new(ParseOption("pick", "más popular"), ParseOption("win", "mejor winrate"));
    }

    public static BuildProfile ParseSummary(JsonNode summary, int championId, Role role, string patch, JsonNode? details = null, bool isAram = false, string variant = "pick")
    {
        var pick = summary[variant] ?? throw new InvalidDataException(variant == "pick" ? "Sin build popular de Lolalytics." : "Sin build con mejor winrate de Lolalytics.");
        var runes = pick["runes"]!;
        int[] Values(JsonNode? n) => n?.AsArray().Select(x => x!.GetValue<int>()).ToArray() ?? [];
        var set = runes["set"]!;
        var items = pick["items"]!;
        int StyleId(JsonNode node)
        {
            var id = node.GetValue<int>();
            int[] styles = [8000, 8100, 8200, 8400, 8300];
            return id is >= 0 and < 5 ? styles[id] : id;
        }
        var early = (pick["skillorder"]?["id"]?.ToString() ?? "").Take(3).Select(c => c is >= '1' and <= '4' ? new[] { "Q", "W", "E", "R" }[c - '1'] : "").ToArray();
        if (early.Length != 3 || early.Any(string.IsNullOrEmpty)) early = [];
        var priority = (pick["skillpriority"]?["id"]?.ToString() ?? "").Where(c => c is 'Q' or 'W' or 'E').Distinct().Select(c => c.ToString()).ToArray();
        string earlyTitle = early.Length == 3 ? $"Inicio · lvl1 {early[0]} / lvl2 {early[1]} / lvl3 {early[2]}" : "Inicio · niveles 1–3 sin datos";
        var blocks = new List<ItemBlock> { new() { Name = earlyTitle, Items = Values(items["start"]?["set"]) } };
        var evidence = new List<BuildItemEvidence>();
        static IEnumerable<(int Id, double Winrate, int Games)> Observations(JsonNode? node)
        {
            if (node is not JsonArray rows) yield break;
            foreach (var row in rows)
            {
                JsonNode? id = null, rate = null, count = null;
                if (row is JsonArray a && a.Count >= 4) { id = a[0]; rate = a[1]; count = a[3]; }
                else if (row is JsonObject o) { id = o["id"]; rate = o["wr"]; count = o["n"]; }
                if (int.TryParse(id?.ToString(), out var itemId) && double.TryParse(rate?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var wr) && int.TryParse(count?.ToString(), out var n))
                    yield return (itemId, wr / 100, n);
            }
        }
        void AddRanked(string slot, string title, JsonNode? candidates, bool includeAll = false, HashSet<int>? excluded = null, int minimumGames = 1)
        {
            var observations = Observations(candidates)
                .Where(candidate => candidate.Games >= minimumGames && (slot != "boots" || candidate.Id != 9999) && excluded?.Contains(candidate.Id) != true);
            var ranked = slot == "winning" ? BuildItemConfidence.RankWinning(observations)
                : BuildItemConfidence.Rank(slot, observations, fillFromSmallSamples: true, includeAll: includeAll);
            if (ranked.Count == 0) return;
            evidence.AddRange(ranked.Where(x => includeAll || x.Games >= BuildItemConfidence.MinimumGames));
            blocks.Add(new() { Name = title, Items = ranked.Select(x => x.ItemId).ToArray() });
        }
        var packs = details?["itemSets"] is JsonObject sets ? RankPacks(sets).ToArray() : null;
        void AddPacks()
        {
            int rank = 0;
            foreach (var pack in packs!)
            {
                blocks.Add(new() { Name = $"Build {++rank} - Confianza {pack.Lower:P2}", Items = pack.Items });
            }
        }
        bool hasPositions = details?["item1"] is JsonArray;
        if (hasPositions)
        {
            if (details!["startSet"] is JsonArray starts)
            {
                var configurations = new Dictionary<int, int[]>();
                var observations = new List<(int Id, double Winrate, int Games)>();
                for (int i = 0; i < starts.Count; i++)
                {
                    if (starts[i] is not JsonArray a || a.Count < 4) continue;
                    var ids = (a[0]?.ToString() ?? "").Split('_').Select(x => int.TryParse(x, out var id) ? id : 0).ToArray();
                    if (ids.Length == 0 || ids.Any(x => x <= 0) || !double.TryParse(a[1]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var wr) || !int.TryParse(a[3]?.ToString(), out var n)) continue;
                    configurations[i + 1] = ids; observations.Add((i + 1, wr / 100, n));
                }
                var rankedStarts = BuildItemConfidence.Rank("start", observations);
                if (rankedStarts.Count > 0)
                {
                    blocks.Clear();
                    foreach (var start in rankedStarts.Take(2))
                    {
                        var ids = configurations[start.ItemId];
                        blocks.Add(new() { Name = earlyTitle, Items = ids });
                        evidence.AddRange(ids.Distinct().Select(id => start with { ItemId = id }));
                    }
                }
            }
            var earlyExcluded = Observations(details!["item1"]).Concat(Observations(details["boots"]))
                .Select(x => x.Id).ToHashSet();
            int.TryParse(details["championGames"]?.ToString(), out var championGames);
            var earlyMinimum = EarlyItemSettings.Current.RequiredGames(championGames);
            AddRanked("early", "Objetos tempranos", details["earlyItem"], includeAll: true, excluded: earlyExcluded, minimumGames: earlyMinimum);
            var bootsTitle = priority.Length == 3 ? $"Botas - Maxear {string.Join(" > ", priority)}" : "Botas";
            AddRanked("boots", bootsTitle, details!["boots"]);
            if (packs != null) AddPacks();
            for (int position = packs == null ? 1 : 4; position <= (details!["winningItem"] is JsonArray ? 2 : 5); position++)
            {
                var max = position <= 3 && priority.Length >= position ? $" · maxear {priority[position - 1]}" : "";
                AddRanked($"item{position}", $"Objeto {position}{max}", details![$"item{position}"]);
            }
            var coreItems = packs is { Length: 3 }
                ? packs[0].Items.Intersect(packs[1].Items).Intersect(packs[2].Items).ToHashSet()
                : null;
            AddRanked("winning", packs == null ? "Objetos ganadores · después del objeto 2" : "Objetos ganadores · después del trío",
                details!["winningItem"], includeAll: true, excluded: coreItems);
        }
        else
        {
            if (packs != null) AddPacks();
            foreach (var key in new[] { "item4", "item5", "item6" }) AddRanked(key, $"Alternativas · {key}", items[key]);
        }
        var (spell1Id, spell2Id) = ReadSummonerSpells(pick, isAram)
            ?? ReadSummonerSpells(summary[variant == "pick" ? "win" : "pick"], isAram)
            ?? (0, 0);
        return new BuildProfile
        {
            Name = isAram ? $"Lolalytics · ARAM" : $"Lolalytics · {role}", ChampionId = championId, Role = role, IsAram = isAram,
            PrimaryStyleId = StyleId(runes["page"]!["pri"]!), SubStyleId = StyleId(runes["page"]!["sec"]!),
            Perks = Values(set["pri"]).Concat(Values(set["sec"])).Concat(Values(set["mod"])).ToArray(),
            Spell1Id = spell1Id, Spell2Id = spell2Id,
            EarlySkills = early, SkillPriority = priority, ItemEvidence = evidence,
            Blocks = blocks.Where(b => b.Items.Length > 0).ToList(), AssociatedMaps = isAram ? [12] : [11],
            Source = packs != null ? $"Lolalytics · {(isAram ? "ARAM · Emerald+" : "Solo/Duo · Diamante+")} · Global · tríos sin botas por Wilson {WinrateConfidence.LevelLabel}" : hasPositions ? (isAram ? $"Lolalytics · ARAM · Emerald+ · Global · Wilson {WinrateConfidence.LevelLabel} · confianza desde 200 partidas por posición; tempranos con filtro configurable; ganadores con límite inferior superior al 50%" : $"Lolalytics · Diamante+ · Global · Solo/Duo · Wilson {WinrateConfidence.LevelLabel} · confianza desde 200 partidas por posición; tempranos con filtro configurable; ganadores con límite inferior superior al 50% · mínimo 4 alternativas por posición si hay datos suficientes y hasta 2 inicios") : "Lolalytics · sin muestras por posición", Patch = patch
        };
    }

    internal static IEnumerable<(int[] Items, int Games, double Lower)> RankPacks(JsonObject sets)
    {
        var totals = new Dictionary<(int First, int Second, int Third), (int Games, int Wins)>();
        // Each exact-length table counts disjoint games. The 3+ view combines matching prefixes.
        for (int size = 3; size <= 5; size++)
        {
            if (sets[$"itemSet{size}"] is not JsonArray rows) continue;
            foreach (var row in rows.OfType<JsonArray>())
            {
                if (row.Count < 3 || row[0]?.ToString().Split('_') is not { } ids || ids.Length != size ||
                    !int.TryParse(ids[0], out int first) || !int.TryParse(ids[1], out int second) ||
                    !int.TryParse(ids[2], out int third) || Math.Min(first, Math.Min(second, third)) <= 0 ||
                    !int.TryParse(row[1]?.ToString(), out int games) || games <= 0 ||
                    !int.TryParse(row[2]?.ToString(), out int wins) || wins < 0 || wins > games) continue;
                var key = (first, second, third);
                if (key is (BuildItemConfidence.MejaisSoulstealerId, _, _) or
                    (_, BuildItemConfidence.MejaisSoulstealerId, _) or (_, _, BuildItemConfidence.MejaisSoulstealerId))
                    continue;
                var total = totals.GetValueOrDefault(key);
                totals[key] = (checked(total.Games + games), checked(total.Wins + wins));
            }
        }
        if (totals.Count == 0) return [];
        const decimal minimumShareOfMostPlayed = 0.05m;
        int minimumGames = Math.Max(BuildItemConfidence.MinimumGames,
            (int)Math.Ceiling(totals.Values.Max(pack => pack.Games) * minimumShareOfMostPlayed));
        return totals.Where(pair => pair.Value.Games >= minimumGames)
            .Select(pair => (pair.Key, pair.Value.Games, Lower: WinrateConfidence.Wilson(pair.Value.Wins, pair.Value.Games).Lower))
            .OrderByDescending(pack => pack.Lower).ThenByDescending(pack => pack.Games).ThenBy(pack => pack.Key)
            .Take(3).Select(pack => (new[] { pack.Key.First, pack.Key.Second, pack.Key.Third }, pack.Games, pack.Lower));
    }

    private static (int First, int Second)? ReadSummonerSpells(JsonNode? build, bool isAram)
    {
        if (build is not JsonObject option || option["sums"] is not JsonObject spells ||
            spells["ids"] is not JsonArray { Count: 2 } ids ||
            !int.TryParse(ids[0]?.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var first) ||
            !int.TryParse(ids[1]?.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var second) ||
            first == second || !Dataset.SupportsSummonerSpell(first, isAram) || !Dataset.SupportsSummonerSpell(second, isAram))
            return null;

        return (first, second);
    }
}

