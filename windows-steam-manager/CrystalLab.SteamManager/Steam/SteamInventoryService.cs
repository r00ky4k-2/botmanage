using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace CrystalLab.SteamManager.Steam;

public sealed record SteamInventoryItem(
    string AssetId,
    string Name,
    string Quality,
    string Exterior,
    string ExteriorKey,
    string IconUrl,
    string ClassId,
    string InstanceId,
    decimal? MarketPriceRub,
    bool IsTradable,
    string TradeStatus,
    string MarketHashName,
    string ItemType,
    string Rarity,
    string RarityColor,
    string CatalogDisplayName,
    int BasePrice)
{
    public int DefaultCrystalPrice => MarketPriceRub is > 0
        ? Math.Max(1, (int)Math.Round(MarketPriceRub.Value, MidpointRounding.AwayFromZero))
        : 1;
}

public sealed class SteamInventoryService
{
    private readonly HttpClient _http = new();

    public async Task<IReadOnlyList<SteamInventoryItem>> GetCs2InventoryAsync(
        string steamId64, string steamLoginSecureCookie, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(steamId64) || !ulong.TryParse(steamId64, out _))
            throw new ArgumentException("Некорректный SteamID64.", nameof(steamId64));
        if (string.IsNullOrWhiteSpace(steamLoginSecureCookie) ||
            !steamLoginSecureCookie.StartsWith(steamId64 + "||", StringComparison.Ordinal))
            throw new ArgumentException("Не получена действующая авторизованная Steam-сессия.", nameof(steamLoginSecureCookie));

        var cookies = new CookieContainer();
        var community = new Uri("https://steamcommunity.com/");
        cookies.Add(community, new Cookie("steamLoginSecure", steamLoginSecureCookie)
        {
            Path = "/", Secure = true, HttpOnly = true
        });
        using var inventoryHttp = new HttpClient(new HttpClientHandler
        {
            CookieContainer = cookies,
            UseCookies = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        });

        var assets = new List<JsonElement>();
        var descriptions = new Dictionary<string, JsonElement>();
        string? lastAssetId = null;
        for (var page = 0; page < 10; page++)
        {
            var url = $"https://steamcommunity.com/inventory/{steamId64}/730/2?l=english&count=2000" +
                      (lastAssetId is null ? "" : $"&start_assetid={Uri.EscapeDataString(lastAssetId)}");
            using var response = await inventoryHttp.GetAsync(url, cancellationToken);
            if (response.StatusCode == HttpStatusCode.Forbidden)
                throw new InvalidOperationException("Steam отклонил запрос инвентаря (HTTP 403). Войдите по QR-коду заново.");
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"Steam Inventory вернул HTTP {(int)response.StatusCode}.",
                    null, response.StatusCode);

            using var document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            var root = document.RootElement;
            if (root.TryGetProperty("success", out var success) &&
                success.ValueKind == JsonValueKind.Number && success.GetInt32() == 0)
                throw new InvalidOperationException("Steam не вернул инвентарь. Проверьте настройки приватности.");

            if (root.TryGetProperty("assets", out var pageAssets) && pageAssets.ValueKind == JsonValueKind.Array)
                assets.AddRange(pageAssets.EnumerateArray().Select(x => x.Clone()));
            if (root.TryGetProperty("descriptions", out var pageDescriptions) && pageDescriptions.ValueKind == JsonValueKind.Array)
                foreach (var item in pageDescriptions.EnumerateArray())
                    descriptions[$"{GetString(item, "classid")}_{GetString(item, "instanceid")}"] = item.Clone();

