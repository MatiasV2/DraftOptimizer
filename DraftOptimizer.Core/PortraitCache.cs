using System.Buffers;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Channels;

namespace DraftOptimizer.Core;

public sealed class PortraitCache(HttpClient http, string directory, int concurrency = 4) : IDisposable
{
    public static TimeSpan MaxAge => TimeSpan.FromDays(7);
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];

    private readonly SemaphoreSlim _slots = new(Math.Max(1, concurrency));
    private readonly CancellationTokenSource _shutdown = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<string>>> _pending = new();
    private readonly Channel<string> _log = Channel.CreateUnbounded<string>(new() { SingleReader = true });
    private Task? _logWriter;
    private readonly object _logGate = new();
    private sealed record Validators(string? ETag, DateTimeOffset? LastModified);

    public async Task<string> GetAsync(string url, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.IsDefaultPort ||
            (uri.Host != "ddragon.leagueoflegends.com" &&
             !(uri.Host == "raw.communitydragon.org" && uri.AbsolutePath.StartsWith("/latest/game/assets/perks/statmods/", StringComparison.Ordinal))))
            throw new ArgumentException("Retrato no válido.", nameof(url));
        ct.ThrowIfCancellationRequested();
        var job = _pending.GetOrAdd(url, key => new(() => Task.Run(async () =>
        {
            try { return await FetchAsync(key, _shutdown.Token).ConfigureAwait(false); }
            finally { _pending.TryRemove(key, out _); }
        }), LazyThreadSafetyMode.ExecutionAndPublication));
        return await job.Value.WaitAsync(ct).ConfigureAwait(false);
    }

    public void RecordReuse(string url, DateTime? validatedAtUtc) =>
        Record(url, validatedAtUtc.HasValue ? "memoria" : "solicitud_compartida", validatedAtUtc);

    private void Record(string url, string result, DateTime? validatedAtUtc)
    {
        if (!_log.Writer.TryWrite(JsonSerializer.Serialize(new
        {
            requestedAtUtc = DateTime.UtcNow, url, result, validatedAtUtc
        }))) return;
        lock (_logGate) _logWriter ??= Task.Run(WriteLogAsync);
    }

    private async Task WriteLogAsync()
    {
        while (await _log.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            await Task.Delay(100).ConfigureAwait(false);
            var batch = new StringBuilder();
            while (_log.Reader.TryRead(out var line)) batch.AppendLine(line);
            try
            {
                Directory.CreateDirectory(directory);
                await File.AppendAllTextAsync(Path.Combine(directory, $"requests-{DateTime.UtcNow:yyyy-MM-dd}.jsonl"),
                    batch.ToString()).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private async Task<string> FetchAsync(string url, CancellationToken ct)
    {
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url))) + ".png";
        var path = Path.Combine(directory, name);
        var metadata = path + ".json";
        DateTime? validatedAt = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;
        if (validatedAt > DateTime.UtcNow - MaxAge)
        {
            Record(url, "cache_vigente", validatedAt);
            return path;
        }
        await _slots.WaitAsync(ct).ConfigureAwait(false);
        string? temporary = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            ct = timeout.Token;
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (validatedAt.HasValue && File.Exists(metadata))
            {
                try
                {
                    var validators = JsonSerializer.Deserialize<Validators>(await File.ReadAllTextAsync(metadata, ct).ConfigureAwait(false));
                    if (EntityTagHeaderValue.TryParse(validators?.ETag, out var tag)) request.Headers.IfNoneMatch.Add(tag);
                    request.Headers.IfModifiedSince = validators?.LastModified;
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
            }
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotModified && validatedAt.HasValue && File.Exists(path))
            {
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
                Record(url, "revalidada_sin_cambios", validatedAt);
                return path;
            }
            response.EnsureSuccessStatusCode();
            const int limit = 2 * 1024 * 1024;
            if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("Retrato demasiado grande.");
            await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var header = new byte[PngSignature.Length];
            if (await input.ReadAtLeastAsync(header, header.Length, false, ct).ConfigureAwait(false) != header.Length ||
                !header.AsSpan().SequenceEqual(PngSignature))
                throw new InvalidDataException("Retrato PNG inválido.");

            Directory.CreateDirectory(directory);
            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            {
                await output.WriteAsync(header, ct).ConfigureAwait(false);
                var buffer = ArrayPool<byte>.Shared.Rent(16384);
                try
                {
                    var length = header.Length;
                    int read;
                    while ((read = await input.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) > 0)
                    {
                        length += read;
                        if (length > limit) throw new InvalidDataException("Retrato demasiado grande.");
                        await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    }
                    if (response.Content.Headers.ContentLength is long expected && length != expected)
                        throw new InvalidDataException("Retrato incompleto.");
                }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
            }
            ct.ThrowIfCancellationRequested();
            // Invalidate old validators before replacing the image so they cannot describe different bytes.
            File.Delete(metadata);
            File.Move(temporary, path, true); temporary = null;
            try
            {
                var validators = new Validators(response.Headers.ETag?.ToString(), response.Content.Headers.LastModified);
                if (validators.ETag != null || validators.LastModified.HasValue)
                    await File.WriteAllTextAsync(metadata, JsonSerializer.Serialize(validators), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException) { }
            Record(url, validatedAt.HasValue ? "actualizada" : "descargada", validatedAt);
            return path;
        }
        catch (Exception ex) when (validatedAt.HasValue && File.Exists(path) && !_shutdown.IsCancellationRequested &&
            (ex is OperationCanceledException || ex is HttpRequestException httpError &&
             (httpError.StatusCode is null or HttpStatusCode.TooManyRequests || (int)httpError.StatusCode >= 500)))
        {
            Record(url, "cache_anterior_por_fallo", validatedAt);
            return path;
        }
        catch
        {
            Record(url, "fallo", validatedAt);
            throw;
        }
        finally { if (temporary != null) { try { File.Delete(temporary); } catch (IOException) { } } _slots.Release(); }
    }
    public void Dispose()
    {
        _shutdown.Cancel();
        lock (_logGate)
        {
            _log.Writer.TryComplete();
            _logWriter?.GetAwaiter().GetResult();
        }
    }
}
