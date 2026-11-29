using DraftOptimizer.Core;
using System.Windows;
using System.Windows.Controls;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DraftOptimizer;

public sealed partial class MainWindow
{
    private BuildRecommendationOptions? _draftBuildOptions;
    private string? _draftBuildOptionsKey;
    private CancellationTokenSource? _draftBuildOptionsCancellation;
    private bool _updatingBuildOptionControls;
    private bool _onlineBuildChosen;
    private BuildOption? _generatedRuneOption;
    private bool _buildOptionManuallySelected;
    private readonly System.Collections.Generic.List<RadioButton> _personalBuildButtons = [];

    private string? BuildOptionKey(int championId, Role role) => _data == null ? null : $"{_data.Patch}|{championId}|{role}|{_aramRoleMode}";

    private BuildOption? SelectedDraftBuildOption(int championId, Role role)
    {
        if (_draftBuildOptions == null || _draftBuildOptionsKey != BuildOptionKey(championId, role)) return null;
        if (_personalBuildButtons.Any(button => button.IsChecked == true)) return null;
        if (ExperimentalRuneOption.IsChecked == true) return _generatedRuneOption;
        return HighWinrateBuildOption.IsChecked == true ? _draftBuildOptions.HighestWinrate : _draftBuildOptions.Popular;
    }

    private BuildProfile? SelectedDraftBuildProfile(int championId, Role role)
    {
        if (_draftBuildOptionsKey == BuildOptionKey(championId, role))
        {
            var personal = _personalBuildButtons.FirstOrDefault(button => button.IsChecked == true)?.Tag as BuildProfile;
            if (personal != null) return personal;
            if (_onlineBuildChosen && SelectedDraftBuildOption(championId, role) is { } online) return online.Profile;
        }
        return PersonalBuilds(championId, role, _aramRoleMode).FirstOrDefault()
            ?? SelectedDraftBuildOption(championId, role)?.Profile;
    }

    private System.Collections.Generic.IEnumerable<BuildProfile> PersonalBuilds(int championId, Role role, bool isAram) =>
        _profiles.Where(profile => profile.ChampionId == championId && profile.Role == role && profile.IsAram == isAram)
            .OrderByDescending(profile => profile.UpdatedAt);

    private void PopulatePersonalBuildOptions(Champion champion, Role role)
    {
        var selectedPersonalId = _personalBuildButtons.FirstOrDefault(button => button.IsChecked == true)?.Tag is BuildProfile selected ? selected.Id : (Guid?)null;
        PersonalBuildOptions.Children.Clear();
        _personalBuildButtons.Clear();
        var profiles = PersonalBuilds(champion.Id, role, _aramRoleMode).ToList();
        var defaultPersonalId = _onlineBuildChosen ? null : profiles.FirstOrDefault()?.Id;
        var chosenId = profiles.Any(profile => profile.Id == selectedPersonalId) ? selectedPersonalId : defaultPersonalId;
        _updatingBuildOptionControls = true;
        PersonalBuildOptionsTitle.Visibility = profiles.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        for (int index = 0; index < profiles.Count; index++)
        {
            var profile = profiles[index];
            var button = new RadioButton
            {
                GroupName = "DraftBuildOption",
                Content = OptionContent($"Personal {index + 1} · {profile.Name}", profile),
                Tag = profile
            };
            _personalBuildButtons.Add(button);
            PersonalBuildOptions.Children.Add(button);
            button.IsChecked = profile.Id == chosenId;
            button.Checked += BuildOptionChanged;
        }
        if (chosenId.HasValue)
        {
            PopularBuildOption.IsChecked = false;
            HighWinrateBuildOption.IsChecked = false;
            BuildOptionsStatus.Text = $"Perfil personal elegido · {profiles.First(profile => profile.Id == chosenId).Name}.";
        }
        else if (selectedPersonalId.HasValue && _draftBuildOptions != null)
        {
            ApplyDefaultRuneOption();
        }
        _updatingBuildOptionControls = false;
    }

