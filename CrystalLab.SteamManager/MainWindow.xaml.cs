using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using CrystalLab.SteamManager.Security;
using CrystalLab.SteamManager.Steam;

namespace CrystalLab.SteamManager;

public partial class MainWindow : Window
{
    private static readonly HttpClient Api = new() { Timeout = TimeSpan.FromSeconds(45) };
    private readonly SteamSessionService _steam = new();
    private readonly SteamInventoryService _inventory = new();
    private readonly WindowsSecretStore _secrets = new();
    private QrLoginWindow? _qrWindow;
    public ObservableCollection<SteamAccountViewModel> Accounts { get; } = new();
    public ObservableCollection<InventoryItemViewModel> InventoryItems { get; } = new();

    public MainWindow()
    {
        InitializeComponent();
        AccountsList.ItemsSource = Accounts;
        InventoryGrid.ItemsSource = InventoryItems;
        SyncSecretInput.Password = _secrets.Read("shop-sync") ?? "";
        _steam.QrCodeUpdated += OnQrCodeUpdated;
        _steam.AccountStateChanged += OnAccountStateChanged;
    }

    private async void AddBot_Click(object sender, RoutedEventArgs e)
    {
        var account = new SteamAccount
        {
            LocalId = Guid.NewGuid().ToString("N"),
            AccountName = "Новый Steam-аккаунт"
        };
        var viewModel = new SteamAccountViewModel(account);
        Accounts.Add(viewModel);
        AccountsList.SelectedItem = viewModel;
        _qrWindow = new QrLoginWindow { Owner = this };
        _qrWindow.Show();
        StatusText.Text = "Подключаемся к Steam…";
        try
        {
            await _steam.StartQrLoginAsync(account, CancellationToken.None);
            StatusText.Text = $"Steam-аккаунт {account.AccountName} подключён.";
            _qrWindow?.Close();
            _qrWindow = null;
        }
        catch (Exception ex)
        {
            StatusText.Text = "Не удалось выполнить вход: " + ex.Message;
            _qrWindow?.SetStatus("Ошибка входа. Закройте окно и попробуйте снова.");
            MessageBox.Show(this, ex.Message, "Ошибка Steam-входа", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void RefreshInventory_Click(object sender, RoutedEventArgs e)
    {
        if (AccountsList.SelectedItem is not SteamAccountViewModel selected ||
            selected.Account.State != SteamAccountState.Connected ||
            string.IsNullOrWhiteSpace(selected.Account.SteamId64))
        {
            MessageBox.Show(this, "Сначала подключите и выберите Steam-аккаунт.", "Инвентарь",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var displayedSteamId = selected.SteamId;
            StatusText.Text = "Загружаем инвентарь CS2 из Steam…";
            InventorySubtitle.Text = "Запрос к Steam Community Inventory…";
            var steamCookie = await _steam.GetWebCookieAsync(selected.Account.LocalId);
            var items = await _inventory.GetCs2InventoryAsync(selected.Account.SteamId64, steamCookie);
            if (!ReferenceEquals(AccountsList.SelectedItem, selected) || selected.SteamId != displayedSteamId) return;
            InventoryItems.Clear();
            foreach (var item in items)
            {
                var vm = new InventoryItemViewModel(item);
                vm.PropertyChanged += InventoryItem_PropertyChanged;
                InventoryItems.Add(vm);
            }
            UpdateSelectionCount();
            CaptureDisplayedInventory(displayedSteamId);
            InventorySubtitle.Text = $"SteamID64: {selected.Account.SteamId64}. Загружено предметов: {items.Count}.";
            StatusText.Text = items.Count == 0 ? "Инвентарь пуст или Steam не вернул предметы." : $"Загружено предметов: {items.Count}.";
        }
        catch (Exception ex)
        {
            InventorySubtitle.Text = "Не удалось загрузить инвентарь.";
            StatusText.Text = ex.Message;
            MessageBox.Show(this, ex.Message, "Ошибка загрузки инвентаря", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in InventoryItems) item.IsSelected = item.CanSelect;
        UpdateSelectionCount();
    }

    private void DeselectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in InventoryItems) item.IsSelected = false;
        UpdateSelectionCount();
    }

    private async void PublishSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = InventoryItems.Where(x => x.IsSelected).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show(this, "Сначала отметь предметы для публикации.", "Crystal Lab",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!ulong.TryParse(ShopSteamIdInput.Text.Trim(), out _) || ShopSteamIdInput.Text.Trim().Length < 15)
        {
            MessageBox.Show(this, "Укажи корректный SteamID64 складского аккаунта.", "Настройки публикации",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (AccountsList.SelectedItem is not SteamAccountViewModel activeAccount ||
            !string.Equals(activeAccount.Account.SteamId64, ShopSteamIdInput.Text.Trim(), StringComparison.Ordinal))
        {
            MessageBox.Show(this, "Для публикации выбери в приложении тот же Steam-аккаунт, чей SteamID64 указан как складской в настройках Worker.",
                "Не совпадает Steam-аккаунт", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(SyncSecretInput.Password))
        {
            MessageBox.Show(this, "Введи SHOP_BOT_SYNC_SECRET из настроек Backend Worker.", "Настройки публикации",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var payloadItems = new List<object>();
        foreach (var item in selected)
        {
            if (!int.TryParse(item.PriceCrystalsText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var price) ||
                price < 1 || price > 100000000)
            {
                MessageBox.Show(this, $"Проверь цену в кристаллах у предмета «{item.Name}». Нужное значение — целое число от 1 до 100 000 000.",
                    "Некорректная цена", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            payloadItems.Add(new
            {
                assetId = item.AssetId,
                marketHashName = item.MarketHashName,
                quality = string.IsNullOrWhiteSpace(item.ExteriorKey) ? "factory_new" : item.ExteriorKey,
                floatValue = (double?)null,
                statTrak = item.IsStatTrak,
                souvenir = item.IsSouvenir,
                pattern = (string?)null,
                tradeBanned = !item.IsTradable,
                tradeBanUntil = (string?)null,
                imageUrl = item.IconUrl,
                marketPriceRub = item.MarketPriceRubValue,
                priceCrystals = price,
                catalog = new
                {
                    displayName = item.CatalogDisplayName,
                    itemType = item.ItemType,
                    rarity = item.Rarity,
                    rarityColor = item.RarityColor,
                    basePrice = Math.Max(1, item.DefaultCrystalPrice)
                }
            });
        }

        if (!Uri.TryCreate(ApiBaseUrlInput.Text.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var baseUri) ||
            (baseUri.Scheme != Uri.UriSchemeHttps && !baseUri.IsLoopback))
        {
            MessageBox.Show(this, "Укажи корректный HTTPS-адрес сайта/API.", "Настройки публикации",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            _secrets.Save("shop-sync", SyncSecretInput.Password);
            var endpoint = new Uri(baseUri, "api/shop/bot-import-selected");
            var imported = 0;
            const int batchSize = 100;
            for (var offset = 0; offset < payloadItems.Count; offset += batchSize)
            {
                var batch = payloadItems.Skip(offset).Take(batchSize).ToList();
                using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", SyncSecretInput.Password);
                request.Content = JsonContent.Create(new { botSteamId = ShopSteamIdInput.Text.Trim(), items = batch });
                StatusText.Text = $"Отправляем предметы: {Math.Min(offset + batch.Count, payloadItems.Count)} из {payloadItems.Count}…";
                using var response = await Api.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();
                using var json = JsonDocument.Parse(body);
                var root = json.RootElement;
                if (!response.IsSuccessStatusCode || !root.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True)
                {
                    var error = root.TryGetProperty("error", out var errorValue) ? errorValue.GetString() : null;
                    throw new InvalidOperationException($"Уже отправлено {imported} из {payloadItems.Count}. " +
                        (error ?? $"Сервер вернул HTTP {(int)response.StatusCode}."));
                }
                imported += root.TryGetProperty("imported", out var importedValue) ? importedValue.GetInt32() : batch.Count;
            }
            StatusText.Text = $"Успешно опубликовано: {imported}.";
            MessageBox.Show(this, $"Отправлено: {imported} предметов. Предметы появятся в магазине только при условии, что выбран именно Steam-аккаунт из SHOP_BOT_STEAM_IDS.",
                "Публикация завершена", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            StatusText.Text = "Ошибка публикации: " + ex.Message;
            MessageBox.Show(this, ex.Message, "Не удалось опубликовать предметы", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void InventoryCard_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // Editing the crystal-price TextBox must not toggle the card selection.
        if (e.OriginalSource is DependencyObject source && FindVisualParent<TextBox>(source) is not null)
            return;
        if (sender is Border border && border.DataContext is InventoryItemViewModel item && item.CanSelect)
            item.IsSelected = !item.IsSelected;
    }

    private static T? FindVisualParent<T>(DependencyObject child) where T : DependencyObject
    {
        var current = child;
        while (current is not null)
        {
            if (current is T match) return match;
            current = System.Windows.Media.VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void SelectionCheckBox_Click(object sender, RoutedEventArgs e) => e.Handled = true;

    private void InventoryItem_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InventoryItemViewModel.IsSelected))
            UpdateSelectionCount();
    }

    private void UpdateSelectionCount()
    {
        SelectionCount.Text = $"Выбрано: {InventoryItems.Count(x => x.IsSelected)} из {InventoryItems.Count}";
    }

    private void OnQrCodeUpdated(SteamAccount account, string url) =>
        Dispatcher.Invoke(() => _qrWindow?.SetChallenge(url));

    private void OnAccountStateChanged(object? sender, SteamAccount account)
    {
        Dispatcher.Invoke(() =>
        {
            var vm = Accounts.FirstOrDefault(x => x.Account.LocalId == account.LocalId);
            vm?.Refresh();
            AccountsList.Items.Refresh();
            if (AccountsList.SelectedItem is SteamAccountViewModel selected && selected.Account.LocalId == account.LocalId)
                InventorySubtitle.Text = account.State == SteamAccountState.Connected
                    ? $"SteamID64: {account.SteamId64}. Нажмите «Обновить инвентарь»."
                    : account.LastError ?? account.State.ToString();
        });
    }

    private void AccountsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        InventoryItems.Clear();
        UpdateSelectionCount();
        if (AccountsList.SelectedItem is SteamAccountViewModel account)
        {
            InventoryTitle.Text = $"Инвентарь — {account.DisplayName}";
            InventorySubtitle.Text = account.Account.State == SteamAccountState.Connected
                ? $"SteamID64: {account.Account.SteamId64}. Нажмите «Обновить инвентарь»."
                : account.Status;
        }
        else
        {
            InventoryTitle.Text = "Инвентарь";
            InventorySubtitle.Text = "Выберите аккаунт слева, чтобы просмотреть его инвентарь.";
        }
    }

    protected override async void OnClosed(EventArgs e)
    {
        await _steam.DisposeAsync();
        base.OnClosed(e);
    }
}

public sealed class SteamAccountViewModel
{
    public SteamAccountViewModel(SteamAccount account) => Account = account;
    public SteamAccount Account { get; }
    public string DisplayName => Account.AccountName;
    public string SteamId => Account.SteamId64 ?? "SteamID ещё не получен";
    public string Status => Account.State switch
    {
        SteamAccountState.Connected => "Подключён",
        SteamAccountState.AwaitingQrConfirmation => "Ожидает QR-подтверждения",
        SteamAccountState.Connecting => "Подключение…",
        SteamAccountState.Error => "Ошибка входа",
        _ => "Не подключён"
    };
    public void Refresh() { }
}

public sealed class InventoryItemViewModel : INotifyPropertyChanged
{
    private bool _isSelected;
    private string _priceCrystalsText;
    private readonly SteamInventoryItem _item;

    public InventoryItemViewModel(SteamInventoryItem item)
    {
        _item = item;
        _priceCrystalsText = item.DefaultCrystalPrice.ToString(CultureInfo.InvariantCulture);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected == value) return; _isSelected = value; OnPropertyChanged(); }
    }
    public string PriceCrystalsText
    {
        get => _priceCrystalsText;
        set { if (_priceCrystalsText == value) return; _priceCrystalsText = value; OnPropertyChanged(); }
    }
    public string Name => _item.Name;
    public string AssetId => _item.AssetId;
    public string Quality => _item.Quality;
    public string Exterior => _item.Exterior;
    public string ExteriorKey => _item.ExteriorKey;
    public string IconUrl => _item.IconUrl;
    public string AssetLabel => $"Asset: {_item.AssetId}";
    public string MarketHashName => _item.MarketHashName;
    public string ItemType => _item.ItemType;
    public string Rarity => _item.Rarity;
    public string RarityColor => _item.RarityColor;
    public string CatalogDisplayName => _item.CatalogDisplayName;
    public int DefaultCrystalPrice => _item.DefaultCrystalPrice;
    public bool IsTradable => _item.IsTradable;
    public bool CanSelect => true;
    public bool CanPublish => _item.MarketPriceRub is > 0;
    public string PublishStatus => CanPublish ? "Есть цена Steam" : "Нет цены Steam — отправим без рыночной цены";
    public bool IsStatTrak => _item.MarketHashName.StartsWith("StatTrak", StringComparison.OrdinalIgnoreCase);
    public bool IsSouvenir => _item.MarketHashName.StartsWith("Souvenir", StringComparison.OrdinalIgnoreCase);
    public decimal? MarketPriceRubValue => _item.MarketPriceRub;
    public string MarketPriceRub => _item.MarketPriceRub?.ToString("N2", CultureInfo.GetCultureInfo("ru-RU")) ?? "Цена недоступна";
    public string TradeStatus => _item.TradeStatus;
    public string TradeStatusColor => _item.IsTradable ? "#9BE4C7" : "#FFB38A";
    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
