using SteamKit2;
using SteamKit2.Authentication;
using CrystalLab.SteamManager.Security;

namespace CrystalLab.SteamManager.Steam;

/// <summary>
/// Per-account SteamKit2 QR login. The QR URL is displayed locally; refresh tokens are
/// encrypted with Windows DPAPI and never logged or sent to the website.
/// </summary>
public sealed class SteamSessionService : ISteamSessionService
{
    private sealed class Session
    {
        public required SteamClient Client { get; init; }
        public required CallbackManager Callbacks { get; init; }
        public required SteamUser User { get; init; }
        public required CancellationTokenSource Stop { get; init; }
        public SteamID? SteamId { get; set; }
        public string? AccessToken { get; set; }
        public string? RefreshToken { get; set; }
        public Task? Pump { get; set; }
    }

    private readonly Dictionary<string, Session> _sessions = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly WindowsSecretStore _secretStore = new();

    public event EventHandler<SteamAccount>? AccountStateChanged;
    public event Action<SteamAccount, string>? QrCodeUpdated;

    public async Task StartQrLoginAsync(SteamAccount account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        await _gate.WaitAsync(cancellationToken);
        Session session;
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loggedOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            if (_sessions.ContainsKey(account.LocalId))
                throw new InvalidOperationException("This account already has an active Steam session.");

            var client = new SteamClient();
            var callbacks = new CallbackManager(client);
            var user = client.GetHandler<SteamUser>();
            var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            session = new Session { Client = client, Callbacks = callbacks, User = user, Stop = stop };

            callbacks.Subscribe<SteamClient.ConnectedCallback>(_ => connected.TrySetResult());
            callbacks.Subscribe<SteamClient.DisconnectedCallback>(_ =>
            {
                if (!loggedOn.Task.IsCompleted)
                    loggedOn.TrySetException(new InvalidOperationException("Steam disconnected during login."));
            });
            callbacks.Subscribe<SteamUser.LoggedOnCallback>(callback =>
            {
                if (callback.Result == EResult.OK)
                {
                    session.SteamId = callback.ClientSteamID;
                    account.SteamId64 = callback.ClientSteamID?.ConvertToUInt64().ToString();
                    account.State = SteamAccountState.Connected;
                    account.LastError = null;
                    loggedOn.TrySetResult();
                }
                else
                {
                    account.State = SteamAccountState.Error;
                    account.LastError = $"Steam login failed: {callback.Result}";
                    loggedOn.TrySetException(new InvalidOperationException(account.LastError));
                }
                AccountStateChanged?.Invoke(this, account);
            });

            _sessions.Add(account.LocalId, session);
            account.State = SteamAccountState.Connecting;
            account.LastError = null;
            AccountStateChanged?.Invoke(this, account);
            session.Pump = Task.Run(() =>
            {
                while (!stop.IsCancellationRequested)
                    callbacks.RunWaitCallbacks(TimeSpan.FromMilliseconds(250));
            });
            client.Connect();
        }
        finally { _gate.Release(); }

        try
        {
            await connected.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            var authSession = await session.Client.Authentication.BeginAuthSessionViaQRAsync(new AuthSessionDetails { DeviceFriendlyName = "Crystal Lab Steam Manager", IsPersistentSession = true });
            authSession.ChallengeURLChanged = () => QrCodeUpdated?.Invoke(account, authSession.ChallengeURL);
            account.State = SteamAccountState.AwaitingQrConfirmation;
            AccountStateChanged?.Invoke(this, account);
            QrCodeUpdated?.Invoke(account, authSession.ChallengeURL);

            var pollResponse = await authSession.PollingWaitForResultAsync();
            account.AccountName = pollResponse.AccountName;
            account.State = SteamAccountState.Connecting;
            AccountStateChanged?.Invoke(this, account);
            session.RefreshToken = pollResponse.RefreshToken;
            session.AccessToken = pollResponse.AccessToken;
            session.User.LogOn(new SteamUser.LogOnDetails
            {
                Username = pollResponse.AccountName,
                AccessToken = pollResponse.RefreshToken
            });
            await loggedOn.Task.WaitAsync(TimeSpan.FromSeconds(45), cancellationToken);
            _secretStore.Save(account.LocalId, pollResponse.RefreshToken);
        }
        catch (Exception ex)
        {
            account.State = SteamAccountState.Error;
            account.LastError = ex is TimeoutException ? "Steam login timed out." : ex.Message;
            AccountStateChanged?.Invoke(this, account);
            await DisconnectAsync(account.LocalId, CancellationToken.None);
            throw;
        }
    }


    /// <summary>
    /// Creates a Steam Community web cookie from the authenticated SteamKit session.
    /// The cookie is kept in memory and is only returned to the local inventory client.
    /// </summary>
    public async Task<string> GetWebCookieAsync(string localAccountId, CancellationToken cancellationToken = default)
    {
        if (!_sessions.TryGetValue(localAccountId, out var session) ||
            session.SteamId is null ||
            string.IsNullOrWhiteSpace(session.RefreshToken))
            throw new InvalidOperationException("Steam-сессия не активна. Повторите вход по QR-коду.");

        // Steam access tokens used by steamLoginSecure are short-lived. Renew from the
        // locally held refresh token before each inventory refresh.
        var tokens = await session.Client.Authentication.GenerateAccessTokenForAppAsync(
            session.SteamId, session.RefreshToken, allowRenewal: true);
        session.AccessToken = tokens.AccessToken;
        if (!string.IsNullOrWhiteSpace(tokens.RefreshToken))
        {
            session.RefreshToken = tokens.RefreshToken;
            _secretStore.Save(localAccountId, tokens.RefreshToken);
        }

        return $"{session.SteamId.ConvertToUInt64()}||{session.AccessToken}";
    }

    public async Task DisconnectAsync(string localAccountId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!_sessions.Remove(localAccountId, out var session)) return;
            session.Stop.Cancel();
            try { session.User.LogOff(); } catch { }
            session.Stop.Dispose();
        }
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            foreach (var session in _sessions.Values)
            {
                session.Stop.Cancel();
                try { session.User.LogOff(); } catch { }
                session.Stop.Dispose();
            }
            _sessions.Clear();
        }
        finally { _gate.Release(); _gate.Dispose(); }
    }
}
