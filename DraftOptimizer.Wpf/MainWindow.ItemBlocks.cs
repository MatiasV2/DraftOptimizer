using DraftOptimizer.Core;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace DraftOptimizer;

public sealed partial class MainWindow
{
    private readonly ObservableCollection<ItemBlockDraft> _itemBlocks = [];

    private sealed class ItemBlockDraft(ItemBlock block, IEnumerable<Choice> items) : INotifyPropertyChanged
    {
        private string _name = block.Name;
        private readonly string _hideIfSpell = block.HideIfSummonerSpell;
        private readonly string _showIfSpell = block.ShowIfSummonerSpell;

        public event PropertyChangedEventHandler? PropertyChanged;
        public ObservableCollection<Choice> Items { get; } = new(items);

        public string Name
        {
            get => _name;
            set
            {
                if (_name == value) return;
                _name = value;
                PropertyChanged?.Invoke(this, new(nameof(Name)));
            }
        }

        public ItemBlock ToItemBlock() => new()
        {
            Name = Name,
            Items = Items.Select(item => item.Id).ToArray(),
            HideIfSummonerSpell = _hideIfSpell,
            ShowIfSummonerSpell = _showIfSpell
        };
    }

    private void SetItemBlocks(IEnumerable<ItemBlock> blocks)
    {
        _itemBlocks.Clear();
        foreach (var block in blocks)
            _itemBlocks.Add(CreateItemBlockDraft(block));
        ItemBlockTarget.SelectedIndex = _itemBlocks.Count > 0 ? 0 : -1;
    }

    private ItemBlockDraft CreateItemBlockDraft(ItemBlock block)
    {
        var draft = new ItemBlockDraft(block, block.Items.Select(_data!.ItemChoice));
        draft.PropertyChanged += (_, _) => ScheduleProfileAutosave();
        return draft;
    }

    private void AddItemBlockClick(object sender, RoutedEventArgs e)
    {
        if (_data == null) return;
        var name = "Objetos";
        for (var suffix = 2; _itemBlocks.Any(block => block.Name == name); suffix++)
            name = $"Objetos {suffix}";
        var block = CreateItemBlockDraft(new() { Name = name });
        _itemBlocks.Add(block);
        ItemBlockTarget.SelectedItem = block;
        ScheduleProfileAutosave();
    }

    private void RemoveItemBlockClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ItemBlockDraft block }) return;
        _itemBlocks.Remove(block);
        if (ItemBlockTarget.SelectedIndex < 0 && _itemBlocks.Count > 0)
            ItemBlockTarget.SelectedIndex = 0;
        ScheduleProfileAutosave();
    }

    private void RemoveBlockItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: Choice item, Tag: ItemBlockDraft block }) return;
        var index = Enumerable.Range(0, block.Items.Count)
            .FirstOrDefault(i => ReferenceEquals(block.Items[i], item), -1);
        if (index < 0) return;
        block.Items.RemoveAt(index);
        ScheduleProfileAutosave();
    }

    private void RefreshBlockItemNames(Dataset data)
    {
        foreach (var block in _itemBlocks)
            for (var i = 0; i < block.Items.Count; i++)
                block.Items[i] = data.ItemChoice(block.Items[i].Id);
    }
}
