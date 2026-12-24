using BotManage.InventoryExport;
using System.Text.Json;

const string first = "76561198000000002", second = "76561198000000003";
var time = DateTimeOffset.Parse("2026-12-24T11:59:30Z");
var item = new InventoryRow("90071992547409930", "Example, \"quoted\"", "field_tested", false, false, false);
var unknown = new InventoryRow("20002", "Example Case", "unknown");
var list = new BotInventory(first, time, 2, false, [item, item, unknown]);
var another = new BotInventory(second, time, null, false, [item]);
Check(list.Items.Count == 2 && another.Items.Count == 1, "dedupe by bot and asset");
Check(!list.Complete && !another.Complete, "counts do not prove completeness");
Check(new BotInventory(first, time, 2, true, [item, unknown]).Complete, "independent confirmation");
Check(!new BotInventory(first, time, 3, true, [item]).Complete, "count mismatch");
Check(list.Items[1].Quality is null, "unknown quality retained as unknown");
Check(list.Items[0].Tradable == false, "restricted item retained");
using var parsed = JsonDocument.Parse(list.ToJson());
var root = parsed.RootElement;
Check(root.GetProperty("items")[0].GetProperty("assetId").GetString() == item.AssetId, "precise string ID");
Check(root.GetProperty("observedAt").GetString() == "2026-12-24T11:59:30.000Z", "UTC timestamp");
Check(list.ToCsv().Contains("\"Example, \"\"quoted\"\"\""), "CSV quotes");
Check(another.Items[0].AssetId == item.AssetId && another.BotSteamId != list.BotSteamId, "per-bot files");
Reject(() => new BotInventory(first, time, null, false, [item, item with { Tradable = true }]));
Reject(() => new BotInventory("123", time, null, false, [item]));
Reject(() => new BotInventory(first, time, 0, false, [item]));
Reject(() => new BotInventory(first, time, null, false, [item with { AssetId = "bad" }]));
Check(new BotInventory(first, time, null, false, []).ToCsv().Split("\r\n").Length == 2, "empty CSV");
var formula = new BotInventory(first, time, null, false, [item with { MarketHashName = "=EXAMPLE" }]);
try { formula.ToCsv(); throw new Exception("Formula CSV accepted"); }
catch (InvalidOperationException) { }
if (args.Length == 1)
{
    Directory.CreateDirectory(args[0]);
    File.WriteAllText(Path.Combine(args[0], "sample.json"), list.ToJson());
    File.WriteAllText(Path.Combine(args[0], "sample.csv"), list.ToCsv());
}
Console.WriteLine("16 synthetic inventory export checks passed");
await DraftIntakeChecks.Run();

static void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
}

static void Reject(Func<BotInventory> action)
{
    try { action(); throw new Exception("Invalid export input accepted"); }
    catch (ArgumentException) { }
}