            var more = root.TryGetProperty("more_items", out var moreItems) &&
                       (moreItems.ValueKind == JsonValueKind.Number && moreItems.GetInt32() == 1 ||
                        moreItems.ValueKind == JsonValueKind.True);
            if (!more || !root.TryGetProperty("last_assetid", out var last) || last.ValueKind != JsonValueKind.String)
                break;
            lastAssetId = last.GetString();
            if (string.IsNullOrEmpty(lastAssetId)) break;
        }

        var raw = new List<SteamInventoryItem>();
        var marketableNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var asset in assets)
        {
            var classId = GetString(asset, "classid");
            var instanceId = GetString(asset, "instanceid");
            if (!descriptions.TryGetValue($"{classId}_{instanceId}", out var description)) continue;
            var tags = description.TryGetProperty("tags", out var tagArray) && tagArray.ValueKind == JsonValueKind.Array
                ? tagArray.EnumerateArray().ToArray() : Array.Empty<JsonElement>();
            var typeTag = FindTag(tags, "Type");
            var rarityTag = FindTag(tags, "Rarity");
            var exteriorTag = FindTag(tags, "Exterior");
            var icon = FirstNonEmpty(GetString(description, "icon_url_large"), GetString(description, "icon_url"));
            var marketHash = FirstNonEmpty(GetString(description, "market_hash_name"), GetString(description, "name"));
            var tradable = IsOne(description, "tradable");
            var rarityColor = FindTagColor(tags, "Rarity");
            var itemType = MapItemType(typeTag.InternalName, typeTag.Localized);
            var rarity = MapRarity(rarityTag.InternalName, rarityTag.Localized);
            var itemName = FirstNonEmpty(GetString(description, "name"), marketHash);
            if (ShouldExcludeItem(itemName, marketHash, typeTag, rarityTag, itemType, description)) continue;
            if (IsOne(description, "marketable")) marketableNames.Add(marketHash);
            raw.Add(new SteamInventoryItem(
                GetString(asset, "assetid"),
                FirstNonEmpty(GetString(description, "name"), marketHash),
                FindTag(tags, "Quality").Localized,
                exteriorTag.Localized,
                MapExterior(exteriorTag.InternalName, exteriorTag.Localized),
                string.IsNullOrEmpty(icon) ? "" : $"https://community.cloudflare.steamstatic.com/economy/image/{icon}",
                classId, instanceId, null, tradable,
                tradable ? "Можно обменять" : "Недоступен для обмена",
                marketHash, itemType, rarity, rarityColor,
                itemName, 1));
        }

        var prices = new Dictionary<string, decimal?>(StringComparer.Ordinal);
        foreach (var name in marketableNames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            prices[name] = await GetMarketPriceRubAsync(name, cancellationToken);
            await Task.Delay(200, cancellationToken);
        }

        return raw.Select(item => item with
        {
            MarketPriceRub = prices.TryGetValue(item.MarketHashName, out var price) ? price : null
        }).ToList();
    }

    private async Task<decimal?> GetMarketPriceRubAsync(string marketHashName, CancellationToken cancellationToken)
    {
        try
        {
            var url = "https://steamcommunity.com/market/priceoverview/?appid=730&currency=5&market_hash_name=" +
                      Uri.EscapeDataString(marketHashName);
            using var response = await _http.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var root = doc.RootElement;
            if (!root.TryGetProperty("success", out var success) ||
                !(success.ValueKind == JsonValueKind.True || success.ValueKind == JsonValueKind.Number && success.GetInt32() == 1))
                return null;
            var text = FirstNonEmpty(GetString(root, "median_price"), GetString(root, "lowest_price"));
            return ParseRub(text);
        }
        catch (HttpRequestException) { return null; }
        catch (JsonException) { return null; }
    }

    private static decimal? ParseRub(string value)
    {
        // Extract the numeric portion first. Filtering characters alone would keep
        // the period in the suffix "руб." and turn "6,57 руб." into 657.
        var match = System.Text.RegularExpressions.Regex.Match(value, @"\d[\d\s\u00a0.,]*");
        if (!match.Success) return null;

        var chars = match.Value.Trim().Replace(" ", "").Replace("\u00a0", "").TrimEnd(',', '.');
        var comma = chars.LastIndexOf(',');
        var dot = chars.LastIndexOf('.');
        var decimalAt = Math.Max(comma, dot);
        if (decimalAt >= 0 && chars.Length - decimalAt - 1 is >= 1 and <= 2)
        {
            var whole = chars[..decimalAt].Replace(",", "").Replace(".", "");
            chars = whole + "." + chars[(decimalAt + 1)..].Replace(",", "").Replace(".", "");
        }
        else chars = chars.Replace(",", "").Replace(".", "");

        return decimal.TryParse(chars, NumberStyles.Number, CultureInfo.InvariantCulture, out var result) && result > 0
            ? result : null;
    }

    private static bool ShouldExcludeItem(
        string name, string marketHashName,
        (string InternalName, string Localized) typeTag,
        (string InternalName, string Localized) rarityTag,
        string itemType, JsonElement description)
    {
        var searchable = (name + " " + marketHashName + " " + typeTag.InternalName + " " + typeTag.Localized).ToLowerInvariant();
        if (searchable.Contains("medal") || searchable.Contains("медал") ||
            searchable.Contains("service coin") || searchable.Contains("монета за службу")) return true;
        if (searchable.Contains("storage unit") || searchable.Contains("хранилищ")) return true;

        if (itemType == "Graffiti")
        {
            var isSealedGraffiti = searchable.Contains("sealed graffiti") || searchable.Contains("запечатанное граффити");
            if (!isSealedGraffiti) return true;
            if (description.TryGetProperty("descriptions", out var lines) &&
                lines.ValueKind == JsonValueKind.Array && lines.EnumerateArray().Any(line =>
                {
                    var value = GetString(line, "value").ToLowerInvariant();
                    return value.Contains("uses remaining") || value.Contains("использований осталось") ||
                           value.Contains("краски осталось") || value.Contains("paint remaining") ||
                           value.Contains("uses left") || value.Contains("осталось использований") ||
                           System.Text.RegularExpressions.Regex.IsMatch(value, @"uses?:\s*\d+");
                })) return true;
        }

        var isWeapon = itemType is "Rifle" or "Pistol" or "SMG" or "Shotgun" or "Machinegun";
        var rarity = (rarityTag.InternalName + " " + rarityTag.Localized).ToLowerInvariant();
        return isWeapon && (rarity.Contains("default") || rarity.Contains("standard") || rarity.Contains("стандарт"));
    }

    private static (string InternalName, string Localized) FindTag(JsonElement[] tags, string category)
    {
        foreach (var tag in tags)
            if (string.Equals(GetString(tag, "category"), category, StringComparison.OrdinalIgnoreCase))
                return (GetString(tag, "internal_name"), FirstNonEmpty(GetString(tag, "localized_tag_name"), GetString(tag, "name")));
        return ("", "—");
    }

    private static string FindTagColor(JsonElement[] tags, string category)
    {
        foreach (var tag in tags)
        {
            if (!string.Equals(GetString(tag, "category"), category, StringComparison.OrdinalIgnoreCase)) continue;
            var color = GetString(tag, "color");
            if (color.Length == 6 && color.All(Uri.IsHexDigit)) return "#" + color;
        }
        return "#b0c3d9";
    }

    private static string MapExterior(string internalName, string localized)
    {
        // Steam's Exterior internal names are zero-based:
        // WearCategory0 = Factory New ... WearCategory4 = Battle-Scarred.
        var key = internalName.ToLowerInvariant();
        if (key == "wearcategory0" || localized.Contains("Factory New", StringComparison.OrdinalIgnoreCase) || localized.Contains("Прямо с завода", StringComparison.OrdinalIgnoreCase)) return "factory_new";
        if (key == "wearcategory1" || localized.Contains("Minimal Wear", StringComparison.OrdinalIgnoreCase) || localized.Contains("Немного поношенное", StringComparison.OrdinalIgnoreCase)) return "minimal_wear";
        if (key == "wearcategory2" || localized.Contains("Field-Tested", StringComparison.OrdinalIgnoreCase) || localized.Contains("После полевых", StringComparison.OrdinalIgnoreCase)) return "field_tested";
        if (key == "wearcategory3" || localized.Contains("Well-Worn", StringComparison.OrdinalIgnoreCase) || localized.Contains("Поношенное", StringComparison.OrdinalIgnoreCase)) return "well_worn";
        if (key == "wearcategory4" || localized.Contains("Battle-Scarred", StringComparison.OrdinalIgnoreCase) || localized.Contains("Закалённое", StringComparison.OrdinalIgnoreCase)) return "battle_scarred";
        return "";
    }

    private static string MapItemType(string internalName, string localized)
    {
        var value = (internalName + " " + localized).ToLowerInvariant();
        if (value.Contains("rifle") || value.Contains("винтов")) return "Rifle";
        if (value.Contains("pistol") || value.Contains("пистолет")) return "Pistol";
        if (value.Contains("smg") || value.Contains("пп")) return "SMG";
        if (value.Contains("shotgun") || value.Contains("дробов")) return "Shotgun";
        if (value.Contains("machinegun") || value.Contains("пулем")) return "Machinegun";
        if (value.Contains("gloves") || value.Contains("перчат")) return "Gloves";
        if (value.Contains("knife") || value.Contains("нож")) return "Knife";
        if (value.Contains("sticker") || value.Contains("наклей")) return "Sticker";
        if (value.Contains("graffiti") || value.Contains("граффити")) return "Graffiti";
        if (value.Contains("container") || value.Contains("case") || value.Contains("кейс")) return "Container";
        if (value.Contains("agent") || value.Contains("агент")) return "Agent";
        if (value.Contains("charm") || value.Contains("брелок")) return "Charm";
        if (value.Contains("patch") || value.Contains("нашив")) return "Patch";
        if (value.Contains("music") || value.Contains("музык")) return "Music Kit";
        return string.IsNullOrWhiteSpace(internalName + localized) ? "Other" : FirstNonEmpty(localized, internalName);
    }

    private static string MapRarity(string internalName, string localized)
    {
        var value = (internalName + " " + localized).ToLowerInvariant();
        if (value.Contains("covert") || value.Contains("тайное")) return "Тайное";
        if (value.Contains("classified") || value.Contains("засекреч")) return "Засекреченное";
        if (value.Contains("restricted") || value.Contains("запрещ")) return "Запрещённое";
        if (value.Contains("mil-spec") || value.Contains("армей")) return "Армейское качество";
        if (value.Contains("industrial") || value.Contains("промышлен")) return "Промышленное качество";
        if (value.Contains("consumer") || value.Contains("потребитель")) return "Потребительское качество";
        if (value.Contains("extraordinary") || value.Contains("экстраордин")) return "Экстраординарное";
        if (value.Contains("default") || value.Contains("standard") || value.Contains("стандарт")) return "Стандартное";
        if (value.Contains("common") || value.Contains("базов")) return "Базовое";
        return "Неизвестная редкость";
    }

    private static bool IsOne(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) &&
        (value.ValueKind == JsonValueKind.True || value.ValueKind == JsonValueKind.Number && value.GetInt32() == 1);

    private static string FirstNonEmpty(params string[] values) =>
        values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "—";

    private static string GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";
}
