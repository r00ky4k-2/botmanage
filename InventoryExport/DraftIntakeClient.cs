using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace BotManage.InventoryExport;

public enum DraftOutcome
{
    Accepted, Replayed, Invalid, Unauthorized, Forbidden, SessionUnavailable, Conflict,
    TooLarge, Unavailable, Timeout, UnexpectedReply
}

public sealed class DraftIntakeClient : IDisposable
{
    private static readonly Uri Endpoint = new("https://crystal-lab.riqzon2.workers.dev/api/admin/bot-draft-intake");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpClient http;

    public DraftIntakeClient() : this(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false },
        TimeSpan.FromSeconds(20)) { }

    public DraftIntakeClient(HttpMessageHandler handler, TimeSpan timeout)
    {
        http = new HttpClient(handler) { Timeout = timeout, MaxResponseContentBufferSize = 16_384 };
    }

    public async Task<DraftOutcome> SendAsync(BotInventory list, string key, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 512 || key.Any(c => c <= ' ' || c > '~') ||
            (!list.Complete && list.Items.Count == 0))
            return DraftOutcome.Invalid;

        var items = list.Items.Select(row => new
        {
            row.AssetId, row.MarketHashName, row.Quality, row.StatTrak, row.Souvenir,
            tradeBanned = row.Tradable is bool tradable ? !tradable : (bool?)null,
            tradeBanUntil = (string?)null
        }).ToArray();
        // Escaped JSON is at least as large as the normalized UTF-8 array on the server.
        if (JsonSerializer.SerializeToUtf8Bytes(items, Json).Length > 1_000_000)
            return DraftOutcome.TooLarge;
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            list.BotSteamId, list.ExportId, kind = list.Complete ? "complete" : "partial", items
        }, Json);
        if (body.Length > 2_000_000) return DraftOutcome.TooLarge;

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = new ByteArrayContent(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        try
        {
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            switch (response.StatusCode)
            {
                case HttpStatusCode.OK:
                    return await ReadReceiptAsync(response, list, cancellationToken).ConfigureAwait(false);
                case HttpStatusCode.BadRequest: return DraftOutcome.Invalid;
                case HttpStatusCode.Unauthorized: return DraftOutcome.Unauthorized;
                case HttpStatusCode.Forbidden: return DraftOutcome.Forbidden;
                case HttpStatusCode.Conflict:
                    return await ReadConflictAsync(response, cancellationToken).ConfigureAwait(false);
                case HttpStatusCode.RequestEntityTooLarge: return DraftOutcome.TooLarge;
                case HttpStatusCode.NotFound:
                case HttpStatusCode.ServiceUnavailable: return DraftOutcome.Unavailable;
                default: return DraftOutcome.UnexpectedReply;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return DraftOutcome.Timeout;
        }
        catch (HttpRequestException) { return DraftOutcome.Unavailable; }
        catch (JsonException) { return DraftOutcome.UnexpectedReply; }
    }

    private static async Task<DraftOutcome> ReadReceiptAsync(HttpResponseMessage response, BotInventory list,
        CancellationToken cancellationToken)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True ||
            !root.TryGetProperty("exportId", out var id) || id.ValueKind != JsonValueKind.String ||
            id.GetString() != list.ExportId ||
            !root.TryGetProperty("received", out var count) || count.ValueKind != JsonValueKind.Number ||
            !count.TryGetInt32(out int received) || received != list.Items.Count ||
            !root.TryGetProperty("replay", out var replay) ||
            replay.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return DraftOutcome.UnexpectedReply;
        return replay.GetBoolean() ? DraftOutcome.Replayed : DraftOutcome.Accepted;
    }

    private static async Task<DraftOutcome> ReadConflictAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("code", out var code) &&
                code.ValueKind == JsonValueKind.String && code.GetString() == "draft_session_unavailable")
                return DraftOutcome.SessionUnavailable;
        }
        catch (JsonException) { }
        return DraftOutcome.Conflict;
    }

    public void Dispose() => http.Dispose();
}
