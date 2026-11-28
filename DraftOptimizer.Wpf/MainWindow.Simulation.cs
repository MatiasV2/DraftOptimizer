using System.Windows.Threading;
using DraftOptimizer.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DraftOptimizer;
public sealed partial class MainWindow
{
    private readonly DraftSimulation _simulation = new();
    private readonly ObservableCollection<ChampionListItem> _simulationRows = [];
    private readonly Dictionary<int, ChampionListItem> _simulationRowCache = [];
    private bool _simulationUpdating, _simulationReady, _simulationActive;
    private DraftSession? _simulationLiveDraft;
    private string? _simulationLiveKey;
    private bool _simulationClientConnected;
    private static readonly SimulationRoleOption[] SimulationRoles =
    [
        new(Role.Top, "Superior"), new(Role.Jungle, "Jungla"), new(Role.Middle, "Medio"),
        new(Role.Bottom, "Inferior"), new(Role.Support, "Soporte")
    ];
    private sealed record SimulationRoleOption(Role Role, string Label);
    private sealed record SimulationTeamCard(string Name, string Position, Uri? Portrait);

    private CancellationTokenSource? _simulationCancellation;
    private long _simulationVersion;
    private readonly DispatcherTimer _simulationSearchDelay = new() { Interval = TimeSpan.FromMilliseconds(180) };

