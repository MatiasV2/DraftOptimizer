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
    private sealed record MatchRow(string Champion, string Mark, string Color);
    private const string Muted = "#A6B5C9";
    private double _fullWidth;
    private WindowState _fullState;
    private enum ExportPart { Runes, Items, Spells }
    private sealed class ExportReceipt(BuildProfile profile, string state)
    {
        public BuildProfile Profile { get; } = profile;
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
        UpdateVerticalDetail();
    }

    private void UpdateVerticalDetail()
    {
        if (VerticalDetail?.IsVisible != true || _data == null || SelectedChampion is not { } champion) return;
        var role = SelectedRole;
        VerticalChampion.Text = $"{champion.Name} · {(_aramRoleMode ? "ARAM" : role.ToString())}";
        var profile = _previewProfile;
        VerticalRunes.Content = profile?.ChampionId == champion.Id && profile.Role == role && profile.Perks.Length > 0
            ? OptionContent("", profile, showSpells: false) : new TextBlock { Text = "Runas pendientes" };
        UpdateVerticalReceipts();
        var composition = _draft == null || _aramRoleMode ? null : DraftRoleInference.Infer(_data, _context, _draft, role);
        var analyzer = _context == null ? null : new DraftAnalyzer(_data, _context);
        MatchRow[] Rows(bool enemy)
        {
            if (_aramRoleMode)
            {
                var team = enemy ? _draft?.TheirTeam.AsEnumerable() : _draft?.MyTeam.Where(p => p.CellId != _draft.LocalPlayerCellId);
                var players = team?.ToArray() ?? [];
                return Enumerable.Range(0, enemy ? 5 : 4).Select(i => players.ElementAtOrDefault(i)?.VisibleChampion is > 0 and var id
                    ? new MatchRow(_data.NameOf(id), "Sin datos de ARAM", Muted) : new MatchRow($"{(enemy ? "Enemigo" : "Aliado")} {i + 1}", "Sin seleccionar", Muted)).ToArray();
            }
            var side = enemy ? composition?.Enemies : composition?.Allies;
            return Enum.GetValues<Role>().Where(lane => enemy || lane != role).Select(lane =>
            {
                if (side == null || !side.Picks.TryGetValue(lane, out int id)) return new MatchRow(lane.ToString(), "Sin seleccionar", Muted);
                var favorable = analyzer?.HasPairAdvantage(champion.Id, role, id, lane, enemy);
                string mark = favorable switch
                {
                    true => enemy ? "✓ Le haces counter" : "✓ Con sinergia",
                    false => enemy ? "Sin counter a favor" : "Sin sinergia",
                    null => "Sin datos"
                };
                return new MatchRow($"{_data.NameOf(id)} · {lane}{(side.InferredRoles.Contains(lane) ? " (estimado)" : "")}", mark, favorable == true ? "#78E0C4" : Muted);
            }).ToArray();
        }
        VerticalAllies.ItemsSource = Rows(false);
        VerticalEnemies.ItemsSource = Rows(true);
    }

    private void UpdateVerticalReceipts()
    {
        if (VerticalDetail?.IsVisible != true) return;
        string Status(ExportPart part) => _receipts.TryGetValue(part, out var record) &&
            record.Profile.ChampionId == SelectedChampion?.Id && record.Profile.Role == SelectedRole &&
            record.Profile.IsAram == _aramRoleMode ? record.State : "Pendiente";
        RuneReceipt.Text = $"Runas · {Status(ExportPart.Runes)}";
        ItemReceipt.Text = $"Build · {Status(ExportPart.Items)}";
        SpellReceipt.Text = $"Hechizos · {Status(ExportPart.Spells)}";
    }

    private async Task ExportPartAsync(BuildProfile profile, ExportPart part, CancellationToken ct, FinalLoadoutTarget? target = null)
    {
        ct.ThrowIfCancellationRequested();
        var receipt = new ExportReceipt(profile, "Enviando…");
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
