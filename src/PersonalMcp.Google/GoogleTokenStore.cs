using System.Text.Json;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Util.Store;
using PersonalMcp.Core;

namespace PersonalMcp.Google;

internal sealed class GoogleTokenStore : IDataStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { IgnoreReadOnlyProperties = true };
    private readonly string account;
    private readonly SecretStore store;
    private readonly string? clientFile;

    internal GoogleTokenStore(
        string account,
        string? clientFile = null,
        string? rootDirectory = null,
        IProtectedSecretStore? protectedStore = null)
    {
        this.account = AccountIdentity.RequireAccount(account);
        this.clientFile = clientFile;
        store = new SecretStore("google", account, rootDirectory, protectedStore);
    }

    internal string? ClientFile
    {
        get
        {
            TokenEnvelope? envelope = ReadEnvelope();
            return clientFile ?? envelope?.ClientFile;
        }
    }

    internal static byte[] Serialize(string account, TokenResponse token, string clientFile)
    {
        AccountIdentity.RequireAccount(account);
        return JsonSerializer.SerializeToUtf8Bytes(
            new TokenEnvelope(token, clientFile),
            SerializerOptions);
    }

    public Task StoreAsync<T>(string key, T value)
    {
        ValidateKey(key);
        if (value is not TokenResponse token)
        {
            throw new ArgumentException("Google token storage accepts only token responses.", nameof(value));
        }

        store.Write(JsonSerializer.SerializeToUtf8Bytes(
            new TokenEnvelope(token, clientFile ?? ReadEnvelope()?.ClientFile),
            SerializerOptions));
        return Task.CompletedTask;
    }

    public Task DeleteAsync<T>(string key)
    {
        ValidateKey(key);
        store.Delete();
        return Task.CompletedTask;
    }

    public Task<T> GetAsync<T>(string key)
    {
        ValidateKey(key);
        if (typeof(T) != typeof(TokenResponse))
        {
            throw new ArgumentException("Google token storage accepts only token responses.", nameof(T));
        }

        TokenEnvelope? envelope = ReadEnvelope();
        if (envelope is null)
        {
            return Task.FromResult(default(T))!;
        }

        return Task.FromResult((T)(object)envelope.Token);
    }

    public Task ClearAsync() =>
        DeleteAsync<TokenResponse>(account);

    private TokenEnvelope? ReadEnvelope()
    {
        byte[]? data = store.Read();
        return data is null
            ? null
            : JsonSerializer.Deserialize<TokenEnvelope>(data, SerializerOptions)
                ?? throw new InvalidDataException("The protected Google token is invalid.");
    }

    private void ValidateKey(string key)
    {
        if (!string.Equals(key, account, StringComparison.Ordinal))
        {
            throw new ArgumentException("Token key must match the Google account.", nameof(key));
        }
    }

    private sealed record TokenEnvelope(TokenResponse Token, string? ClientFile);
}
