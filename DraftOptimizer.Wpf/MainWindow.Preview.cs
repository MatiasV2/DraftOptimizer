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
    private void UpdateLoadoutPreview()
    {
        if (PreviewTitle == null || _data == null || _initializing) return;
        var champion = SelectedChampion;
        if (champion == null) { PreparationTeams.Visibility = Visibility.Collapsed; return; }
        var role = SelectedRole;
        bool Matches(BuildProfile? p) => p?.ChampionId == champion.Id && p.Role == role;
        var prepared = _loadout.Prepared;
        var profile = SelectedDraftBuildProfile(champion.Id, role) ?? (Matches(prepared) && prepared?.IsAram == _aramRoleMode ? prepared : null);
        if (profile is { Perks.Length: 0 } && prepared?.Id == profile.Id) profile = prepared;
        var recommendation = SelectedDraftBuildOption(champion.Id, role);
        if (!ReferenceEquals(recommendation?.Profile, profile)) recommendation = null;
        bool automatic = ReferenceEquals(profile, prepared) && profile != null;
        var state = automatic ? _loadout.Status : profile == null ? "Sin perfil. Al confirmar se cargará Lolalytics Diamante+ automáticamente." : recommendation != null ? "Opción de Lolalytics seleccionada." : "Perfil personal disponible. Se aplicará al confirmar este campeón.";
        var spells = profile?.SpellsFor(_favorites.FlashKey) ?? default;
        var key = $"{champion.Id}|{role}|{state}|{profile?.Id}|{profile?.UpdatedAt}|{spells.D}|{spells.F}|{profile?.GetHashCode()}|{_data.Date}";
        if (_previewKey == key) return;
        _previewKey = key; _previewProfile = profile;
        UpdateChampionDetails();
        PreviewTitle.Text = champion.Name + " - " + role;
        PreviewState.Text = state;
        PreviewSource.Text = profile == null ? "Diamante+ · región Global · posición seleccionada" : StatisticsSourceLabel(profile.Source) + " · " + profile.Patch;
        PreviewRunes.Children.Clear();
        PreviewShards.Children.Clear();
        PreviewSpells.Children.Clear();
        PreviewItems.Children.Clear();
        PreviewItemSetTitle.Text = profile == null ? "Conjunto de objetos" : profile.LeagueItemSetTitle(champion.Name);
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



