using System.Globalization;
using System.Text;
using System.Text.Json;

namespace BotManage.InventoryExport;

public sealed record InventoryRow(string AssetId, string MarketHashName, string? Quality = null,
    bool? StatTrak = null, bool? Souvenir = null, bool? Tradable = null);

public sealed class BotInventory
{
    private static readonly HashSet<string> Qualities = new(StringComparer.Ordinal)
    { "factory_new", "minimal_wear", "field_tested", "well_worn", "battle_scarred" };

    public static bool IsSteamId(string? value) =>
        value is { Length: 17 } && value.StartsWith("7656119", StringComparison.Ordinal) &&
        value.All(char.IsAsciiDigit);

    public string ExportId { get; } = Guid.NewGuid().ToString("D");
    public string BotSteamId { get; }
    public DateTimeOffset ObservedAt { get; }
    public int? ExpectedCount { get; }
    public IReadOnlyList<InventoryRow> Items { get; }
    public bool Complete { get; }

    public BotInventory(string botSteamId, DateTimeOffset observedAt, int? expectedCount,
        bool sourceConfirmedComplete, IEnumerable<InventoryRow> rows)
    {
        if (!IsSteamId(botSteamId))
            throw new ArgumentException("Недопустимый SteamID бота.");
        if (expectedCount is < 0 or > 5000)
            throw new ArgumentException("Ожидаемое количество должно быть от 0 до 5000.");
        BotSteamId = botSteamId;
        ObservedAt = observedAt.ToUniversalTime();
        ExpectedCount = expectedCount;
        var items = new Dictionary<string, InventoryRow>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row.AssetId.Length is < 5 or > 30 || !row.AssetId.All(char.IsAsciiDigit) ||
                string.IsNullOrWhiteSpace(row.MarketHashName) || row.MarketHashName.Length > 160 ||
                row.MarketHashName.Any(char.IsControl) || row.StatTrak == true && row.Souvenir == true)
                throw new ArgumentException("Предмет содержит данные, несовместимые с предпросмотром Crystal Lab.");
            var normalized = row with
            {
                MarketHashName = row.MarketHashName.Trim(),
                Quality = row.Quality is not null && Qualities.Contains(row.Quality) ? row.Quality : null
            };
            if (items.TryGetValue(row.AssetId, out var existing) && existing != normalized)
                throw new ArgumentException("Найдены противоречивые данные для одного Asset ID.");
            items.TryAdd(row.AssetId, normalized);
            if (items.Count > 5000)
                throw new ArgumentException("Crystal Lab принимает до 5000 уникальных предметов на бота.");
        }
        if (expectedCount is int expected && items.Count > expected)
            throw new ArgumentException("Получено больше уникальных предметов, чем ожидалось.");
        Items = Array.AsReadOnly(items.Values.ToArray());
        Complete = sourceConfirmedComplete && expectedCount == items.Count;
    }

    private string UtcTime => ObservedAt.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    public string ToJson() => CheckSize(JsonSerializer.Serialize(new
    {
        botSteamId = BotSteamId, exportId = ExportId, observedAt = UtcTime, expectedCount = ExpectedCount,
        complete = Complete, items = Items
    }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));

    public string ToCsv()
    {
        var csv = new StringBuilder("botSteamId,assetId,marketHashName,quality,statTrak,souvenir,tradable,observedAt,expectedCount,complete\r\n");
        foreach (var row in Items)
        {
            // CSV quoting does not prevent spreadsheet formulas. JSON preserves these names safely.
            if (row.MarketHashName[0] is '=' or '+' or '-' or '@')
                throw new InvalidOperationException("Для этого названия сохраните JSON.");
            csv.AppendJoin(',', new[] { BotSteamId, row.AssetId, Quote(row.MarketHashName), row.Quality,
                Flag(row.StatTrak), Flag(row.Souvenir), Flag(row.Tradable), UtcTime,
                ExpectedCount?.ToString(CultureInfo.InvariantCulture), Flag(Complete) });
            csv.Append("\r\n");
        }
        return CheckSize(csv.ToString());
    }

    private static string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
    private static string? Flag(bool? value) => value.HasValue ? (value.Value ? "true" : "false") : null;

    private static string CheckSize(string text)
    {
        if (Encoding.UTF8.GetByteCount(text) > 2_000_000)
            throw new InvalidOperationException("Файл превышает лимит предпросмотра 2 МБ.");
        return text;
    }
}
