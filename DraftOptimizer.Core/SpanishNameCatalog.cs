using System.Text.Json;

namespace DraftOptimizer.Core;

public sealed record LocalizedCatalog(
    IReadOnlyDictionary<(string Table, int Id), string> Names,
    IReadOnlyDictionary<int, int[]>? ShopItemMaps);

/// <summary>Loads Latin American Spanish names and item maps from Data Dragon, with a patch-local disk cache.</summary>
public sealed class SpanishNameCatalog(HttpClient http, string cacheDirectory)
{
    private sealed record CacheEntry(Dictionary<string, string> Names, Dictionary<int, int[]>? ShopItemMaps);

    public async Task<LocalizedCatalog> LoadAsync(string version, CancellationToken ct = default)
    {
        Directory.CreateDirectory(cacheDirectory);
        var cachePath = Path.Combine(cacheDirectory, $"catalog-es_MX-{version}.json");
        LocalizedCatalog? cached = null;
        if (File.Exists(cachePath))
        {
            try
            {
                cached = Parse(await File.ReadAllTextAsync(cachePath, ct).ConfigureAwait(false));
                if (cached.ShopItemMaps != null) return cached;
            }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException) { }
        }

        var baseUrl = $"https://ddragon.leagueoflegends.com/cdn/{Uri.EscapeDataString(version)}/data/es_MX";
        var itemTask = http.GetStringAsync($"{baseUrl}/item.json", ct);
        var runeTask = http.GetStringAsync($"{baseUrl}/runesReforged.json", ct);
        try { await Task.WhenAll(itemTask, runeTask).ConfigureAwait(false); }
        catch (Exception ex) when ((ex is HttpRequestException or OperationCanceledException) && !ct.IsCancellationRequested)
        {
            if (cached != null) return cached;
            var legacyPath = Path.Combine(cacheDirectory, $"names-es_MX-{version}.json");
            if (!File.Exists(legacyPath)) throw;
            var legacyJson = await File.ReadAllTextAsync(legacyPath, ct).ConfigureAwait(false);
            var legacyNames = JsonSerializer.Deserialize<Dictionary<string, string>>(legacyJson)
                ?? throw new InvalidDataException("Catálogo español vacío.");
            return new(ParseNames(legacyNames), null);
        }
        var names = new Dictionary<(string Table, int Id), string>();
        var shopItemMaps = new Dictionary<int, int[]>();
        using (var items = JsonDocument.Parse(await itemTask.ConfigureAwait(false)))
        foreach (var item in items.RootElement.GetProperty("data").EnumerateObject())
        {
            if (!int.TryParse(item.Name, out var id)) continue;
            if (item.Value.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } translated)
                names[("itemData", id)] = translated;
            if (item.Value.TryGetProperty("inStore", out var inStore) && inStore.ValueKind == JsonValueKind.False)
                continue;
            if (!item.Value.TryGetProperty("gold", out var gold) || gold.ValueKind != JsonValueKind.Object
                || !gold.TryGetProperty("purchasable", out var purchasable) || purchasable.ValueKind != JsonValueKind.True
                || !item.Value.TryGetProperty("maps", out var maps) || maps.ValueKind != JsonValueKind.Object)
                continue;

            var enabledMaps = maps.EnumerateObject()
                .Where(map => map.Value.ValueKind == JsonValueKind.True && int.TryParse(map.Name, out _))
                .Select(map => int.Parse(map.Name)).ToArray();
            if (enabledMaps.Length > 0) shopItemMaps[id] = enabledMaps;
        }

        using (var runes = JsonDocument.Parse(await runeTask.ConfigureAwait(false)))
        foreach (var path in runes.RootElement.EnumerateArray())
        {
            foreach (var slot in path.GetProperty("slots").EnumerateArray())
            foreach (var rune in slot.GetProperty("runes").EnumerateArray())
                AddRune(rune);
            AddRune(path);
        }

        AddShardNames(names);
        var cache = new CacheEntry(names.ToDictionary(p => $"{p.Key.Table}:{p.Key.Id}", p => p.Value), shopItemMaps);
        var temporary = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(cache), ct).ConfigureAwait(false);
            File.Move(temporary, cachePath, true);
        }
        finally { if (File.Exists(temporary)) { try { File.Delete(temporary); } catch (IOException) { } } }
        return new(names, shopItemMaps);

        void AddRune(JsonElement rune)
        {
            if (rune.TryGetProperty("id", out var idNode) && idNode.TryGetInt32(out var id) &&
                rune.TryGetProperty("name", out var nameNode) && nameNode.GetString() is { Length: > 0 } translated)
                names[("runeData", id)] = translated;
        }
    }

    private static LocalizedCatalog Parse(string json)
    {
        var cache = JsonSerializer.Deserialize<CacheEntry>(json);
        if (cache?.Names == null)
            throw new InvalidDataException("Catálogo español vacío.");
        return new(ParseNames(cache.Names), cache.ShopItemMaps);
    }

    private static Dictionary<(string Table, int Id), string> ParseNames(Dictionary<string, string> values)
    {
        var names = new Dictionary<(string Table, int Id), string>();
        foreach (var (key, name) in values)
        {
            var split = key.LastIndexOf(':');
            if (split <= 0 || !int.TryParse(key.AsSpan(split + 1), out var id) || string.IsNullOrWhiteSpace(name)) continue;
            names[(key[..split], id)] = name;
        }
        AddShardNames(names);
        if (names.Count < 100) throw new InvalidDataException("El catálogo español está incompleto.");
        return names;
    }

    private static void AddShardNames(Dictionary<(string Table, int Id), string> names)
    {
        names[("statShardData", 5001)] = "Vida progresiva";
        names[("statShardData", 5005)] = "Velocidad de ataque";
        names[("statShardData", 5007)] = "Aceleración de habilidad";
        names[("statShardData", 5008)] = "Fuerza adaptable";
        names[("statShardData", 5010)] = "Velocidad de movimiento";
        names[("statShardData", 5011)] = "Vida";
        names[("statShardData", 5013)] = "Tenacidad y resistencia a ralentizaciones";
    }
}
