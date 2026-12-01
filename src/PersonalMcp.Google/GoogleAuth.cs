using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Util.Store;
using PersonalMcp.Core;

namespace PersonalMcp.Google;

internal sealed class GoogleAuth
{
    private static readonly string[] Scopes =
    [
        "https://www.googleapis.com/auth/gmail.readonly",
        "https://www.googleapis.com/auth/calendar.readonly",
    ];

    internal static async Task<IReadOnlyList<string>> ListAccountsAsync(CancellationToken cancellationToken)
    {
        await MigrateLegacyAccountsAsync(cancellationToken);
        return new AccountStore("google").List();
    }

    internal static async Task<string> GetAccessTokenAsync(string account, CancellationToken cancellationToken)
    {
        account = AccountIdentity.RequireAccount(account);
        await MigrateLegacyAccountsAsync(cancellationToken);
        if (!new AccountStore("google").List().Contains(account, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Google account '{account}' is not authorized. Run the auth command.");
        }

        using ProtectedFileLock accountLock = await GoogleProfileLock.AcquireAsync(account, null, cancellationToken);
        UserCredential credential = await GetAsync(account, false, cancellationToken);
        using (credential.Flow)
        {
            if (credential.Token.IsStale && !await credential.RefreshTokenAsync(cancellationToken))
            {
                throw new InvalidOperationException($"Google account '{account}' needs authorization. Run the auth command.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            return credential.Token.AccessToken
                ?? throw new InvalidOperationException($"Google account '{account}' has no access token.");
        }
    }

    internal static async Task<string> AuthorizeAsync(
        string? clientFile,
        CancellationToken cancellationToken)
    {
        clientFile ??= ResolveClientFile();
        string pending = $"pending-{Guid.NewGuid():N}";
        var pendingStore = new GoogleTokenStore(pending, clientFile);
        try
        {
            UserCredential credential = await AuthorizePendingAsync(pending, clientFile, pendingStore, cancellationToken);
            using (credential.Flow)
            {
                if (string.IsNullOrEmpty(credential.Token.RefreshToken))
                {
                    throw new InvalidOperationException("Google did not provide a refresh token. Revoke access and authorize again.");
                }

                if (credential.Token.IsStale && !await credential.RefreshTokenAsync(cancellationToken))
                {
                    throw new InvalidOperationException("Google authorization could not be refreshed.");
                }

                string accessToken = credential.Token.AccessToken
                    ?? throw new InvalidOperationException("Google authorization did not return an access token.");
                string account = await GetIdentityAsync(accessToken, cancellationToken);
                using ProtectedFileLock accountLock = await GoogleProfileLock.AcquireAsync(account, null, cancellationToken);
                var accountStore = new GoogleTokenStore(account, clientFile);
                await accountStore.StoreAsync(account, credential.Token);
                new AccountStore("google").Add(account);
                return account;
            }
        }
        finally
        {
            await pendingStore.DeleteAsync<TokenResponse>(pending);
        }
    }

    internal static async Task MigrateLegacyAccountsAsync(CancellationToken cancellationToken)
    {
        foreach (string legacy in new[] { "private", "work" })
        {
            string? legacyClientFile = TryResolveLegacyClientFile(legacy);
            if (legacyClientFile is null)
            {
                continue;
            }

            await LegacyTokenMigration.MigrateAsync(
                "google",
                legacy,
                async (bytes, token) =>
                {
                    TokenResponse legacyToken = JsonSerializer.Deserialize<TokenResponse>(bytes)
                        ?? throw new InvalidDataException($"The legacy Google token for {legacy} is invalid.");
                    string clientFile = legacyClientFile;
                    UserCredential credential = CredentialFromToken(
                        legacy, legacyToken, clientFile, new MemoryDataStore(legacy, legacyToken));
                    try
                    {
                        if (credential.Token.IsStale && !await credential.RefreshTokenAsync(token))
                        {
                            throw new InvalidOperationException($"The legacy Google account {legacy} needs authorization.");
                        }

                        string accessToken = credential.Token.AccessToken
                            ?? throw new InvalidOperationException($"The legacy Google account {legacy} has no access token.");
                        string account = await GetIdentityAsync(accessToken, token);
                        return new MigratedToken(
                            account,
                            GoogleTokenStore.Serialize(account, credential.Token, clientFile));
                    }
                    finally
                    {
                        credential.Flow.Dispose();
                    }
                },
                cancellationToken: cancellationToken);
        }
    }

    internal static async Task<string> GetIdentityAsync(string accessToken, CancellationToken cancellationToken)
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(60),
        };
        using var request = new HttpRequestMessage(
            HttpMethod.Get, "https://gmail.googleapis.com/gmail/v1/users/me/profile");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        JsonObject payload = JsonNode.Parse(
            await response.Content.ReadAsStringAsync(cancellationToken))?.AsObject()
            ?? throw new InvalidDataException("Google returned an invalid account identity.");
        return AccountIdentity.RequireAccount((string?)payload["emailAddress"]
            ?? throw new InvalidDataException("Google did not return an account identity."));
    }

    private static async Task<UserCredential> GetAsync(
        string account,
        bool interactive,
        CancellationToken cancellationToken)
    {
        var store = new GoogleTokenStore(account);
        string clientFile = store.ClientFile ?? ResolveClientFile();
        if (interactive)
        {
            return await AuthorizePendingAsync(account, clientFile, store, cancellationToken);
        }

        TokenResponse token = await store.GetAsync<TokenResponse>(account)
            ?? throw new InvalidOperationException($"Google account '{account}' is not authorized. Run the auth command.");
        return CredentialFromToken(account, token, clientFile, store);
    }

    private static async Task<UserCredential> AuthorizePendingAsync(
        string userId,
        string clientFile,
        GoogleTokenStore store,
        CancellationToken cancellationToken)
    {
        ClientSecrets secrets = LoadSecrets(clientFile);
        return await GoogleWebAuthorizationBroker.AuthorizeAsync(
            new GoogleAuthorizationCodeFlow.Initializer { ClientSecrets = secrets },
            Scopes,
            userId,
            true,
            cancellationToken,
            store);
    }

    private static UserCredential CredentialFromToken(
        string account,
        TokenResponse token,
        string clientFile,
        IDataStore store)
    {
        var flow = new GoogleAuthorizationCodeFlow(new GoogleAuthorizationCodeFlow.Initializer
        {
            ClientSecrets = LoadSecrets(clientFile),
            Scopes = Scopes,
            DataStore = store,
        });
        return new UserCredential(flow, account, token);
    }

    private static ClientSecrets LoadSecrets(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return GoogleClientSecrets.FromStream(stream).Secrets;
    }

    private static string ResolveClientFile()
    {
        return Environment.GetEnvironmentVariable("GOOGLE_CLIENT_FILE")
            ?? Environment.GetEnvironmentVariable("GOOGLE_PRIVATE_CLIENT_FILE")
            ?? Environment.GetEnvironmentVariable("GOOGLE_WORK_CLIENT_FILE")
            ?? throw new InvalidOperationException("GOOGLE_CLIENT_FILE must point to a Google OAuth desktop client JSON file.");
    }

    private static string? TryResolveLegacyClientFile(string legacy)
    {
        return Environment.GetEnvironmentVariable($"GOOGLE_{legacy.ToUpperInvariant()}_CLIENT_FILE")
            ?? Environment.GetEnvironmentVariable("GOOGLE_CLIENT_FILE");
    }

    private sealed class MemoryDataStore(string account, TokenResponse token) : IDataStore
    {
        private TokenResponse? current = token;

        public Task StoreAsync<T>(string key, T value)
        {
            Validate(key);
            current = value as TokenResponse
                ?? throw new ArgumentException("Unsupported token type.", nameof(value));
            return Task.CompletedTask;
        }

        public Task DeleteAsync<T>(string key)
        {
            Validate(key);
            current = null;
            return Task.CompletedTask;
        }

        public Task<T> GetAsync<T>(string key)
        {
            Validate(key);
            return Task.FromResult((T?)(object?)current)!;
        }

        public Task ClearAsync()
        {
            current = null;
            return Task.CompletedTask;
        }

        private void Validate(string key)
        {
            if (key != account)
            {
                throw new ArgumentException("Unexpected token key.", nameof(key));
            }
        }
    }
}
