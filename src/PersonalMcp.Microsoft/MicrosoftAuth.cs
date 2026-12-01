using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Identity.Client;
using PersonalMcp.Core;

namespace PersonalMcp.Microsoft;

internal sealed class MicrosoftAuth
{
    private static readonly string[] Scopes = ["Mail.Read", "Calendars.Read", "Tasks.Read"];
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<IReadOnlyList<string>> ListAccountsAsync(CancellationToken cancellationToken)
    {
        await MigrateLegacyAccountAsync(cancellationToken);
        return new AccountStore("microsoft").List();
    }

    public static async Task<string> GetTokenAsync(string account, CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            account = AccountIdentity.RequireAccount(account);
            await MigrateLegacyAccountAsync(cancellationToken);
            if (!new AccountStore("microsoft").List().Contains(account, StringComparer.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Microsoft account '{account}' is not authorized. Run the auth command.");
            }

            return await GetTokenCoreAsync(account, cancellationToken);
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task<string> AuthorizeAsync(string? clientId, CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            AuthenticationResult result;
            byte[] cache = [];
            clientId = ResolveClientId(clientId);
            CachedApplication application = CreateApplication(clientId);
            result = await application.Client.AcquireTokenInteractive(Scopes)
                .WithUseEmbeddedWebView(false)
                .ExecuteAsync(cancellationToken);
            cache = application.Cache();
            if (cache.Length == 0)
            {
                throw new InvalidOperationException("Microsoft did not return a cache for the authorized account.");
            }

            string account = await GetIdentityAsync(result.AccessToken, cancellationToken);
            new SecretStore("microsoft", account).Write(MicrosoftTokenEnvelope.Serialize(clientId, cache));
            new AccountStore("microsoft").Add(account);
            return account;
        }
        catch (MsalException)
        {
            throw new InvalidOperationException("Microsoft authentication failed. Check the client configuration and try again.");
        }
        finally
        {
            Gate.Release();
        }
    }

    internal static async Task MigrateLegacyAccountAsync(CancellationToken cancellationToken)
    {
        string? clientId = TryResolveClientId();
        if (clientId is null)
        {
            return;
        }

        await LegacyTokenMigration.MigrateAsync(
            "microsoft",
            "outlook",
            async (legacyCache, token) =>
            {
                CachedApplication application = CreateApplication(clientId, legacyCache);
                IAccount[] accounts = (await application.Client.GetAccountsAsync()).ToArray();
                if (accounts.Length != 1)
                {
                    throw new InvalidOperationException("The legacy Microsoft cache does not contain exactly one account.");
                }

                try
                {
                    AuthenticationResult result = await application.Client.AcquireTokenSilent(Scopes, accounts[0])
                        .ExecuteAsync(token);
                    string account = await GetIdentityAsync(result.AccessToken, token);
                    return new MigratedToken(
                        account,
                        MicrosoftTokenEnvelope.Serialize(clientId, application.Cache()));
                }
                catch (MsalUiRequiredException)
                {
                    token.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("The legacy Microsoft account needs authorization. Run the auth command.");
                }
                catch (MsalException)
                {
                    throw new InvalidOperationException("Microsoft legacy token migration failed. Run the auth command.");
                }
            },
            cancellationToken: cancellationToken);
    }

    private static async Task<string> GetTokenCoreAsync(string account, CancellationToken cancellationToken)
    {
        SecretStore store = new("microsoft", account);
        await using FileStream cacheLock = await AcquireAccountLockAsync(account, cancellationToken: cancellationToken);
        byte[] initialCache = store.Read()
            ?? throw new InvalidOperationException($"Microsoft account '{account}' is not authorized. Run the auth command.");
        MicrosoftTokenEnvelope envelope = MicrosoftTokenEnvelope.Read(initialCache);
        CachedApplication application = CreateApplication(envelope.ClientId, envelope.Cache, store);
        IAccount[] accounts = (await application.Client.GetAccountsAsync()).ToArray();
        if (accounts.Length != 1)
        {
            throw new InvalidOperationException($"The protected Microsoft cache for '{account}' is inconsistent.");
        }

        try
        {
            return (await application.Client.AcquireTokenSilent(Scopes, accounts[0])
                .ExecuteAsync(cancellationToken)).AccessToken;
        }
        catch (MsalUiRequiredException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException($"Microsoft account '{account}' needs authorization. Run the auth command.");
        }
        catch (MsalException)
        {
            throw new InvalidOperationException("Microsoft authentication failed. Run the auth command.");
        }
    }

    internal static async Task<string> GetIdentityAsync(string accessToken, CancellationToken cancellationToken)
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(60),
        };
        using var request = new HttpRequestMessage(
            HttpMethod.Get, "https://graph.microsoft.com/v1.0/me?$select=id,userPrincipalName,mail");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        JsonObject identity = JsonNode.Parse(
            await response.Content.ReadAsStringAsync(cancellationToken))?.AsObject()
            ?? throw new InvalidDataException("Microsoft Graph returned an invalid account identity.");
        return AccountIdentity.RequireAccount(
            (string?)identity["mail"] ?? (string?)identity["userPrincipalName"]
            ?? throw new InvalidDataException("Microsoft Graph did not return an account identity."));
    }

    internal static async Task<T> PreferSilentAsync<T>(
        bool hasAccount,
        Func<CancellationToken, Task<T>> acquireSilent,
        Func<CancellationToken, Task<T>> acquireInteractive,
        CancellationToken cancellationToken)
    {
        if (hasAccount)
        {
            try
            {
                T result = await acquireSilent(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                return result;
            }
            catch (MsalUiRequiredException)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return await acquireInteractive(cancellationToken);
    }

    internal static async Task<FileStream> AcquireAccountLockAsync(
        string account,
        string? rootDirectory = null,
        CancellationToken cancellationToken = default)
    {
        account = AccountIdentity.RequireAccount(account);
        string root = rootDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(root))
        {
            throw new InvalidOperationException("The secure token storage directory must be an absolute path.");
        }

        string directory = Path.Combine(root, "PersonalMcp", "microsoft");
        Directory.CreateDirectory(directory);
        byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(account));
        string path = Path.Combine(directory, $"{Convert.ToHexString(hash).ToLowerInvariant()}.lock");
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException exception) when ((exception.HResult & 0xFFFF) is 32 or 33)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
            }
        }
    }

    private static CachedApplication CreateApplication(
        string clientId,
        byte[]? initialCache = null,
        SecretStore? store = null)
    {
        IPublicClientApplication application = PublicClientApplicationBuilder.Create(clientId)
            .WithAuthority("https://login.microsoftonline.com/consumers")
            .WithRedirectUri("http://localhost")
            .Build();
        byte[] cache = initialCache ?? [];
        if (initialCache is not null)
        {
            application.UserTokenCache.SetBeforeAccess(args => args.TokenCache.DeserializeMsalV3(cache));
        }

        application.UserTokenCache.SetAfterAccess(args =>
        {
            if (args.HasStateChanged)
            {
                cache = args.TokenCache.SerializeMsalV3();
                store?.Write(MicrosoftTokenEnvelope.Serialize(clientId, cache));
            }
        });

        return new CachedApplication(application, () => cache);
    }

    private static string ResolveClientId(string? supplied = null)
    {
        string? clientId = TryResolveClientId(supplied);
        return !string.IsNullOrWhiteSpace(clientId)
            ? clientId
            : throw new InvalidOperationException(
                "MICROSOFT_CLIENT_ID, MICROSOFT_CLIENT_ID_FILE, or an auth client-id argument is required.");
    }

    private static string? TryResolveClientId(string? supplied = null)
    {
        string? clientId = supplied ?? Environment.GetEnvironmentVariable("MICROSOFT_CLIENT_ID");
        if (string.IsNullOrWhiteSpace(clientId))
        {
            string? path = Environment.GetEnvironmentVariable("MICROSOFT_CLIENT_ID_FILE");
            clientId = path is null || !File.Exists(path)
                ? null
                : File.ReadAllText(path).Trim();
        }

        return string.IsNullOrWhiteSpace(clientId) ? null : clientId.Trim();
    }

    private sealed record CachedApplication(IPublicClientApplication Client, Func<byte[]> Cache);

    private sealed record MicrosoftTokenEnvelope(string ClientId, byte[] Cache)
    {
        private static readonly JsonSerializerOptions Options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };

        internal static byte[] Serialize(string clientId, byte[] cache) =>
            JsonSerializer.SerializeToUtf8Bytes(new MicrosoftTokenEnvelope(clientId, cache), Options);

        internal static MicrosoftTokenEnvelope Read(byte[] data)
        {
            try
            {
                MicrosoftTokenEnvelope? envelope = JsonSerializer.Deserialize<MicrosoftTokenEnvelope>(data, Options);
                if (envelope is not null
                    && !string.IsNullOrWhiteSpace(envelope.ClientId)
                    && envelope.Cache is { Length: > 0 })
                {
                    return envelope;
                }
            }
            catch (JsonException)
            {
                // Older account caches contain the MSAL payload directly.
            }

            return new MicrosoftTokenEnvelope(ResolveClientId(), data);
        }
    }
}
