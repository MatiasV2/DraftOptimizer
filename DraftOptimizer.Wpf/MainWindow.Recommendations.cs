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
    private BuildProfile? _experimentalRuneProfile;
    private CancellationTokenSource? _experimentalRuneCancellation;
    private readonly System.Collections.Generic.List<RadioButton> _personalBuildButtons = [];

    private string? BuildOptionKey(int championId, Role role) => _data == null ? null : $"{_data.Patch}|{championId}|{role}|{_aramRoleMode}";

    private BuildOption? SelectedDraftBuildOption(int championId, Role role)
    {
        if (_draftBuildOptions == null || _draftBuildOptionsKey != BuildOptionKey(championId, role)) return null;
        if (_personalBuildButtons.Any(button => button.IsChecked == true)) return null;
        return HighWinrateBuildOption.IsChecked == true ? _draftBuildOptions.HighestWinrate : _draftBuildOptions.Popular;
    }

    private BuildProfile? SelectedDraftBuildProfile(int championId, Role role)
    {
        if (_draftBuildOptionsKey == BuildOptionKey(championId, role))
        {
            var personal = _personalBuildButtons.FirstOrDefault(button => button.IsChecked == true)?.Tag as BuildProfile;
            if (personal != null) return personal;
            if (ExperimentalRuneOption.IsChecked == true && _experimentalRuneProfile != null) return _experimentalRuneProfile;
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
            PopularBuildOption.IsChecked = ReferenceEquals(_draftBuildOptions.Recommended, _draftBuildOptions.Popular);
            HighWinrateBuildOption.IsChecked = ReferenceEquals(_draftBuildOptions.Recommended, _draftBuildOptions.HighestWinrate);
            BuildOptionsStatus.Text = "Perfil quitado. Se seleccionó la recomendación de Lolalytics.";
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
        _experimentalRuneCancellation?.Cancel();
        _experimentalRuneProfile = null;
        ExperimentalRuneOption.IsChecked = false;
        ExperimentalRuneOption.Content = null;
        ExperimentalRuneOption.Visibility = Visibility.Collapsed;
        ExperimentalRuneButton.Visibility = Visibility.Collapsed;
        ExperimentalRuneStatus.Visibility = Visibility.Collapsed;
        _draftBuildOptionsKey = key;
        _onlineBuildChosen = false;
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
            ExperimentalRuneButton.IsEnabled = true;
            ExperimentalRuneButton.Visibility = Visibility.Visible;
            var reliableRunes = options.MostReliableRunes;
            PopularBuildOption.Content = OptionContent("Opción 1 · Más popular", options.Popular,
                ReferenceEquals(options.Popular, reliableRunes));
            HighWinrateBuildOption.Content = OptionContent("Opción 2 · Mejor winrate", options.HighestWinrate,
                ReferenceEquals(options.HighestWinrate, reliableRunes));
            _updatingBuildOptionControls = true;
            if (!_personalBuildButtons.Any(button => button.IsChecked == true))
            {
                PopularBuildOption.IsChecked = ReferenceEquals(options.Recommended, options.Popular);
                HighWinrateBuildOption.IsChecked = ReferenceEquals(options.Recommended, options.HighestWinrate);
            }
            PopularBuildOption.Visibility = Visibility.Visible;
            HighWinrateBuildOption.Visibility = Visibility.Visible;
            _updatingBuildOptionControls = false;
            if (!_personalBuildButtons.Any(button => button.IsChecked == true)) BuildOptionsStatus.Text = $"Predeterminada: {(ReferenceEquals(options.Recommended, options.Popular) ? "la más popular" : "la de mejor winrate")}. Puedes cambiarla.";
            UpdateLoadoutPreview();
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

    private async void GenerateExperimentalRunes(object sender, RoutedEventArgs e)
    {
        if (SelectedChampion is not { } champion || _data is not { } data || _draftBuildOptions is not { } options) return;
        var role = SelectedRole;
        _experimentalRuneCancellation?.Cancel();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
        _experimentalRuneCancellation = cancellation;
        ExperimentalRuneButton.IsEnabled = false;
        ExperimentalRuneStatus.Visibility = Visibility.Visible;
        ExperimentalRuneStatus.Text = "Calculando runas por piedra angular…";

        try
        {
            var profile = await new LolalyticsProvider(_http).GetExperimentalRunePageAsync(champion, role, data, options, cancellation.Token);
            if (cancellation.IsCancellationRequested || !ReferenceEquals(options, _draftBuildOptions)) return;
            _experimentalRuneProfile = profile;
            ExperimentalRuneOption.Content = OptionContent("Runas por confianza (prueba)", profile);
            ExperimentalRuneOption.Visibility = Visibility.Visible;
            ExperimentalRuneOption.IsChecked = true;
            ExperimentalRuneStatus.Text = "Basada en las estadísticas individuales de cada runa. La página armada no tiene un winrate conjunto medido.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (!cancellation.IsCancellationRequested)
        {
            ErrorLog.Write("Runas por confianza de Lolalytics", ex);
            ExperimentalRuneStatus.Text = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_experimentalRuneCancellation, cancellation))
            {
                _experimentalRuneCancellation = null;
                if (ReferenceEquals(options, _draftBuildOptions)) ExperimentalRuneButton.IsEnabled = true;
            }
        }
    }

    private UIElement OptionContent(string title, BuildOption option, bool mostReliableRunes)
    {
        var content = OptionContent(title, option.Profile);
        if (option.RuneWinrate is { } winrate && option.RuneGames is { } games && option.RuneConfidence is { } interval)
        {
            var label = mostReliableRunes ? "Runas con mayor confianza" : "Runas";
            content.Children.Add(new TextBlock
            {
                Text = $"{label} · {winrate:P1} en {games:N0} partidas\nLímite inferior de Wilson ({WinrateConfidence.LevelLabel}): {interval.Lower:P1}",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0)
            });
        }
        return content;
    }

    private StackPanel OptionContent(string title, BuildProfile profile)
    {
        var content = new StackPanel { MaxWidth = 250 };
        content.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        var icons = new StackPanel { Orientation = Orientation.Horizontal };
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
        if (_data != null && profile.Spell1Id > 0 && profile.Spell2Id > 0)
        {
            content.Children.Add(new TextBlock
            {
                Text = $"{_data.SummonerSpellName(profile.Spell1Id)} + {_data.SummonerSpellName(profile.Spell2Id)}",
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap
            });
        }
        return content;
    }

    private void BuildOptionChanged(object sender, RoutedEventArgs e)
    {
        if (_updatingBuildOptionControls || _draftBuildOptionsKey == null) return;
        var personal = _personalBuildButtons.FirstOrDefault(button => button.IsChecked == true)?.Tag as BuildProfile;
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
        BuildOptionsStatus.Text = personal != null
            ? $"Perfil personal elegido: {personal.Name}."
            : ExperimentalRuneOption.IsChecked == true ? "Página experimental elegida."
            : HighWinrateBuildOption.IsChecked == true ? "Opción 2 elegida: mejor winrate." : "Opción 1 elegida: más popular.";
        UpdateLoadoutPreview();
    }
}