    private async void UpdateDraftBuildOptionsForSelection()
    {
        if (BuildOptionsStatus == null || _initializing) return;
        var champion = SelectedChampion;
        var key = champion == null ? null : BuildOptionKey(champion.Id, SelectedRole);
        if (key == _draftBuildOptionsKey && (_aramRoleMode || _draftBuildOptions != null || _draftBuildOptionsCancellation != null))
        {
            if (champion != null) PopulatePersonalBuildOptions(champion, SelectedRole);
            return;
        }
        _draftBuildOptionsCancellation?.Cancel();
        _draftBuildOptionsCancellation?.Dispose();
        _draftBuildOptionsCancellation = null;
        _draftBuildOptions = null;
        _generatedRuneOption = null;
        ExperimentalRuneOption.IsChecked = false;
        ExperimentalRuneOption.Content = null;
        ExperimentalRuneOption.Visibility = Visibility.Collapsed;
        ExperimentalRuneStatus.Visibility = Visibility.Collapsed;
        _draftBuildOptionsKey = key;
        _onlineBuildChosen = false;
        _buildOptionManuallySelected = false;
        PopularBuildOption.IsChecked = false;
        HighWinrateBuildOption.IsChecked = false;
        _personalBuildButtons.Clear();
        PersonalBuildOptions.Children.Clear();
        PersonalBuildOptionsTitle.Visibility = Visibility.Collapsed;
        PopularBuildOption.Visibility = Visibility.Collapsed;
        HighWinrateBuildOption.Visibility = Visibility.Collapsed;
        if (champion == null || _data == null)
        {
            BuildOptionsStatus.Text = "Selecciona un campeón para comparar opciones.";
            UpdateLoadoutPreview();
            return;
        }
        var role = SelectedRole;
        PopulatePersonalBuildOptions(champion, role);
        UpdateLoadoutPreview();
        if (_aramRoleMode)
        {
            if (_personalBuildButtons.Count == 0) BuildOptionsStatus.Text = "La configuración de Lolalytics ARAM se prepara al confirmar.";
            return;
        }
        var data = _data;
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
        _draftBuildOptionsCancellation = cancellation;
        if (_personalBuildButtons.Count == 0) BuildOptionsStatus.Text = "Cargando runas y builds de Lolalytics Diamante+…";
        try
        {
            var options = await new LolalyticsProvider(_http).GetOptionsAsync(champion, role, data.Patch, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (_draftBuildOptionsKey != key || !ReferenceEquals(data, _data)) return;
            data.Validate(options.Popular.Profile);
            data.Validate(options.HighestWinrate.Profile);
            _draftBuildOptions = options;
            PopularBuildOption.Content = OptionContent("Más comunes", options.Popular);
            HighWinrateBuildOption.Content = OptionContent("Mejor Winrate", options.HighestWinrate);
            PopularBuildOption.Visibility = Visibility.Visible;
            HighWinrateBuildOption.Visibility = Visibility.Visible;
            if (!_buildOptionManuallySelected) ApplyDefaultRuneOption();
            UpdateLoadoutPreview();
            await LoadGeneratedRunesAsync(champion, role, data, options, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            ErrorLog.Write($"Build de Lolalytics · {champion.Name} · {role}", ex);
            if (_draftBuildOptionsKey == key)
            {
                _updatingBuildOptionControls = false;
                if (!_personalBuildButtons.Any(button => button.IsChecked == true))
                    BuildOptionsStatus.Text = "No se pudieron cargar las opciones: " + ex.Message;
                UpdateLoadoutPreview();
                ShowBuildAlert($"{champion.Name} · {role}" + Environment.NewLine + ex.Message, () =>
                {
                    if (_draftBuildOptionsKey != key) return;
                    _draftBuildOptionsKey = null;
                    UpdateDraftBuildOptionsForSelection();
                });
            }
        }
        finally
        {
            if (ReferenceEquals(_draftBuildOptionsCancellation, cancellation))
                _draftBuildOptionsCancellation = null;
            cancellation.Dispose();
        }
    }

    private async Task LoadGeneratedRunesAsync(Champion champion, Role role, Dataset data,
        BuildRecommendationOptions options, CancellationToken ct)
    {
        try
        {
            var generated = await new LolalyticsProvider(_http).GetExperimentalRunePageAsync(champion, role, data, options, ct);
            if (ct.IsCancellationRequested || !ReferenceEquals(options, _draftBuildOptions)) return;
            _generatedRuneOption = generated;
            ExperimentalRuneOption.Content = OptionContent("Por confianza", generated);
            ExperimentalRuneOption.Visibility = Visibility.Visible;
            if (!_buildOptionManuallySelected) ApplyDefaultRuneOption();
            UpdateLoadoutPreview();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            ErrorLog.Write("Runas por confianza de Lolalytics", ex);
            ExperimentalRuneStatus.Text = "Runas por confianza no disponibles.";
            ExperimentalRuneStatus.Visibility = Visibility.Visible;
        }
    }

    private void ApplyDefaultRuneOption()
    {
        if (_draftBuildOptions is not { } options) return;
        var best = options.SelectRunes(_generatedRuneOption);
        _updatingBuildOptionControls = true;
        try
        {
            _onlineBuildChosen = true;
            foreach (var button in _personalBuildButtons) button.IsChecked = false;
            PopularBuildOption.IsChecked = ReferenceEquals(best, options.Popular);
            HighWinrateBuildOption.IsChecked = ReferenceEquals(best, options.HighestWinrate);
            ExperimentalRuneOption.IsChecked = ReferenceEquals(best, _generatedRuneOption);
            BuildOptionsStatus.Text = "";
        }
        finally { _updatingBuildOptionControls = false; }
    }

    private UIElement OptionContent(string title, BuildOption option)
    {
        var content = OptionContent("", option.Profile, showSpells: false);
        var confidence = option.RuneConfidence is { } interval ? interval.Lower.ToString("P1") : "Sin medición conjunta";
        content.Children.Add(new TextBlock
        {
            Text = $"{title} · {confidence}",
            ToolTip = $"Límite inferior de Wilson ({WinrateConfidence.LevelLabel}) para el conjunto de runas",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 0, 0)
        });
        return content;
    }

    private StackPanel OptionContent(string title, BuildProfile profile, bool showSpells = true)
    {
        var content = new StackPanel { MaxWidth = 250 };
        if (title.Length > 0) content.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        var icons = new WrapPanel();
        if (_data != null)
        {
            var choices = _data.Choices("runeData").Concat(_data.Choices("statShardData")).ToDictionary(choice => choice.Id);
            foreach (var id in profile.Perks)
            {
                if (!choices.TryGetValue(id, out var rune)) continue;
                var image = new PortraitImage { Width = 23, Height = 23, Url = rune.IconUrl };
                ToolTipService.SetToolTip(image, rune.Name);
                icons.Children.Add(image);
            }
        }
        content.Children.Add(icons);
        if (showSpells && _data != null && profile.Spell1Id > 0 && profile.Spell2Id > 0)
        {
            var spells = profile.SpellsFor(_favorites.FlashKey);
            var spellIcons = new WrapPanel();
            spellIcons.Children.Add(PreviewIcon(_data.SummonerSpellChoice(spells.D), size: 27));
            spellIcons.Children.Add(PreviewIcon(_data.SummonerSpellChoice(spells.F), size: 27));
            content.Children.Add(spellIcons);
        }
        return content;
    }

    private void BuildOptionChanged(object sender, RoutedEventArgs e)
    {
        if (_updatingBuildOptionControls || _draftBuildOptionsKey == null) return;
        var personal = _personalBuildButtons.FirstOrDefault(button => button.IsChecked == true)?.Tag as BuildProfile;
        _buildOptionManuallySelected = true;
        _onlineBuildChosen = personal == null;
        _updatingBuildOptionControls = true;
        if (personal != null)
        {
            PopularBuildOption.IsChecked = false;
            HighWinrateBuildOption.IsChecked = false;
        }
        else
        {
            foreach (var button in _personalBuildButtons) button.IsChecked = false;
        }
        _updatingBuildOptionControls = false;
        BuildOptionsStatus.Text = "";
        UpdateLoadoutPreview();
    }
}
