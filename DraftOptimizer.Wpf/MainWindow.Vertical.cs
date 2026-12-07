using DraftOptimizer.Core;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace DraftOptimizer;

public sealed partial class MainWindow
{
    private sealed record MatchRow(string Champion, string Mark, string Color, string? Name = null);
    private const string Muted = "#A6B5C9";
    private double _fullWidth;
    private WindowState _fullState;
    private enum ExportPart { Runes, Items, Spells }
    private sealed class ExportReceipt(BuildProfile profile, string state, FinalLoadoutTarget? target)
    {
        public BuildProfile Profile { get; } = profile;
        public FinalLoadoutTarget? Target { get; } = target;
        public string State { get; set; } = state;
    }
    private readonly Dictionary<ExportPart, ExportReceipt> _receipts = [];

    private void ToggleVerticalView(object sender, RoutedEventArgs e)
    {
        bool opening = VerticalView.Visibility != Visibility.Visible;
        if (opening)
        {
            _fullState = WindowState;
            _fullWidth = RestoreBounds.Width > 0 ? RestoreBounds.Width : Width;
            WindowState = WindowState.Normal;
            MinWidth = 340;
            Width = 400;
        }
        else
        {
            MinWidth = 940;
            Width = _fullWidth;
            WindowState = _fullState;
        }
        FullView.Visibility = opening ? Visibility.Collapsed : Visibility.Visible;
        VerticalView.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
        BackToVerticalList(sender, e);
        RefreshSuggestions();
    }

    private void BackToVerticalList(object sender, RoutedEventArgs e)
    {
        VerticalDetail.Visibility = Visibility.Collapsed;
        VerticalPicker.Visibility = Visibility.Visible;
        VerticalList.SelectedItem = null;
        UpdateVerticalList();
    }