    private void InitializeSimulation()
    {
        SimulationCandidates.ItemsSource = _simulationRows;
        _simulationSearchDelay.Tick += (_, _) => { _simulationSearchDelay.Stop(); RefreshSimulation(); };
        Closed += (_, _) => _simulationSearchDelay.Stop();
        _simulationReady = true;
    }
    private void MainTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_simulationReady || sender is not TabControl tabs || !ReferenceEquals(e.Source, tabs)) return;
        bool active = ReferenceEquals(tabs.SelectedItem, SimulationTab);
        if (active == _simulationActive) return;
        _simulationActive = active;
        if (active) Dispatcher.InvokeAsync(() => UpdateSimulationFromClient(force: true));
        else { _simulationSearchDelay.Stop(); _simulationCancellation?.Cancel(); ++_simulationVersion; }
    }
    private void SimulationSyncChanged(object sender, RoutedEventArgs e)
    {
        if (!_simulationReady) return;
        UpdateSimulationFromClient(force: true);
    }

    private void UpdateSimulationFromClient(bool force = false)
    {
        if (!_simulationReady || !_simulationActive) return;
        if (SimulationSyncBox.IsChecked != true)
        {
            _simulationLiveDraft = null;
            _simulationLiveKey = null;
            if (force) RefreshSimulation();
            return;
        }

        var snapshot = _draft is { } draft ? DraftSimulation.FromClient(draft) : null;
        var key = snapshot == null ? null : Json.Write(snapshot);
        var connected = _lcu.Connected;
        if (!force && key == _simulationLiveKey && connected == _simulationClientConnected) return;
        _simulationLiveDraft = snapshot;
        _simulationLiveKey = key;
        _simulationClientConnected = connected;
        RefreshSimulation();
    }

    private static void SetSimulationWinrate(TextBlock label, double? winrate)
    {
        label.Text = winrate is { } value ? value.ToString("P1") : "—";
        var color = Color.FromRgb(166, 181, 201);
        if (winrate is { } probability)
        {
            var position = Math.Clamp(probability, 0, 1);
            var amber = Color.FromRgb(244, 200, 97);
            var from = position < 0.5 ? Color.FromRgb(242, 113, 121) : amber;
            var to = position < 0.5 ? amber : Color.FromRgb(70, 212, 155);
            var weight = position < 0.5 ? position * 2 : position * 2 - 1;
            byte Blend(byte start, byte end) => (byte)Math.Round(start + (end - start) * weight);
            color = Color.FromRgb(Blend(from.R, to.R), Blend(from.G, to.G), Blend(from.B, to.B));
        }
        label.Foreground = new SolidColorBrush(color);
    }

    private void ShowSimulationTeams(DraftSession draft, DraftComposition? composition)
    {
        SimulationTeamCard[] Cards(IEnumerable<Player> players, TeamComposition? team) => players.Select(player =>
        {
            var champion = _data?.Champions.FirstOrDefault(item => item.Id == player.ChampionId);
            var known = Roles.TryParse(player.AssignedPosition, out var assigned);
            var estimated = team?.Picks.FirstOrDefault(pick => pick.Value == player.ChampionId);
            Role? role = known ? assigned : estimated is { Value: > 0 } pick ? pick.Key : null;
            var position = role is { } value ? SimulationRoles[(int)value].Label : "Línea desconocida";
            if (!known && role.HasValue) position += " · probable";
            var portrait = champion == null || _data == null ? null : new Uri($"https://ddragon.leagueoflegends.com/cdn/{_data.Patch}/img/champion/{champion.Key}.png");
            return new SimulationTeamCard(champion?.Name ?? $"Campeón {player.ChampionId}", position, portrait);
        }).ToArray();

        SimulationBluePicks.ItemsSource = Cards(draft.MyTeam, composition?.Allies);
        SimulationRedPicks.ItemsSource = Cards(draft.TheirTeam, composition?.Enemies);
    }
    private void SetChampionPresentation(ListBox view, bool portraits)
    {
        var template = (DataTemplate)Root.Resources[portraits ? "ChampionPortraitTemplate" : "ChampionRowTemplate"];
        var panel = (ItemsPanelTemplate)Root.Resources[portraits ? "ChampionPortraitsPanel" : "ChampionRowsPanel"];
        if (ReferenceEquals(view.ItemTemplate, template)) return;
        var selected = view.SelectedItem;
        // A mode change is explicit; regular metric updates retain the same view and containers.
        view.ItemTemplate = template;
        view.ItemsPanel = panel;
        view.SelectedItem = selected;
    }
    private void PortraitToggled(object sender, RoutedEventArgs e)
    {
        if (SuggestionsList != null && PortraitToggle != null) SetChampionPresentation(SuggestionsList, PortraitToggle.IsChecked == true);
    }
    private void SimulationPortraitToggled(object sender, RoutedEventArgs e)
    {
        if (SimulationCandidates != null && SimulationPortraitToggle != null) SetChampionPresentation(SimulationCandidates, SimulationPortraitToggle.IsChecked == true);
    }
    private void SimulationRoleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_simulationUpdating) RefreshSimulation();
    }
    private void SimulationSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!_simulationReady || !_simulationActive) return;
        _simulationCancellation?.Cancel(); ++_simulationVersion;
        _simulationSearchDelay.Stop(); _simulationSearchDelay.Start();
    }
    private void SimulationPickClick(object sender, RoutedEventArgs e)
    {
        if (SimulationCandidates.SelectedItem is ChampionListItem selected) ConfirmSimulationPick(selected);
    }

    private void SimulationCandidateDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || !SimulationPickButton.IsEnabled ||
            e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(SimulationCandidates, source) is not ListBoxItem { Content: ChampionListItem candidate }) return;

        e.Handled = true;
        ConfirmSimulationPick(candidate);
    }

    private void ConfirmSimulationPick(ChampionListItem selected)
    {
        if (SimulationSyncBox.IsChecked == true || !SimulationPickButton.IsEnabled ||
            SimulationRoleBox.SelectedItem is not SimulationRoleOption { Role: var role }) return;
        try { _simulation.Pick(selected.Champion.Id, role); RefreshSimulation(); }
        catch (InvalidOperationException ex) { Show("No se pudo seleccionar", ex.Message, InfoBarSeverity.Warning); }
    }

    private void SimulationUndoClick(object sender, RoutedEventArgs e) { _simulation.Undo(); RefreshSimulation(); }
    private void SimulationResetClick(object sender, RoutedEventArgs e) { _simulation.Reset(); RefreshSimulation(); }
    private void RefreshSimulation() => _ = RefreshSimulationAsync();
    private async Task RefreshSimulationAsync()
    {
        if (!_simulationReady || !_simulationActive || _simulationUpdating || _closed.IsCancellationRequested) return;
        _simulationCancellation?.Cancel();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
        _simulationCancellation = cancellation;
        var version = ++_simulationVersion;
        _simulationUpdating = true;
        try
        {
            var synced = SimulationSyncBox.IsChecked == true;
            var live = _simulationLiveDraft;
            var prior = SimulationRoleBox.SelectedItem as SimulationRoleOption;
            var available = synced ? SimulationRoles : SimulationRoles.Where(option => _simulation.CanUseRole(option.Role)).ToArray();
            if (SimulationRoleBox.ItemsSource is not SimulationRoleOption[] currentRoles || !currentRoles.SequenceEqual(available))
                SimulationRoleBox.ItemsSource = available;
            SimulationRoleBox.SelectedItem = prior != null && available.Contains(prior) ? prior : available.FirstOrDefault();

            SimulationBlueHeading.Text = synced ? "Tu equipo" : "Equipo azul";
            SimulationRedHeading.Text = synced ? "Equipo enemigo" : "Equipo rojo";
            SimulationManualActions.Visibility = synced ? Visibility.Collapsed : Visibility.Visible;
            SimulationTurnText.Text = synced
                ? live != null ? "Draft en vivo · el candidato ocupa la línea elegida."
                    : _simulationClientConnected ? "Esperando la selección de campeones de League." : "Abre League para sincronizar el draft."
                : _simulation.Complete ? "Draft completo · deshaz un pick para probar otra variante."
                    : $"Pick {_simulation.Picks.Count + 1}/10 · equipo {(_simulation.NextSide == 0 ? "azul" : "rojo")} · orden 1–2–2–2–2–1";
            SimulationPickButton.IsEnabled = false;
            _simulationUpdating = false;

            var data = _data;
            var context = _context;
            var search = SimulationSearchBox.Text.Trim();
            var side = _simulation.NextSide;
            var session = synced ? live : _simulation.Session(side < 0 ? 0 : side);
            var summary = synced ? live : _simulation.Session(0);
            var used = session?.Unavailable() ?? [];
            var selectedRole = (SimulationRoleBox.SelectedItem as SimulationRoleOption)?.Role;
            bool Current() => !cancellation.IsCancellationRequested && version == _simulationVersion && _simulationActive &&
                ReferenceEquals(data, _data) && ReferenceEquals(context, _context);

            DraftComputationResult? summaryWork = null;
            if (data != null && summary != null)
                summaryWork = await DraftComputation.CalculateAsync(data, context, Role.Middle, summary, null, true, true,
                    cancellation.Token, calculateSuggestions: false);
            if (!Current()) return;
            ShowSimulationTeams(summary ?? new DraftSession(), summaryWork?.Composition);
            var winrate = summaryWork?.Analysis?.Winrate;
            SetSimulationWinrate(SimulationBlueWinrate, winrate);
            SetSimulationWinrate(SimulationRedWinrate, 1 - winrate);

            DraftComputationResult? work = null;
            if (data != null && selectedRole is { } requestedRole && (!synced || live != null))
                work = await DraftComputation.CalculateAsync(data, context, requestedRole, session, null, true, false, cancellation.Token);
            if (!Current()) return;
            var rows = new List<ChampionListItem>();
            if (data != null && selectedRole is { } role && work != null)
            {
                var recommendations = work.Suggestions.ToDictionary(s => s.Champion.Id);
                foreach (var champion in data.Champions.Where(c => !used.Contains(c.Id) && c.Name.Contains(search, StringComparison.OrdinalIgnoreCase)))
                {
                    if (!_simulationRowCache.TryGetValue(champion.Id, out var row)) _simulationRowCache[champion.Id] = row = new(champion);
                    row.SetPortraitPatch(data.Patch);
                    row.SetConfidencePlacement(work.Placements.TryGetValue(champion.Id, out var placement) ? placement : null);
                    row.Update(champion, role, false, true, recommendations.GetValueOrDefault(champion.Id), false);
                    rows.Add(row);
                }
            }
            SimulationPickButton.IsEnabled = data != null && !synced && !_simulation.Complete;
            IncrementalCollection.Synchronize(_simulationRows, rows.OrderByDescending(r => r.Recommendation?.Score ?? -1).ThenByDescending(r => r.Recommendation?.Games ?? 0).ThenBy(r => r.Champion.Name).ToList());
            if (synced && live == null) SimulationMetricText.Text = "";
            else if (data == null) SimulationMetricText.Text = "Cargando catálogo…";
            else if (summaryWork?.Analysis is { } result)
            {
                var first = synced ? "aliado" : "azul";
                SimulationMetricText.Text = $"Rango de WR {first} {result.ConfidenceLower:P1}–{result.ConfidenceUpper:P1} · {result.MatchupPairs} cruces / {result.SynergyPairs} sinergias.";
            }
            else if (summary?.HasCompositionPicks != true)
                SimulationMetricText.Text = "La lista se ordena por confianza del WR y partidas en la línea elegida hasta que haya picks.";
            else SimulationMetricText.Text = "Falta contexto de 30 días para calcular las métricas del draft.";

        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        { Show("Simulación no disponible", ex.Message, InfoBarSeverity.Warning); }
        finally
        {
            if (ReferenceEquals(_simulationCancellation, cancellation))
            {
                _simulationUpdating = false;
                _simulationCancellation = null;
            }
            cancellation.Dispose();
        }
    }
}



