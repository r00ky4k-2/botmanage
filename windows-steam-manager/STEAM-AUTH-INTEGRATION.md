# Steam authentication and inventory integration

## Implemented flow

1. The desktop client creates one SteamKit2 SteamClient and callback pump per account.
2. BeginAuthSessionViaQRAsync produces a QR challenge; PollingWaitForResultAsync returns the Steam account name and tokens.
3. SteamKit2 logs on using the QR flow's refresh token as SteamUser.LogOnDetails.AccessToken.
4. The refresh token is stored locally with Windows DPAPI (CurrentUser scope).
5. Before inventory retrieval, GenerateAccessTokenForAppAsync obtains a short-lived access token and rotates the refresh token if Steam returns a new one.
6. The app builds the steamLoginSecure cookie in memory and requests appid=730, contextid=2 inventory pages from Steam Community.

The QR flow and token usage follow the SteamKit2 QR authentication sample: https://github.com/SteamRE/SteamKit/blob/master/Samples/001_AuthenticationWithQrCode/Program.cs

## Security boundaries

- Never persist Steam passwords, Steam Guard one-time codes, web cookies, or access tokens.
- Persist only the refresh token, encrypted with DPAPI CurrentUser.
- Never log QR challenge payloads, cookies, access tokens, refresh tokens, or the Worker sync secret.
- Keep one SteamClient and callback manager per account.
- Do not send Steam session material to the Crystal Lab Worker.
- The Worker sync secret is separate from Steam authentication and is stored locally through DPAPI.

## Verification still required

The code is not considered production-verified until all of these are completed on Windows:

- dotnet restore and Release dotnet build;
- QR login using a test Steam account;
- authenticated Community inventory read, including a private inventory;
- pagination test with more than one page;
- refresh-token renewal test;
- selected-item import to a test shop Steam account;
- verification that manual crystal prices survive subsequent market-price refreshes.

A successful CM login alone does not prove that the Steam Community web cookie is accepted. A successful build alone does not prove Steam-side runtime behavior.