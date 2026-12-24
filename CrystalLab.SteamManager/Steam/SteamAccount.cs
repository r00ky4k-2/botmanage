namespace CrystalLab.SteamManager.Steam;

public enum SteamAccountState { NotConnected, Connecting, AwaitingQrConfirmation, AwaitingGuardCode, Connected, ReauthenticationRequired, RateLimited, Error }

public sealed class SteamAccount
{
    public required string LocalId { get; init; }
    public required string AccountName { get; set; }
    public string? SteamId64 { get; set; }
    public SteamAccountState State { get; set; } = SteamAccountState.NotConnected;
    public string? LastError { get; set; }
}
