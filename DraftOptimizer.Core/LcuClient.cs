using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DraftOptimizer.Core;

public sealed record LcuCredentials(int Port, string Password)
{
    public override string ToString() => "LCU (credenciales ocultas)";
    public static LcuCredentials ParseLockfile(string text)
    {
        var parts = text.Trim().Split(':');
        if (parts.Length != 5 || parts[4] != "https" || !int.TryParse(parts[2], out var port) || port is < 1 or > 65535 || string.IsNullOrWhiteSpace(parts[3]))
            throw new InvalidDataException("Lockfile de League inválido.");
        return new(port, parts[3]);
    }
}

public sealed class LcuClient : IDisposable
{
    private const int GuardianAngelItemId = 3026;
    private HttpClient? _client;
    private string? _installDirectory;
    public LcuClient() { }
    internal LcuClient(HttpClient client, string? installDirectory = null)
    {
        if (client.BaseAddress is not { Scheme: "https", Host: "127.0.0.1" }) throw new ArgumentException("LCU requiere HTTPS local.");
        _client = client;
        _installDirectory = installDirectory;
    }
    public string? LockfilePath { get; set; }
    public bool Connected => _client != null;
    public static async Task<LcuCredentials> DiscoverAsync(string? explicitPath, CancellationToken ct) =>
        (await DiscoverInstallationAsync(explicitPath, ct)).Credentials;

