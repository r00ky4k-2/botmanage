using System.IO;
using System.Windows;
using System.Windows.Controls;
using BotManage.InventoryExport;

namespace CrystalLab.SteamManager;

internal sealed class DraftIntakeSection : Expander, IDisposable
{
    private readonly PasswordBox key = new() { MinWidth = 240, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button send = new() { Content = "Отправить на ручную сверку" };
    private readonly TextBlock target = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
    private readonly DraftIntakeClient client;
    private readonly string directory;
    private readonly CancellationTokenSource lifetime = new();
    private BotInventory? selected;
    private bool sending;
    private bool disposed;

    internal DraftIntakeSection(DraftIntakeClient? client, string? directory)
    {
        this.client = client ?? new DraftIntakeClient();
        this.directory = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BotManage", "DraftExports");
        Header = "Привязка к сайту";
        Margin = new Thickness(0, 0, 0, 8);
        var controls = new WrapPanel();
        controls.Children.Add(new Label { Content = "Ключ сайта", Target = key });
        controls.Children.Add(key);
        controls.Children.Add(send);
        System.Windows.Automation.AutomationProperties.SetName(key, "Ключ сайта Crystal Lab");
        var section = new StackPanel();
        section.Children.Add(target);
        section.Children.Add(controls);
        section.Children.Add(status);
        Content = section;
        key.PasswordChanged += (_, _) => UpdateButton();
        send.Click += async (_, _) => await SendAsync();
        UpdateButton();
    }

    internal void SetList(BotInventory? list)
    {
        selected = list;
        target.Text = list is null ? "Выберите полученный список." :
            $"SteamID {list.BotSteamId} · {list.Items.Count} позиций · " +
            (list.Complete ? "полный список" : "частичный список");
        status.Text = "Владелец открывает отдельную сессию сверки для каждого бота. " +
            "Перед отправкой копия JSON сохраняется локально.";
        UpdateButton();
    }

    private void UpdateButton()
    {
        using var entered = key.SecurePassword;
        send.IsEnabled = !disposed && !sending && entered.Length > 0 &&
            selected is not null && (selected.Complete || selected.Items.Count > 0);
    }

    private async Task SendAsync()
    {
        if (sending || disposed || selected is not BotInventory list || !send.IsEnabled) return;
        var cancellation = lifetime.Token;
        sending = true;
        key.IsEnabled = false;
        UpdateButton();
        string bot = $"SteamID {list.BotSteamId}";
        status.Text = $"{bot} · отправляем {list.Items.Count} позиций.";
        try
        {
            await SaveCopyAsync(list, cancellation);
            cancellation.ThrowIfCancellationRequested();
            var outcome = await client.SendAsync(list, key.Password, cancellation);
            if (!disposed)
                status.Text = $"{bot} · {Describe(outcome)} Копия JSON: {Path.Combine(directory, list.ExportId + ".json")}";
        }
        catch (OperationCanceledException) when (disposed) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!disposed) status.Text = $"{bot} · не удалось сохранить копию JSON. Запрос не отправлен.";
        }
        finally
        {
            sending = false;
            if (!disposed)
            {
                key.IsEnabled = true;
                UpdateButton();
            }
        }
    }

    private async Task SaveCopyAsync(BotInventory list, CancellationToken cancellation)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, list.ExportId + ".json");
        var json = list.ToJson();
        if (File.Exists(path))
        {
            if (await File.ReadAllTextAsync(path, cancellation) != json)
                throw new IOException("Local draft differs.");
            return;
        }
        var temporary = Path.Combine(directory, list.ExportId + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await File.WriteAllTextAsync(temporary, json, cancellation);
            File.Move(temporary, path);
        }
        finally { File.Delete(temporary); }
    }

    private static string Describe(DraftOutcome outcome) => outcome switch
    {
        DraftOutcome.Accepted => "Список принят в черновик. Его может проверить владелец.",
        DraftOutcome.Replayed => "Этот экспорт уже принят в ту же сессию.",
        DraftOutcome.Unauthorized => "Сайт отклонил ключ.",
        DraftOutcome.Forbidden => "Ключу не разрешена эта операция для бота.",
        DraftOutcome.SessionUnavailable => "Проверьте открытую сессию владельца и выбранный ключ.",
        DraftOutcome.Conflict => "Сайт сообщил о конфликте экспорта или лимите сессии.",
        DraftOutcome.TooLarge => "Список превышает лимит размера.",
        DraftOutcome.Unavailable => "Маршрут или хранилище недоступны. Можно повторить отправку.",
        DraftOutcome.Timeout => "Ответ не получен вовремя. Повтор использует тот же ID экспорта.",
        DraftOutcome.Invalid => "Сайт или клиент отклонил формат списка или ключа.",
        _ => "Подтверждение сайта не распознано. Проверьте сессию перед повтором."
    };

    public void Dispose()
    {
        disposed = true;
        lifetime.Cancel();
        key.Clear();
        client.Dispose();
        lifetime.Dispose();
    }
}
