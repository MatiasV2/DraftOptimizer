using DraftOptimizer.Core;
using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace DraftOptimizer;

public sealed partial class MainWindow
{
    private bool _applyingItemSuggestion;
    private readonly DispatcherTimer _itemSearchDelay = new() { Interval = TimeSpan.FromMilliseconds(180) };

    private void InitializeItemSearch()
    {
        _itemSearchDelay.Tick += (_, _) =>
        {
            _itemSearchDelay.Stop();
            RefreshItemMatches();
        };
        Closed += (_, _) => _itemSearchDelay.Stop();
    }

    private void ItemSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (_data == null || ItemMatches == null || _applyingItemSuggestion) return;
        _item = null;
        AddSearchedItem.IsEnabled = false;
        ItemMatches.ItemsSource = null;
        ItemMatches.Visibility = ItemLookupStatus.Visibility = Visibility.Collapsed;
        _itemSearchDelay.Stop();
        if (!string.IsNullOrWhiteSpace(ItemSearch.Text)) _itemSearchDelay.Start();
    }

    private void ItemModeFilterChanged(object sender, RoutedEventArgs e)
    {
        if (ItemMatches == null || _data == null) return;
        _item = null;
        AddSearchedItem.IsEnabled = false;
        RefreshItemMatches();
    }

    private void RefreshItemMatches()
    {
        _itemSearchDelay.Stop();
        if (_data == null || _item != null) return;
        var query = ItemSearch.Text.Trim();
        var searchById = int.TryParse(query, NumberStyles.None, CultureInfo.InvariantCulture, out var itemId);
        var requiredModes = ItemGameMode.None;
        if (RiftItemMode.IsChecked == true) requiredModes |= ItemGameMode.SummonersRift;
        if (AramItemMode.IsChecked == true) requiredModes |= ItemGameMode.Aram;
        if (ArenaItemMode.IsChecked == true) requiredModes |= ItemGameMode.Arena;
        if (OtherItemMode.IsChecked == true) requiredModes |= ItemGameMode.Other;

        ItemMatches.ItemsSource = query.Length == 0
            ? null
            : _data.ShopItems(requiredModes)
                .Where(item => searchById ? item.Id == itemId : item.ToString().Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderBy(item => item.Name)
                .Take(15).ToList();
        ItemMatches.Visibility = ItemMatches.HasItems && ItemLookup.IsKeyboardFocusWithin
            ? Visibility.Visible
            : Visibility.Collapsed;
        ItemLookupStatus.Visibility = query.Length > 0 && !ItemMatches.HasItems && ItemLookup.IsKeyboardFocusWithin
            ? Visibility.Visible
            : Visibility.Collapsed;
        ItemLookupStatus.Text = _data.HasShopItemCatalog
            ? "Sin objetos vigentes que coincidan con la búsqueda."
            : "Catálogo de objetos vigentes del parche no disponible.";
    }

    private void ItemLookupFocusChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (ItemMatches == null || ItemLookupStatus == null) return;
        if (e.NewValue is false)
        {
            ItemMatches.Visibility = Visibility.Collapsed;
            ItemLookupStatus.Visibility = Visibility.Collapsed;
        }
        else RefreshItemMatches();
    }

    private void ItemSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Down or Key.Up && ItemMatches.HasItems)
        {
            ItemMatches.Visibility = Visibility.Visible;
            int index = ItemMatches.SelectedIndex;
            if (e.Key == Key.Down)
                index = Math.Min(ItemMatches.Items.Count - 1, index + 1);
            else
                index = index < 0 ? ItemMatches.Items.Count - 1 : Math.Max(0, index - 1);
            ItemMatches.SelectedIndex = index;
            ItemMatches.ScrollIntoView(ItemMatches.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && ItemMatches.IsVisible)
        {
            if (ItemMatches.SelectedItem is Choice selected)
                ChooseItem(selected);
            else if (ItemMatches.Items.Count == 1 && ItemMatches.Items[0] is Choice onlyMatch)
                ChooseItem(onlyMatch);
            e.Handled = true;
        }
        else if (e.Key is Key.Escape or Key.Tab && ItemMatches.IsVisible)
        {
            ItemMatches.Visibility = Visibility.Collapsed;
            e.Handled = e.Key == Key.Escape;
        }
    }

    private void ItemSuggestionClicked(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(ItemMatches, source) is ListBoxItem { Content: Choice item })
        {
            e.Handled = true;
            ChooseItem(item);
        }
    }

    private void ChooseItem(Choice item)
    {
        _item = item;
        AddSearchedItem.IsEnabled = true;
        ItemMatches.Visibility = Visibility.Collapsed;
        _applyingItemSuggestion = true;
        try
        {
            ItemSearch.Text = item.ToString();
            ItemSearch.CaretIndex = ItemSearch.Text.Length;
        }
        finally { _applyingItemSuggestion = false; }
    }

    private void AddItemClick(object sender, RoutedEventArgs e)
    {
        if (_item == null) return;
        var block = ItemBlockTarget.SelectedItem as ItemBlockDraft;
        if (block == null)
        {
            block = CreateItemBlockDraft(new());
            _itemBlocks.Add(block);
            ItemBlockTarget.SelectedItem = block;
        }
        block.Items.Add(_item with { });
        ScheduleProfileAutosave();
    }

    private async void IncreaseSeconds(object sender, RoutedEventArgs e) => await CommitSecondsAsync(1);
    private async void DecreaseSeconds(object sender, RoutedEventArgs e) => await CommitSecondsAsync(-1);
    private async void CommitSecondsOnBlur(object sender, KeyboardFocusChangedEventArgs e) => await CommitSecondsAsync();

    private async void SecondsKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            AutoLockSecondsBox.Text = _favorites.AutoLockSeconds.ToString(CultureInfo.CurrentCulture);
            e.Handled = true;
        }
        else if (e.Key is Key.Up or Key.Down or Key.Enter)
        {
            e.Handled = true;
            await CommitSecondsAsync(e.Key == Key.Up ? 1 : e.Key == Key.Down ? -1 : 0);
        }
    }

    private async Task CommitSecondsAsync(int adjustment = 0)
    {
        if (_initializing || _updatingAutomation || !_favoritesValid || !AutoLockSecondsControl.IsEnabled) return;
        int current = int.TryParse(AutoLockSecondsBox.Text, out int entered) ? entered : _favorites.AutoLockSeconds;
        int seconds = Math.Clamp(Math.Clamp(current, 0, 31) + adjustment, 1, 30);
        AutoLockSecondsBox.Text = seconds.ToString(CultureInfo.CurrentCulture);
        if (_favorites.AutoLockSeconds == seconds) return;

        _favorites.AutoLockSeconds = seconds;
        UpdateAutomationSummary(SelectedRole);
        try { await SaveFavoritesAsync(); }
        catch (Exception ex) { ErrorLog.Write("MainWindow.Interface", ex); Show("No se pudo guardar el tiempo de confirmación", ex.Message, InfoBarSeverity.Error); }
    }
}