    private static async Task<(LcuCredentials Credentials, string? Directory)> DiscoverInstallationAsync(string? explicitPath, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath)) return (LcuCredentials.ParseLockfile(await ReadSharedAsync(explicitPath, ct)), Path.GetDirectoryName(Path.GetFullPath(explicitPath)));
        foreach (var process in Process.GetProcessesByName("LeagueClientUx").Concat(Process.GetProcessesByName("LeagueClient")))
        {
            using (process)
            try
            {
                var path = Path.Combine(Path.GetDirectoryName(process.MainModule!.FileName)!, "lockfile");
                if (File.Exists(path)) return (LcuCredentials.ParseLockfile(await ReadSharedAsync(path, ct)), Path.GetDirectoryName(path));
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException) { }
        }
        // Fallback for clients whose module path is inaccessible. Output is kept only in memory.
        using var ps = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe"),
            Arguments = "-NoProfile -NonInteractive -Command \"Get-CimInstance Win32_Process -Filter 'Name = ''LeagueClientUx.exe''' | Select-Object -First 1 | ForEach-Object { $_.ExecutablePath; $_.CommandLine }\"",
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
        }) ?? throw new IOException("No se pudo detectar League.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var outputTask = ps.StandardOutput.ReadToEndAsync(timeout.Token);
            var errorsTask = ps.StandardError.ReadToEndAsync(timeout.Token);
            await ps.WaitForExitAsync(timeout.Token);
            var lines = (await outputTask).TrimEnd().Split('\n', 2);
            var output = lines[^1];
            await errorsTask;
            var port = Regex.Match(output, @"--app-port=(\d+)");
            var password = Regex.Match(output, "--remoting-auth-token=([^\\s\"]+)");
            if (port.Success && password.Success && int.TryParse(port.Groups[1].Value, out var number) && number is > 0 and <= 65535)
                return (new(number, password.Groups[1].Value), lines.Length == 2 && Path.IsPathFullyQualified(lines[0].Trim())
                    ? Path.GetDirectoryName(lines[0].Trim()) : null);
        }
        finally { if (!ps.HasExited) ps.Kill(); }
        throw new IOException("Abre el cliente de League o indica la ruta de su lockfile.");
    }
    private static async Task<string> ReadSharedAsync(string path, CancellationToken ct)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(ct);
    }
    public async Task ConnectAsync(CancellationToken ct = default)
    {
        Disconnect();
        var (credentials, installDirectory) = await DiscoverInstallationAsync(LockfilePath, ct);
        _installDirectory = installDirectory;
        var handler = new HttpClientHandler
        {
            UseProxy = false, AllowAutoRedirect = false,
            // This client is exclusively loopback, never shared with Internet requests.
            ServerCertificateCustomValidationCallback = (request, _, _, _) => request.RequestUri is { Scheme: "https", Host: "127.0.0.1" } uri && uri.Port == credentials.Port
        };
        _client = new HttpClient(handler) { BaseAddress = new Uri($"https://127.0.0.1:{credentials.Port}/"), Timeout = TimeSpan.FromSeconds(5) };
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("riot:" + credentials.Password)));
        try { await SendAsync(HttpMethod.Get, "lol-gameflow/v1/gameflow-phase", null, ct); }
        catch { Disconnect(); throw; }
    }
    public async Task<ClientState> StateAsync(CancellationToken ct = default)
    {
        var phase = (await SendAsync(HttpMethod.Get, "lol-gameflow/v1/gameflow-phase", null, ct)).GetString() ?? "None";
        DraftSession? draft = null;
        if (phase == "ChampSelect") draft = (await SendAsync(HttpMethod.Get, "lol-champ-select/v1/session", null, ct)).Deserialize<DraftSession>(Json.Options);
        return new(phase, draft);
    }
    public async Task<HashSet<int>> PickableAsync(CancellationToken ct = default) =>
        (await SendAsync(HttpMethod.Get, "lol-champ-select/v1/pickable-champion-ids", null, ct)).EnumerateArray().Select(x => x.GetInt32()).ToHashSet();
    public async Task<Dictionary<Role, HashSet<int>>> ReadFavoritesAsync(CancellationToken ct = default)
    {
        var grid = await SendAsync(HttpMethod.Get, "lol-champ-select/v1/all-grid-champions", null, ct);
        var favorites = new Dictionary<Role, HashSet<int>>();
        foreach (var champion in grid.EnumerateArray())
        {
            if (!champion.TryGetProperty("id", out var id) || !id.TryGetInt32(out var championId) || championId <= 0 ||
                !champion.TryGetProperty("positionsFavorited", out var positions) || positions.ValueKind != JsonValueKind.Array) continue;
            foreach (var position in positions.EnumerateArray())
            {
                if (position.ValueKind != JsonValueKind.String || !Roles.TryParse(position.GetString()!, out var role)) continue;
                if (!favorites.TryGetValue(role, out var ids)) favorites[role] = ids = [];
                ids.Add(championId);
            }
        }
        return favorites;
    }

    public async Task<HashSet<int>> BannableAsync(CancellationToken ct = default) =>
        (await SendAsync(HttpMethod.Get, "lol-champ-select/v1/bannable-champion-ids", null, ct)).EnumerateArray().Select(x => x.GetInt32()).ToHashSet();
    public async Task PickAsync(int championId, bool complete, CancellationToken ct = default)
    {
        var state = await StateAsync(ct);
        var draft = state.Draft ?? throw new InvalidOperationException("No estás en selección de campeón.");
        if (!(await PickableAsync(ct)).Contains(championId)) throw new InvalidOperationException("El campeón no está disponible para tu cuenta o fue bloqueado.");
        var action = draft.CurrentPick ?? throw new InvalidOperationException("Aún no es tu turno de seleccionar.");
        await SendAsync(HttpMethod.Patch, $"lol-champ-select/v1/session/actions/{action.Id}", new { championId, completed = complete }, ct);
    }
    public async Task<bool> AutomaticPickAsync(AutomaticPickRequest pick, Func<bool> stillEnabled, CancellationToken ct = default)
    {
        bool Matches(DraftSession? draft)
        {
            if (draft == null || draft.GameId != pick.GameId || draft.LocalPlayerCellId != pick.CellId ||
                draft.PendingPick?.Id != pick.ActionId || (pick.Complete && draft.CurrentPick?.Id != pick.ActionId) || draft.LocalVisibleChampion != pick.ExpectedVisibleChampion) return false;
            var assigned = draft.MyTeam.FirstOrDefault(p => p.CellId == pick.CellId)?.AssignedPosition ?? "";
            if (Roles.TryParse(assigned, out var role) && role != pick.Role) return false;
            if (draft.Unavailable(includeLocalPlayer: false).Contains(pick.ChampionId)) return false;
            var remaining = draft.Timer?.RemainingMilliseconds(DateTimeOffset.UtcNow);
            if (pick.Complete && (!remaining.HasValue || remaining.Value <= 0 || remaining.Value > Math.Clamp(pick.LockInSeconds, 1, 30) * 1000d)) return false;
            return true;
        }
        if (!stillEnabled() || !Matches((await StateAsync(ct)).Draft)) return false;
        if (!(await PickableAsync(ct)).Contains(pick.ChampionId)) return false;
        // Re-read after availability: avoid locking a different turn or a manual change.
        if (!Matches((await StateAsync(ct)).Draft) || !stillEnabled()) return false;
        await SendAsync(HttpMethod.Patch, $"lol-champ-select/v1/session/actions/{pick.ActionId}", new { championId = pick.ChampionId, completed = pick.Complete }, ct);
        return true;
    }
    public string AutomaticBanStatus { get; private set; } = "";

    public async Task<int?> AutomaticBanAsync(long gameId, int actionId, Role role, IReadOnlyList<int> priorities,
        Func<int, bool> stillEnabled, CancellationToken ct = default)
    {
        async Task<DraftSession?> ReadActiveBanAsync()
        {
            var session = (await SendAsync(HttpMethod.Get, "lol-champ-select/v1/session", null, ct))
                .Deserialize<DraftSession>(Json.Options);
            if (session?.GameId != gameId || session.CurrentBan?.Id != actionId)
            {
                AutomaticBanStatus = "League cambió la partida o la acción local de ban.";
                return null;
            }
            if (session.Timer?.RemainingMilliseconds(DateTimeOffset.UtcNow) is not > 0)
            {
                AutomaticBanStatus = "League todavía no habilitó la fase de ban o su tiempo ya terminó.";
                return null;
            }
            var assigned = session.MyTeam.FirstOrDefault(player => player.CellId == session.LocalPlayerCellId)?.AssignedPosition;
            if (assigned != null && Roles.TryParse(assigned, out var assignedRole) && assignedRole != role)
            {
                AutomaticBanStatus = $"La posición asignada cambió de {role} a {assignedRole}.";
                return null;
            }
            return session;
        }

        var bannable = await BannableAsync(ct);
        var draft = await ReadActiveBanAsync();
        if (draft == null) return null;
        if (draft.CurrentBan is not { ChampionId: 0 })
        {
            AutomaticBanStatus = "Ya existe una selección de ban en el cliente.";
            return null;
        }

        var unavailable = draft.Unavailable();
        var championId = priorities.FirstOrDefault(id => bannable.Contains(id) && !unavailable.Contains(id) &&
            !draft.AllyHasPickIntent(id) && stillEnabled(id));
        if (championId <= 0)
        {
            AutomaticBanStatus = "Prioridades descartadas · " + string.Join(", ", priorities.Select(id =>
                $"{id}: {(!bannable.Contains(id) ? "League no permite banearlo" : unavailable.Contains(id) ? "seleccionado o baneado" : draft.AllyHasPickIntent(id) ? "preseleccionado por un aliado" : "automatización desactivada")}"));
            return null;
        }

        var path = $"lol-champ-select/v1/session/actions/{actionId}";
        await SendAsync(HttpMethod.Patch, path, new { championId, completed = false }, ct);
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (attempt > 0) await Task.Delay(100, ct);
            var selected = await ReadActiveBanAsync();
            if (selected?.CurrentBan is not { } action) return null;
            if (!stillEnabled(championId) || selected.AllyHasPickIntent(championId))
            {
                AutomaticBanStatus = "Se desactivó la automatización o un aliado preseleccionó el campeón antes de confirmar.";
                return null;
            }
            if (action.ChampionId == 0) continue;
            if (action.ChampionId != championId)
            {
                AutomaticBanStatus = "La selección de ban cambió manualmente antes de confirmar.";
                return null;
            }

            await SendAsync(HttpMethod.Post, path + "/complete", null, ct);
            return championId;
        }
        throw new InvalidOperationException("League no reflejó el campeón seleccionado para el ban.");
    }
    public async Task ImportRunesAsync(BuildProfile profile, Dataset dataset, CancellationToken ct = default, FinalLoadoutTarget? target = null)
    {
        dataset.Validate(profile);
        var summonerId = await CurrentSummonerIdAsync(ct);
        await EnsureProfileChampionAsync(profile, ct, target);
        var pages = await SendAsync(HttpMethod.Get, "lol-perks/v1/pages", null, ct);
        var runePageName = profile.IsAram ? "DraftOptimizer ARAM" : "DraftOptimizer";
        var existing = pages.EnumerateArray().FirstOrDefault(x => x.TryGetProperty("name", out var n) && n.GetString() == runePageName && x.TryGetProperty("isEditable", out var edit) && edit.GetBoolean());
        // Reuse our own page across game modes before creating another one.
        if (existing.ValueKind != JsonValueKind.Object)
            existing = pages.EnumerateArray().FirstOrDefault(x => x.TryGetProperty("name", out var n) &&
                n.GetString() is "DraftOptimizer" or "DraftOptimizer ARAM" &&
                x.TryGetProperty("isEditable", out var edit) && edit.GetBoolean());
        var payload = new { name = runePageName, primaryStyleId = profile.PrimaryStyleId, subStyleId = profile.SubStyleId, selectedPerkIds = profile.Perks, current = true };
        await EnsureProfileChampionAsync(profile, ct, target);
        await EnsureCurrentSummonerAsync(summonerId, ct);
        if (existing.ValueKind == JsonValueKind.Object)
            await SendAsync(HttpMethod.Put, $"lol-perks/v1/pages/{existing.GetProperty("id").GetInt64()}", payload, ct);
        else
        {
            try
            {
                await SendAsync(HttpMethod.Post, "lol-perks/v1/pages", payload, ct);
            }
            catch (RunePageLimitException)
            {
                await EnsureCurrentSummonerAsync(summonerId, ct);
                pages = await SendAsync(HttpMethod.Get, "lol-perks/v1/pages", null, ct);
                var oldest = pages.EnumerateArray()
                    .Where(page => page.TryGetProperty("isEditable", out var editable) && editable.ValueKind == JsonValueKind.True &&
                        page.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out var value) && value > 0)
                    .OrderBy(page => page.TryGetProperty("lastModified", out var modified) &&
                        modified.ValueKind == JsonValueKind.Number && modified.TryGetInt64(out var timestamp) && timestamp > 0
                            ? timestamp : long.MaxValue)
                    .ThenBy(page => page.GetProperty("id").GetInt64())
                    .FirstOrDefault();
                if (oldest.ValueKind == JsonValueKind.Undefined) throw;
                await EnsureProfileChampionAsync(profile, ct, target);
                await EnsureCurrentSummonerAsync(summonerId, ct);
                await SendAsync(HttpMethod.Put, $"lol-perks/v1/pages/{oldest.GetProperty("id").GetInt64()}", payload, ct);
            }
        }
        await EnsureCurrentSummonerAsync(summonerId, ct);
    }
    public async Task<long> CurrentSummonerIdAsync(CancellationToken ct = default)
    {
        var summoner = await SendAsync(HttpMethod.Get, "lol-summoner/v1/current-summoner", null, ct);
        if (!summoner.TryGetProperty("summonerId", out var value))
            throw new InvalidDataException("League no entregó un ID válido para la cuenta activa. Reconecta el cliente después de cambiar de cuenta.");
        long id;
        var valid = value.ValueKind == JsonValueKind.Number ? value.TryGetInt64(out id) : long.TryParse(value.ToString(), out id);
        if (!valid || id <= 0) throw new InvalidDataException("League no entregó un ID válido para la cuenta activa. Reconecta el cliente después de cambiar de cuenta.");
        return id;
    }
    private async Task EnsureCurrentSummonerAsync(long expectedSummonerId, CancellationToken ct)
    {
        if (await CurrentSummonerIdAsync(ct) != expectedSummonerId)
            throw new InvalidOperationException("La cuenta de League cambió durante el envío. No se confirmó la importación; reconecta y vuelve a intentarlo.");
    }
    private async Task<DraftSession> EnsureProfileChampionAsync(BuildProfile profile, CancellationToken ct, FinalLoadoutTarget? target = null)
    {
        var state = await StateAsync(ct);
        if (state.Phase != "ChampSelect" || state.Draft is not { } draft)
            throw new InvalidOperationException("Solo puedes importar configuraciones durante la selección de campeones.");
        var mine = draft.MyTeam.FirstOrDefault(p => p.CellId == draft.LocalPlayerCellId);
        if (target != null && (draft.GameId != target.GameId || (target.RequireFinalization && !draft.IsFinalization) ||
            draft.LocalLockedChampion != target.ChampionId || profile.ChampionId != target.ChampionId ||
            (mine != null && Roles.TryParse(mine.AssignedPosition, out var role) && role != target.Role)))
            throw new InvalidOperationException("La partida, el campeón o el estado del draft cambió; se canceló la importación automática.");
        if (mine != null && mine.VisibleChampion > 0 && mine.VisibleChampion != profile.ChampionId)
            throw new InvalidOperationException("El perfil no corresponde al campeón seleccionado en League.");
        return draft;
    }

    public async Task ImportSummonerSpellsAsync(BuildProfile profile, Dataset dataset, CancellationToken ct = default, FinalLoadoutTarget? target = null,
        FlashKey flashKey = FlashKey.Profile)
    {
        dataset.ValidateSummonerSpells(profile);
        if (profile.Spell1Id == 0) throw new InvalidDataException("Configura los hechizos de invocador D y F en el perfil.");
        var summonerId = await CurrentSummonerIdAsync(ct);
        await EnsureCurrentSummonerAsync(summonerId, ct);
        var draft = await EnsureProfileChampionAsync(profile, ct, target);
        if (draft.LocalVisibleChampion != profile.ChampionId || draft.IsAram != profile.IsAram)
            throw new InvalidOperationException("El perfil de hechizos no corresponde al campeón o modo seleccionado en League.");

        var (spell1Id, spell2Id) = profile.SpellsFor(flashKey);
        await SendAsync(HttpMethod.Patch, "lol-champ-select/v1/session/my-selection", new { spell1Id, spell2Id }, ct);
    }

    public async Task ImportItemsAsync(BuildProfile profile, Dataset dataset, CancellationToken ct = default, FinalLoadoutTarget? target = null)
    {
        dataset.Validate(profile, requireRunes: false);
        await EnsureProfileChampionAsync(profile, ct, target);
        var summonerId = await CurrentSummonerIdAsync(ct);
        var root = _installDirectory ?? throw new InvalidOperationException("Indica el lockfile en Ruta de League para localizar la carpeta de instalación.");
        var champion = dataset.Champions.Single(c => c.Id == profile.ChampionId);
        if (string.IsNullOrEmpty(champion.Key) || !champion.Key.All(char.IsAsciiLetterOrDigit))
            throw new InvalidDataException("El identificador de carpeta del campeón es inválido.");
        var directory = Path.Combine(root, "Config", "Champions", champion.Key, "Recommended");
        var uid = $"draftoptimizer-{profile.ChampionId}-{profile.ItemSetPosition}";
        var title = profile.LeagueItemSetTitle(champion.Name);
        var set = new
        {
            uid, title, type = "custom", map = profile.AssociatedMaps switch { [11] => "SR", [12] => "HA", _ => "any" }, mode = "any", associatedMaps = profile.AssociatedMaps,
            associatedChampions = new[] { profile.ChampionId }, preferredItemSlots = Array.Empty<object>(), sortrank = 0,
            blocks = profile.Blocks.Select(b => new { type = ItemBlockText.CleanTitle(b.Name), hideIfSummonerSpell = b.HideIfSummonerSpell, showIfSummonerSpell = b.ShowIfSummonerSpell, items = b.Items.GroupBy(i => i).Select(g => new { id = g.Key.ToString(), count = g.Count() + (g.Key == GuardianAngelItemId ? 1 : 0) }) })
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(set, Json.Options);
        Directory.CreateDirectory(directory);
        var destination = Path.Combine(directory, uid + ".json");
        var temporary = Path.Combine(directory, $"{uid}-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes, ct);
            await EnsureProfileChampionAsync(profile, ct, target);
            await EnsureCurrentSummonerAsync(summonerId, ct);
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
            RemovePreviousItemSets(directory, destination, title);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static void RemovePreviousItemSets(string directory, string destination, string title)
    {
        foreach (var path in Directory.EnumerateFiles(directory, "*.json"))
        {
            if (string.Equals(path, destination, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllBytes(path));
                var set = document.RootElement;
                if (set.ValueKind != JsonValueKind.Object || !set.TryGetProperty("title", out var name) ||
                    name.ValueKind != JsonValueKind.String) continue;
                var previousTitle = name.GetString();
                var filename = Path.GetFileNameWithoutExtension(path);
                const string legacyPrefix = "draftoptimizer-";
                var legacy = previousTitle == title["DF: ".Length..] &&
                    filename.StartsWith(legacyPrefix, StringComparison.OrdinalIgnoreCase) &&
                    Guid.TryParseExact(filename[legacyPrefix.Length..], "D", out _) &&
                    set.TryGetProperty("uid", out var uid) && uid.ValueKind == JsonValueKind.String &&
                    string.Equals(uid.GetString(), filename, StringComparison.OrdinalIgnoreCase);
                if (previousTitle == title || legacy) File.Delete(path);
            }
            catch (JsonException) { /* Leave unrecognized files in place. */ }
            catch (FileNotFoundException) { /* Another import already removed this file. */ }
        }
    }

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var client = _client ?? throw new InvalidOperationException("Conecta primero con League.");
        if (path.StartsWith('/') || path.Contains(":") || path.Contains("..")) throw new ArgumentException("Ruta LCU inválida.");
        using var request = new HttpRequestMessage(method, path);
        if (body != null) request.Content = JsonContent.Create(body, options: Json.Options);
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized) Disconnect();
            if (path == "lol-perks/v1/pages" && method == HttpMethod.Post && response.StatusCode == HttpStatusCode.BadRequest)
            {
                var detail = await response.Content.ReadAsStringAsync(ct);
                ErrorLog.Write("League rechazó crear página de runas", new InvalidDataException(detail.Length > 1000 ? detail[..1000] : detail));
                if (detail.Contains("Maximum pages reached", StringComparison.OrdinalIgnoreCase))
                    throw new RunePageLimitException();
                throw new HttpRequestException("League rechazó crear la página de runas (HTTP 400). Comprueba que las runas elegidas estén disponibles y pulsa Reintentar.", null, response.StatusCode);
            }
            var message = $"League rechazó {method} {path}: HTTP {(int)response.StatusCode}.";
            throw new HttpRequestException(message, null, response.StatusCode);
        }
        var text = await response.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(text)) return JsonSerializer.SerializeToElement(new { });
        using var parsed = JsonDocument.Parse(text);
        return parsed.RootElement.Clone();
    }
    public void Disconnect() { _client?.Dispose(); _client = null; _installDirectory = null; }
    public void Dispose() => Disconnect();

    private sealed class RunePageLimitException() : HttpRequestException(
        "League alcanzó el límite de páginas de runas y no se encontró una página editable para reemplazar.",
        null, HttpStatusCode.BadRequest);
}
