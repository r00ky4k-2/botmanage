using System.Net;
using System.Text.Json;
using BotManage.InventoryExport;

internal static class DraftIntakeChecks
{
    internal static async Task Run()
    {
        const string key = "synthetic-site-key";
        var first = new InventoryRow("20002", "Synthetic | Case", Tradable: false);
        var now = DateTimeOffset.UtcNow;
        var partial = new BotInventory("76561198000000002", now, 1, false, [first]);
        var complete = new BotInventory("76561198000000003", now, 1, true, [first with { Tradable = null }]);
        var mock = new Mock();
        using var client = new DraftIntakeClient(mock, TimeSpan.FromMilliseconds(300));

        foreach (var (code, expected) in new[]
        {
            (400, DraftOutcome.Invalid), (401, DraftOutcome.Unauthorized), (403, DraftOutcome.Forbidden),
            (404, DraftOutcome.Unavailable), (409, DraftOutcome.SessionUnavailable), (413, DraftOutcome.TooLarge),
            (503, DraftOutcome.Unavailable), (302, DraftOutcome.UnexpectedReply)
        })
        {
            mock.Reply = (_, _) => Task.FromResult(Response(code, """{"code":"draft_session_unavailable"}"""));
            Check(await client.SendAsync(partial, key) == expected, $"status {code}");
        }
        mock.Reply = (_, _) => Task.FromResult(Response(409, """{"code":"export_conflict"}"""));
        Check(await client.SendAsync(partial, key) == DraftOutcome.Conflict, "conflict");
        mock.Reply = async (_, token) => { await Task.Delay(TimeSpan.FromSeconds(5), token); return Response(503, "{}"); };
        Check(await client.SendAsync(partial, key) == DraftOutcome.Timeout, "timeout");

        mock.Reply = (_, _) => Task.FromResult(Receipt(partial, true));
        Check(await client.SendAsync(partial, key) == DraftOutcome.Replayed, "retry receipt");
        Check(mock.Bodies[^1] == mock.Bodies[^2], "retry uses identical ID and payload");
        using var sent = JsonDocument.Parse(mock.Bodies[^1]);
        var body = sent.RootElement;
        var row = body.GetProperty("items")[0];
        Check(body.GetProperty("kind").GetString() == "partial", "partial despite matching count");
        Check(body.GetProperty("botSteamId").GetString() == partial.BotSteamId, "source bot");
        Check(row.GetProperty("tradeBanned").GetBoolean() && !row.TryGetProperty("priceCrystals", out _), "known restriction and no price");
        Check(!mock.Bodies.Any(value => value.Contains(key, StringComparison.Ordinal)) &&
            !partial.ToJson().Contains(key, StringComparison.Ordinal), "key only in bearer header");

        mock.Reply = (_, _) => Task.FromResult(Receipt(complete, false));
        Check(await client.SendAsync(complete, key) == DraftOutcome.Accepted, "second bot receipt");
        using var sentComplete = JsonDocument.Parse(mock.Bodies[^1]);
        var full = sentComplete.RootElement;
        Check(full.GetProperty("kind").GetString() == "complete" &&
            full.GetProperty("botSteamId").GetString() == complete.BotSteamId &&
            full.GetProperty("exportId").GetString() != partial.ExportId &&
            full.GetProperty("items")[0].GetProperty("tradeBanned").ValueKind == JsonValueKind.Null, "independent bot and unknown state");
        mock.Reply = (_, _) => Task.FromResult(Receipt(partial, false));
        Check(await client.SendAsync(complete, key) == DraftOutcome.UnexpectedReply, "mismatched receipt");
        var before = mock.Bodies.Count;
        var empty = new BotInventory(partial.BotSteamId, now, null, false, []);
        Check(await client.SendAsync(empty, key) == DraftOutcome.Invalid && mock.Bodies.Count == before, "empty partial stays local");
        Console.WriteLine("20 synthetic draft transport checks passed");
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
    }

    private static HttpResponseMessage Response(int status, string body) =>
        new((HttpStatusCode)status) { Content = new StringContent(body) };

    private static HttpResponseMessage Receipt(BotInventory list, bool replay) =>
        Response(200, JsonSerializer.Serialize(new { success = true, exportId = list.ExportId, received = list.Items.Count, replay }));

    private sealed class Mock : HttpMessageHandler
    {
        internal readonly List<string> Bodies = [];
        internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Reply = (_, _) => throw new Exception("No reply");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Check(request.Method == HttpMethod.Post &&
                request.RequestUri?.AbsoluteUri == "https://crystal-lab.riqzon2.workers.dev/api/admin/bot-draft-intake" &&
                request.Headers.Authorization?.Scheme == "Bearer" &&
                request.Headers.Authorization.Parameter == "synthetic-site-key" &&
                request.Content?.Headers.ContentType?.MediaType == "application/json", "request contract");
            Bodies.Add(await request.Content!.ReadAsStringAsync(token));
            return await Reply(request, token);
        }
    }
}
