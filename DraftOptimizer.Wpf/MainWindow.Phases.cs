using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using DraftOptimizer.Core;
using Microsoft.Win32;

namespace DraftOptimizer;

public sealed partial class MainWindow
{
    private ListCollectionView? _phaseView;
    private PhaseDataset? _phaseData;
    private Dictionary<(int, Role), PhaseClassification?> _phaseClassifications = [];

    private void InitializePhaseFilter()
    {
        _phaseView = new ListCollectionView(_championRows) { Filter = MatchesPhaseFilter };
        SuggestionsList.ItemsSource = _phaseView;
    }

    private bool MatchesPhaseFilter(object item)
    {
        if (item is not ChampionListItem row || PhaseFilter?.SelectedIndex is not > 0) return true;
        var classification = PhaseDataMatchesPatch() && !_aramRoleMode
            ? _phaseClassifications.GetValueOrDefault((row.Champion.Id, PreviewRole)) : null;
        return PhaseFilter.SelectedIndex switch
        {
            1 => classification?.Phases.HasFlag(ChampionPhase.Early) == true,
            2 => classification?.Phases.HasFlag(ChampionPhase.Mid) == true,
            3 => classification?.Phases.HasFlag(ChampionPhase.Late) == true,
            4 => classification is { Phases: ChampionPhase.None },
            5 => classification == null,
            _ => true
        };
    }

    private bool PhaseDataMatchesPatch() => _data != null && _phaseData != null &&
        string.Join('.', _data.Patch.Split('.').Take(2)) == string.Join('.', _phaseData.Patch.Split('.').Take(2));

    private void RefreshPhaseFilter()
    {
        if (_phaseView == null) return;
        var previous = _applyingRankedSelection;
        _applyingRankedSelection = true;
        try { _phaseView.Refresh(); }
        finally { _applyingRankedSelection = previous; }
        if (PhaseStatus != null)
            PhaseStatus.Text = _phaseData == null ? "Sin datos de fases" : !PhaseDataMatchesPatch() ? "Parche de fases distinto" :
                _aramRoleMode ? "Sin datos para ARAM" : $"{_phaseData.Source} · {_phaseData.Patch} · {_phaseData.Tier} · {_phaseData.Region}";
    }

    private void PhaseFilterChanged(object sender, SelectionChangedEventArgs e) => RefreshPhaseFilter();

    private void ImportPhasesClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Datos de fases (*.json)|*.json", Title = "Importar datos de fases" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var data = Json.Read<PhaseDataset>(File.ReadAllText(dialog.FileName));
            data.Validate();
            var classifications = data.Champions.ToDictionary(c => (c.ChampionId, c.Role), ChampionPhaseClassifier.Classify);
            _phaseData = data;
            _phaseClassifications = classifications;
            RefreshPhaseFilter();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException or ArgumentException)
        {
            Show("No se pudieron importar las fases", ex.Message, InfoBarSeverity.Warning);
        }
    }
}
