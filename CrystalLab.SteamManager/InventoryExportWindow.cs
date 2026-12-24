using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using BotManage.InventoryExport;
using Microsoft.Win32;

namespace CrystalLab.SteamManager;

public partial class MainWindow
{
    private readonly Dictionary<string, BotInventory> inventoryExports = new(StringComparer.Ordinal);

    private void CaptureDisplayedInventory(string steamId)
    {
        inventoryExports.Remove(steamId);
        try
        {
            inventoryExports[steamId] = new BotInventory(steamId, DateTimeOffset.UtcNow, null, false,
                InventoryItems.Select(item => new InventoryRow(item.AssetId, item.MarketHashName, item.ExteriorKey,
                    item.IsStatTrak, item.IsSouvenir, item.IsTradable)));
        }
        catch (ArgumentException ex)
        {
            ExportInventoryButton.ToolTip = ex.Message;
            return;
        }
        ExportInventoryButton.ToolTip = null;
    }

    private void ExportInventory_Click(object sender, RoutedEventArgs e)
    {
        var profiles = Accounts.Select(account => account.SteamId).ToHashSet(StringComparer.Ordinal);
        var available = inventoryExports.Values.Where(list => profiles.Contains(list.BotSteamId)).ToArray();
        new InventoryExportWindow(available) { Owner = this }.ShowDialog();
    }
}

internal sealed class InventoryExportWindow : Window
{
    internal InventoryExportWindow(IReadOnlyList<BotInventory> lists, DraftIntakeClient? draftClient = null,
        string? draftDirectory = null)
    {
        Title = "Выгрузка инвентаря Crystal Lab";
        Width = 830;
        Height = 530;
        MinWidth = 640;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new DockPanel { Margin = new Thickness(18) };
        var header = new StackPanel();
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 10) };
        var bots = new ComboBox
        {
            ItemsSource = lists, DisplayMemberPath = nameof(BotInventory.BotSteamId)
        };
        var label = new Label { Content = "Бот", Target = bots };
        header.Children.Add(label);
        header.Children.Add(bots);
        header.Children.Add(summary);
        var buttons = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        header.Children.Add(buttons);
        var site = new DraftIntakeSection(draftClient, draftDirectory);
        header.Children.Add(site);
        Closed += (_, _) => site.Dispose();
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        var rows = new ListView();
        var columns = new GridView();
        AddColumn("Asset ID", nameof(InventoryRow.AssetId), 150);
        AddColumn("Предмет", nameof(InventoryRow.MarketHashName), 310);
        AddColumn("Качество", nameof(InventoryRow.Quality), 120);
        AddColumn("Доступен обмен", nameof(InventoryRow.Tradable), 125);
        rows.View = columns;
        panel.Children.Add(rows);
        Content = panel;
        var json = AddSaveButton("Сохранить JSON", "json", list => list.ToJson());
        var csv = AddSaveButton("Сохранить CSV", "csv", list => list.ToCsv());
        bots.SelectionChanged += (_, _) => Render();
        bots.SelectedIndex = lists.Count > 0 ? 0 : -1;
        Render();

        void AddColumn(string title, string property, double width) =>
            columns.Columns.Add(new GridViewColumn
            {
                Header = title, Width = width, DisplayMemberBinding = new System.Windows.Data.Binding(property)
            });

        void Render()
        {
            var list = bots.SelectedItem as BotInventory;
            rows.ItemsSource = list?.Items;
            site.SetList(list);
            json.IsEnabled = csv.IsEnabled = list is not null;
            summary.Text = list is null
                ? "Нет списков, полученных в этом запуске. Сначала откройте инвентарь нужного бота."
                : $"Получено {list.ObservedAt.ToLocalTime():g} · {list.Items.Count} уникальных позиций. " +
                  $"Ожидалось: {list.ExpectedCount?.ToString() ?? "неизвестно"}. " +
                  (list.Complete ? "Полнота подтверждена источником." : "Полнота не подтверждена.");
        }

        Button AddSaveButton(string title, string extension, Func<BotInventory, string> serialize)
        {
            var button = new Button { Content = title, Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(0, 0, 8, 0) };
            buttons.Children.Add(button);
            button.Click += (_, _) =>
            {
                if (bots.SelectedItem is not BotInventory list) return;
                try
                {
                    var contents = serialize(list);
                    var dialog = new SaveFileDialog
                    {
                        AddExtension = true, DefaultExt = extension, Filter = $"{extension.ToUpperInvariant()}|*.{extension}",
                        FileName = $"{list.BotSteamId}-{(list.Complete ? "complete" : "partial")}.{extension}"
                    };
                    if (dialog.ShowDialog(this) == true)
                        File.WriteAllText(dialog.FileName, contents, new UTF8Encoding(false));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    MessageBox.Show(this, ex.Message, "Выгрузка не сохранена", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            };
            return button;
        }
    }
}
