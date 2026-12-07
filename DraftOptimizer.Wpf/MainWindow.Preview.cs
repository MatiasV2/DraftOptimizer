using DraftOptimizer.Core;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System;
using System.Linq;

namespace DraftOptimizer;
public sealed partial class MainWindow
{
    private BuildProfile? _previewProfile;
    private string? _previewKey;
    private (long GameId, int ChampionId)? _manualLoadoutTarget;
    private bool _lockedFromVerticalView;
    private bool ShowingLockedDraft => LockedDraftView.Visibility == Visibility.Visible;
    private Champion? PreviewChampion => ShowingLockedDraft
        ? _data?.Champions.FirstOrDefault(c => c.Id == _draft?.LocalLockedChampion)
        : SelectedChampion;
    private Role PreviewRole => ShowingLockedDraft && _draft is { } draft &&
        Roles.TryParse(draft.MyTeam.FirstOrDefault(p => p.CellId == draft.LocalPlayerCellId)?.AssignedPosition ?? "", out var role)
        ? role : SelectedRole;

    private void UpdateLockedDraftView(bool locked)
    {
        if (ShowingLockedDraft == locked) return;
        if (locked)
        {
            _lockedFromVerticalView = VerticalView.Visibility == Visibility.Visible;
            PreparationHost.Child = null;
            LockedDraftView.Child = PreparationCard;
        }
        else
        {
            LockedDraftView.Child = null;
            PreparationHost.Child = PreparationCard;
        }
        var visibility = locked ? Visibility.Visible : Visibility.Collapsed;
        LockedDraftView.Visibility = LockedPortrait.Visibility = LockedDraftDetails.Visibility =
            LockedRetryButton.Visibility = LockedConfigurationHeading.Visibility = visibility;
        PreparationOptions.Visibility = PreviewEditButton.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;
        PreparationHeading.Text = locked ? "CAMPEÓN CONFIRMADO" : "PREPARACIÓN";
        if (!locked) LockedPortrait.Url = null;
        FullView.Visibility = !locked && !_lockedFromVerticalView ? Visibility.Visible : Visibility.Collapsed;
        VerticalView.Visibility = !locked && _lockedFromVerticalView ? Visibility.Visible : Visibility.Collapsed;
        PreparationScroll.ScrollToTop();
        _previewKey = null;
    }

    private void RetryLockedLoadoutClick(object sender, RoutedEventArgs e)
    {
        if (_draft is not { LocalLockedChampion: > 0 } draft || !LockedRetryButton.IsEnabled) return;
        _manualLoadoutTarget = (draft.GameId, draft.LocalLockedChampion);
        LockedRetryButton.IsEnabled = false;
        _loadout.Reset();
        _ = PollAsync();
    }

