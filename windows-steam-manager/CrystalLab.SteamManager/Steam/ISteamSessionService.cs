namespace CrystalLab.SteamManager.Steam;

public interface ISteamSessionService : IAsyncDisposable
{
    event EventHandler<SteamAccount>? AccountStateChanged;
    Task StartQrLoginAsync(SteamAccount account, CancellationToken cancellationToken);
    Task DisconnectAsync(string localAccountId, CancellationToken cancellationToken);
}
