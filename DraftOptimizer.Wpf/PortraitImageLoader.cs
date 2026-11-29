using DraftOptimizer.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace DraftOptimizer;

// Cache access stays on the WPF dispatcher. Finished bitmaps are frozen before publication.
internal sealed class PortraitImageLoader : IDisposable
{
    private const int DownloadConcurrency = 4;
    private readonly Dictionary<string, Task<(BitmapImage Bitmap, DateTime ExpiresAt)>> _images = new(StringComparer.Ordinal);
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _closed = new();
    private readonly PortraitCache _files;

    public PortraitImageLoader(HttpClient http, string directory)
    {
        _http = http;
        _files = new(http, directory, DownloadConcurrency);
    }

    public async Task<BitmapImage?> GetAsync(string url)
    {
        if (_closed.IsCancellationRequested) return null;
        if (!_images.TryGetValue(url, out var pending) ||
            (pending.IsCompletedSuccessfully && pending.Result.ExpiresAt <= DateTime.UtcNow))
        {
            if (_images.Count >= 256) _images.Remove(_images.Keys.First());
            _images[url] = pending = LoadAsync(url, _closed.Token);
        }
        else
        {
            _files.RecordReuse(url, pending.IsCompletedSuccessfully ? pending.Result.ExpiresAt - PortraitCache.MaxAge : null);
        }
        try
        {
            return (await pending).Bitmap;
        }
        catch (Exception ex) when (ImageUnavailable(ex))
        {
            if (_images.TryGetValue(url, out var current) && ReferenceEquals(current, pending))
                _images.Remove(url);
            return null;
        }
    }

    private async Task<(BitmapImage Bitmap, DateTime ExpiresAt)> LoadAsync(string url, CancellationToken ct)
    {
        string path;
        try
        {
            path = await _files.GetAsync(url, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && IsTransient(ex))
        {
            await Task.Delay(350, ct).ConfigureAwait(false);
            path = await _files.GetAsync(url, ct).ConfigureAwait(false);
        }

        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var expiresAt = File.GetLastWriteTimeUtc(file.SafeFileHandle) + PortraitCache.MaxAge;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = file;
        bitmap.DecodePixelWidth = 72;
        bitmap.EndInit();
        bitmap.Freeze();
        return (bitmap, expiresAt);
    }

    private static bool ImageUnavailable(Exception ex) =>
        ex is OperationCanceledException or HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or FormatException or NotSupportedException;

    private static bool IsTransient(Exception ex) =>
        ex is HttpRequestException error &&
        (error.StatusCode is HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout);

    public void Dispose()
    {
        _closed.Cancel();
        _files.Dispose();
        _http.Dispose();
    }
}