    private void UpdateLoadoutPreview()
    {
        if (PreviewTitle == null || _data == null || _initializing) return;
        var champion = PreviewChampion;
        var role = PreviewRole;
        var prepared = _loadout.Prepared;
        if (prepared?.ChampionId != champion?.Id || prepared?.Role != role || prepared?.IsAram != _aramRoleMode) prepared = null;
        var selected = champion == null ? null : SelectedDraftBuildProfile(champion.Id, role);
        var profile = ShowingLockedDraft && prepared != null ? prepared : selected ?? prepared;
        if (profile is { Perks.Length: 0 } && prepared?.Id == profile.Id) profile = prepared;
        var recommendation = champion == null ? null : SelectedDraftBuildOption(champion.Id, role);
        if (!ReferenceEquals(recommendation?.Profile, profile)) recommendation = null;
        bool automatic = ReferenceEquals(profile, prepared) && profile != null;
        var state = ShowingLockedDraft ? LoadoutStatus.Text : automatic ? _loadout.Status : profile == null ? "Sin perfil. Al confirmar se cargará Lolalytics Diamante+ automáticamente." : recommendation != null ? "Opción de Lolalytics seleccionada." : "Perfil personal disponible. Se aplicará al confirmar este campeón.";
        var spells = profile?.SpellsFor(_favorites.FlashKey) ?? default;
        var key = $"{champion?.Id}|{_draft?.LocalLockedChampion}|{role}|{state}|{profile?.Id}|{profile?.UpdatedAt}|{spells.D}|{spells.F}|{profile?.GetHashCode()}|{_data.Date}";
        if (_previewKey == key) return;
        _previewKey = key; _previewProfile = profile;
        UpdateChampionDetails();
        var name = champion?.Name ?? (ShowingLockedDraft ? _data.NameOf(_draft!.LocalLockedChampion) : "Selecciona un campeón");
        PreviewTitle.Text = champion == null && !ShowingLockedDraft ? name : $"{name} · {(_aramRoleMode ? "ARAM" : role.ToString())}";
        if (ShowingLockedDraft)
            LockedPortrait.Url = champion == null ? null : $"https://ddragon.leagueoflegends.com/cdn/{_data.Patch}/img/champion/{champion.Key}.png";
        PreviewState.Text = state;
        PreviewSource.Text = profile != null ? StatisticsSourceLabel(profile.Source) + " · " + profile.Patch
            : ShowingLockedDraft ? "" : "Diamante+ · región Global · posición seleccionada";
        PreviewRunes.Children.Clear();
        PreviewShards.Children.Clear();
        PreviewSpells.Children.Clear();
        PreviewItems.Children.Clear();
        PreviewItemSetTitle.Text = profile == null ? "Conjunto de objetos" : profile.LeagueItemSetTitle(name);
        PreviewSkills.Visibility = profile?.SkillPriority.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        PreviewSkills.ToolTip = profile?.SkillPriority.Length > 0 ? "Maxeo · " + string.Join(" → ", profile.SkillPriority) : null;
        if (profile == null) return;
        AddSpellIcons(PreviewSpells, spells, 35);
        if (profile.Perks.Length > 0)
        {
            var runes = _data.Choices("runeData").ToDictionary(rune => rune.Id);
            foreach (var id in profile.Perks.Take(6))
                if (runes.TryGetValue(id, out var rune)) PreviewRunes.Children.Add(PreviewIcon(rune));
            foreach (var id in profile.Perks.Skip(6))
                PreviewShards.Children.Add(PreviewIcon(_data.ShardChoice(id)));
        }

        foreach (var block in profile.Blocks)
        {
            var title = ItemBlockText.CleanTitle(block.Name);
            PreviewItems.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 4) });
            var icons = new WrapPanel();
            var slot = block.Name.StartsWith("Objeto ") && block.Name.Length > 7 && char.IsDigit(block.Name[7]) ? "item" + block.Name[7]
                : block.Name.StartsWith("Objetos tempranos") ? "early"
                : block.Name.StartsWith("Objetos ganadores") ? "winning"
                : block.Name.StartsWith("Botas") ? "boots"
                : block.Name.StartsWith("Alternativas · item") ? block.Name["Alternativas · ".Length..] : "start";
            foreach (var id in block.Items)
            {
                var item = _data.ItemChoice(id);
                var tooltip = item.Name;
                var evidence = profile.ItemEvidence.FirstOrDefault(x => x.ItemId == id && x.Slot == slot);
                if (evidence is { Games: > 0, Winrate: >= 0 and <= 1 })
                {
                    var interval = WinrateConfidence.Wilson(evidence.Winrate * evidence.Games, evidence.Games);
                    tooltip += $" · límite ≥ {interval.Lower:P1}";
                }
                else if (slot != "start" && profile.Source.StartsWith("Lolalytics", StringComparison.Ordinal))
                    tooltip += " · muestra menor a 200 partidas";
                icons.Children.Add(PreviewIcon(item, tooltip));
            }
            PreviewItems.Children.Add(icons);
        }
    }

    private void AddSpellIcons(Panel panel, (int D, int F) spells, double size)
    {
        if (_data == null) return;
        if (spells.D > 0)
            panel.Children.Add(PreviewIcon(_data.SummonerSpellChoice(spells.D), $"D · {_data.SummonerSpellName(spells.D)}", size));
        if (spells.F > 0)
            panel.Children.Add(PreviewIcon(_data.SummonerSpellChoice(spells.F), $"F · {_data.SummonerSpellName(spells.F)}", size));
    }

    private static Border PreviewIcon(Choice choice, string? tooltip = null, double size = 35)
    {
        var tile = new Border
        {
            Width = size,
            Height = size,
            Padding = new(2),
            Margin = new(0, 0, 4, 4),
            Background = System.Windows.Media.Brushes.Transparent,
            ToolTip = tooltip ?? choice.Name,
            Child = new PortraitImage { Url = choice.IconUrl }
        };
        AutomationProperties.SetName(tile, tooltip ?? choice.Name);
        return tile;
    }
    private void PreviewEditClick(object sender, RoutedEventArgs e)
    {
        if (_previewProfile != null) { LoadProfile(Json.Read<BuildProfile>(Json.Write(_previewProfile))); MainTabs.SelectedItem = LoadoutTab; }
    }
}