    private void UpdateVerticalList()
    {
        if (VerticalView.Visibility != Visibility.Visible || VerticalPicker.Visibility != Visibility.Visible) return;
        var rows = _championRows.Where(row => row.Available && row.Recommendation != null).ToArray();
        VerticalList.ItemsSource = rows;
        VerticalEmpty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void VerticalChampionChosen(object sender, SelectionChangedEventArgs e)
    {
        if (VerticalList.SelectedItem is not ChampionListItem row) return;
        SuggestionsList.SelectedItem = row;
        ChampionBox.SelectedItem = row.Champion;
        VerticalPicker.Visibility = Visibility.Collapsed;
        VerticalDetail.Visibility = Visibility.Visible;
        VerticalDetail.ScrollToTop();
        UpdateChampionDetails();
    }

    private void UpdateVerticalDetail(Champion champion, Role role)
    {
        VerticalChampion.Text = champion.Name;
        VerticalRole.Text = $"· {(_aramRoleMode ? "ARAM" : role.ToString())}";
        VerticalFavorite.Text = _favorites.ForRole(role).Contains(champion.Id) ? "★" : "☆";
        var profile = _previewProfile;
        if (profile?.ChampionId != champion.Id || profile.Role != role || profile.IsAram != _aramRoleMode) profile = null;
        VerticalRunes.Content = profile is { Perks.Length: > 0 }
            ? OptionContent("", profile, showSpells: false) : new TextBlock { Text = "Runas pendientes" };
        VerticalSpells.Children.Clear();
        AddSpellIcons(VerticalSpells, profile?.SpellsFor(_favorites.FlashKey) ?? default, 27);
        if (VerticalSpells.Children.Count == 0)
            VerticalSpells.Children.Add(new TextBlock { Text = "Hechizos pendientes" });
        UpdateVerticalReceipts();
    }

    private void UpdateChampionDetails()
    {
        if (_data == null || PreviewChampion is not { } champion)
        {
            PreparationTeams.Visibility = Visibility.Collapsed;
            return;
        }
        var role = PreviewRole;
        if (!ShowingLockedDraft && VerticalDetail.IsVisible) UpdateVerticalDetail(champion, role);
        var composition = _draft == null || _aramRoleMode ? null : DraftRoleInference.Infer(_data, _context, _draft, role);
        var analyzer = _context == null ? null : new DraftAnalyzer(_data, _context);
        MatchRow[] Rows(bool enemy)
        {
            if (_aramRoleMode)
            {
                var team = enemy ? _draft?.TheirTeam.AsEnumerable() : _draft?.MyTeam.Where(p => p.CellId != _draft.LocalPlayerCellId);
                var players = team?.ToArray() ?? [];
                return Enumerable.Range(0, enemy ? 5 : 4).Select(i => players.ElementAtOrDefault(i)?.VisibleChampion is > 0 and var id
                    ? new MatchRow(_data.NameOf(id), "Sin datos de ARAM", Muted, _data.NameOf(id)) : new MatchRow($"{(enemy ? "Enemigo" : "Aliado")} {i + 1}", "Sin seleccionar", Muted)).ToArray();
            }
            var side = enemy ? composition?.Enemies : composition?.Allies;
            return Enum.GetValues<Role>().Where(lane => enemy || lane != role).Select(lane =>
            {
                if (side == null || !side.Picks.TryGetValue(lane, out int id)) return new MatchRow(lane.ToString(), "Sin seleccionar", Muted);
                var favorable = analyzer?.HasPairAdvantage(champion.Id, role, id, lane, enemy);
                string mark = favorable switch
                {
                    true => enemy ? "Counter" : "Sinergia",
                    false => "",
                    null => "Sin datos"
                };
                var name = _data.NameOf(id);
                return new MatchRow($"{name} · {lane}{(side.InferredRoles.Contains(lane) ? " (estimado)" : "")}", mark, favorable == true ? "#78E0C4" : Muted, name);
            }).ToArray();
        }
        var allies = Rows(false);
        var enemies = Rows(true);
        VerticalAllies.ItemsSource = allies;
        VerticalEnemies.ItemsSource = enemies;
        PreparationAllies.ItemsSource = allies.Where(row => row.Name != null).ToArray();
        PreparationEnemies.ItemsSource = enemies.Where(row => row.Name != null).ToArray();
        PreparationTeams.Visibility = PreparationAllies.HasItems || PreparationEnemies.HasItems ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateVerticalReceipts()
    {
        if (VerticalDetail?.IsVisible != true) return;
        void UpdateRow(ExportPart part, string label, TextBlock text, Button retry)
        {
            var receipt = SelectedReceipt(part);
            var state = receipt?.State ?? "Pendiente";
            text.Text = $"{label} · {state}";
            retry.Visibility = state is "Pendiente" or "Error al exportar" ? Visibility.Visible : Visibility.Collapsed;
            retry.IsEnabled = !_busy && _loadout.Pending.IsCompleted && (receipt != null || MatchesSelection(_previewProfile));
        }
        UpdateRow(ExportPart.Runes, "Runas", RuneReceipt, RetryRune);
        UpdateRow(ExportPart.Items, "Build", ItemReceipt, RetryItem);
        UpdateRow(ExportPart.Spells, "Hechizos", SpellReceipt, RetrySpell);
    }

    private bool MatchesSelection(BuildProfile? profile) => profile != null &&
        profile.ChampionId == SelectedChampion?.Id && profile.Role == SelectedRole && profile.IsAram == _aramRoleMode;

    private ExportReceipt? SelectedReceipt(ExportPart part) =>
        _receipts.TryGetValue(part, out var receipt) && MatchesSelection(receipt.Profile) ? receipt : null;

    private async void RetryExportClick(object sender, RoutedEventArgs e)
    {
        var part = sender == RetryRune ? ExportPart.Runes : sender == RetryItem ? ExportPart.Items : ExportPart.Spells;
        var receipt = SelectedReceipt(part);
        var profile = receipt?.Profile ?? _previewProfile;
        if (_busy || !_loadout.Pending.IsCompleted || !MatchesSelection(profile) ||
            receipt?.State is not (null or "Pendiente" or "Error al exportar")) return;
        await RunAsync(() => ExportPartAsync(profile!, part, _closed.Token, receipt?.Target),
            "Exportación completada", showSuccess: false, alertOnFailure: true);
    }

    private async Task ExportPartAsync(BuildProfile profile, ExportPart part, CancellationToken ct, FinalLoadoutTarget? target = null)
    {
        ct.ThrowIfCancellationRequested();
        var receipt = new ExportReceipt(profile, "Enviando…", target);
        _receipts[part] = receipt;
        UpdateVerticalReceipts();
        try
        {
            await AutomaticRetry.RunAsync(token => part switch
            {
                ExportPart.Runes => _lcu.ImportRunesAsync(profile, _data!, token, target),
                ExportPart.Items => _lcu.ImportItemsAsync(profile, _data!, token, target),
                _ => _lcu.ImportSummonerSpellsAsync(profile, _data!, token, target, flashKey: _favorites.FlashKey)
            }, ct);
            receipt.State = "✓ Exportado";
        }
        catch
        {
            receipt.State = ct.IsCancellationRequested ? "Cancelado" : "Error al exportar";
            throw;
        }
        finally { UpdateVerticalReceipts(); }
    }
}
