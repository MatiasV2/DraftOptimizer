using DraftOptimizer.Core;
using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace DraftOptimizer;

public sealed partial class MainWindow
{
    private readonly DispatcherTimer _sharedDatasetTimer = new() { Interval = TimeSpan.FromMinutes(5) };
    private string? _sharedDatasetVersion;

    private void InitializeSharedDatasetReader()
    {
        _sharedDatasetTimer.Tick += async (_, _) =>
        {
            if (!_firebase.CanPublishDataset && !_busy) await LoadDataAsync();
        };
        Closed += (_, _) => _sharedDatasetTimer.Stop();
        _sharedDatasetTimer.Start();
    }

    private async Task ApplySharedDatasetAsync()
    {
        DataText.Text = "Consultando dataset compartido de Firestore…";
        var shared = await Task.Run(() => _firebase.LoadSharedDatasetAsync(
            Path.Combine(_directory, "cache", "shared-diamond-7-days.json"), _closed.Token), _closed.Token);
        if (_firebase.CanPublishDataset || _closed.IsCancellationRequested) return;
        if (shared.Version != _sharedDatasetVersion || _context == null)
        {
            DataText.Text = "Preparando estadísticas compartidas…";
            var (data, context) = await Task.Run(() => (new Dataset(shared.Payload), new Dataset(shared.Payload)), _closed.Token);
            if (_firebase.CanPublishDataset || _closed.IsCancellationRequested)
            {
                data.Dispose();
                context.Dispose();
                return;
            }
            BindCatalog(data);
            _context?.Dispose();
            _context = context;
            _sharedDatasetVersion = shared.Version;
            _lastSuggestions = null;
            RefreshSuggestions();
            RefreshSimulation();
        }
        DataText.Text = $"Diamante+ · últimos 7 días · {_data?.Date} · {(shared.Cached ? "caché compartida" : "Firestore")}";
        if (_profilesValid && _favoritesValid) Notice.Visibility = System.Windows.Visibility.Collapsed;
    }
}
