using System.Net;
using System.Text;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Http;
using PersonalMcp.Core;
using PersonalMcp.Google;

namespace PersonalMcp.Tests;

[TestClass]
public sealed class GoogleProviderTests
{
    [TestMethod]
    public async Task ProfileLockRejectsRelativeRoot()
    {
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            async () => await GoogleProfileLock.AcquireAsync("private", "relative", CancellationToken.None));
    }

    [TestMethod]
    public async Task TokenStorePreservesRefreshAndExpiryAndIsolatesDeletion()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Token protection requires Windows.");
        }

        string directory = Path.Combine(Environment.CurrentDirectory, $"google-test-{Guid.NewGuid():N}");
        try
        {
            var privateStore = new GoogleTokenStore("one@example.com", rootDirectory: directory);
            var workStore = new GoogleTokenStore("two@example.com", rootDirectory: directory);
            DateTime issued = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            await privateStore.StoreAsync("one@example.com", new TokenResponse
            {
                AccessToken = "private-access",
                RefreshToken = "private-refresh",
                IssuedUtc = issued,
                ExpiresInSeconds = 3600,
            });
            await workStore.StoreAsync("two@example.com", new TokenResponse { RefreshToken = "work-refresh" });

            TokenResponse token = await privateStore.GetAsync<TokenResponse>("one@example.com");

            Assert.AreEqual("private-refresh", token.RefreshToken);
            Assert.AreEqual(issued, token.IssuedUtc);
            Assert.AreEqual(3600L, token.ExpiresInSeconds);
            Assert.ThrowsExactly<ArgumentException>(() => privateStore.GetAsync<TokenResponse>("two@example.com"));
            await privateStore.DeleteAsync<TokenResponse>("one@example.com");
            Assert.IsNull(await privateStore.GetAsync<TokenResponse>("one@example.com"));
            Assert.AreEqual("work-refresh", (await workStore.GetAsync<TokenResponse>("two@example.com")).RefreshToken);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task RefreshPersistsOriginalRefreshTokenWhenResponseOmitsIt()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Token protection requires Windows.");
        }

        string directory = Path.Combine(Environment.CurrentDirectory, $"google-test-{Guid.NewGuid():N}");
        try
        {
            var store = new GoogleTokenStore("one@example.com", rootDirectory: directory);
            var initial = new TokenResponse { AccessToken = "old", RefreshToken = "refresh", ExpiresInSeconds = 1 };
            await store.StoreAsync("one@example.com", initial);
            using var flow = new GoogleAuthorizationCodeFlow(new GoogleAuthorizationCodeFlow.Initializer
            {
                ClientSecrets = new ClientSecrets { ClientId = "client", ClientSecret = "secret" },
                DataStore = store,
                HttpClientFactory = new FakeHttpClientFactory(new Handler(_ =>
                    """{"access_token":"new","expires_in":3600,"token_type":"Bearer"}""")),
            });
            var credential = new UserCredential(flow, "one@example.com", initial);

            bool refreshed = await credential.RefreshTokenAsync(CancellationToken.None);

            TokenResponse saved = await store.GetAsync<TokenResponse>("one@example.com");
            Assert.IsTrue(refreshed);
            Assert.AreEqual("new", saved.AccessToken);
            Assert.AreEqual("refresh", saved.RefreshToken);
            Assert.AreEqual(3600L, saved.ExpiresInSeconds);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task InvalidRefreshPreservesProviderErrorAndDeletesOnlyThatProfile()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Token protection requires Windows.");
        }

        string directory = Path.Combine(Environment.CurrentDirectory, $"google-test-{Guid.NewGuid():N}");
        try
        {
            var privateStore = new GoogleTokenStore("one@example.com", rootDirectory: directory);
            var workStore = new GoogleTokenStore("two@example.com", rootDirectory: directory);
            var initial = new TokenResponse { AccessToken = "old", RefreshToken = "revoked" };
            await privateStore.StoreAsync("one@example.com", initial);
            await workStore.StoreAsync("two@example.com", new TokenResponse { RefreshToken = "work-refresh" });
            using var flow = new GoogleAuthorizationCodeFlow(new GoogleAuthorizationCodeFlow.Initializer
            {
                ClientSecrets = new ClientSecrets { ClientId = "client", ClientSecret = "secret" },
                DataStore = privateStore,
                HttpClientFactory = new FakeHttpClientFactory(new ErrorHandler()),
            });
            var credential = new UserCredential(flow, "one@example.com", initial);

            TokenResponseException error = await Assert.ThrowsExactlyAsync<TokenResponseException>(
                () => credential.RefreshTokenAsync(CancellationToken.None));

            Assert.AreEqual("invalid_grant", error.Error.Error);
            Assert.IsNull(await privateStore.GetAsync<TokenResponse>("one@example.com"));
            Assert.AreEqual("work-refresh", (await workStore.GetAsync<TokenResponse>("two@example.com")).RefreshToken);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task SubsecondWindowRoundsOutward()
    {
        string? eventsUrl = null;
        using var client = new HttpClient(new Handler(request =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            if (url.Contains("calendarList"))
            {
                return """{"items":[{"id":"id","timeZone":"UTC"}]}""";
            }

            eventsUrl = url;
            return """{"items":[{"id":"event","start":{"dateTime":"2026-03-01T10:00:00Z"},"end":{"dateTime":"2026-03-01T10:00:01Z"}},{"id":"outside","start":{"dateTime":"2026-03-01T10:00:00Z"},"end":{"dateTime":"2026-03-01T10:00:00.250Z"}}]}""";
        }));
        var api = new GoogleApi(client, (_, _) => Task.FromResult("fake"));
        DateTimeOffset start = Calendar.ParseInstant("2026-03-01T10:00:00.250Z");
        DateTimeOffset end = Calendar.ParseInstant("2026-03-01T10:00:00.300Z");

        List<CalendarEvent> events = await api.EventsAsync("private", start, end, CancellationToken.None);
        Assert.IsNotNull(eventsUrl);
        Assert.Contains("timeMin=2026-03-01T10%3A00%3A00.0000000%2B00%3A00", eventsUrl);
        Assert.Contains("timeMax=2026-03-01T10%3A00%3A01.0000000%2B00%3A00", eventsUrl);
        Assert.AreEqual(1, events.Count);
    }

    [TestMethod]
    public async Task ExactSecondEndIsNotExtendedAndOffsetIsRetained()
    {
        string? eventsUrl = null;
        using var client = new HttpClient(new Handler(request =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            if (url.Contains("calendarList"))
            {
                return """{"items":[{"id":"id","timeZone":"UTC"}]}""";
            }

            eventsUrl = url;
            return """{"items":[]}""";
        }));
        var api = new GoogleApi(client, (_, _) => Task.FromResult("fake"));
        var start = DateTimeOffset.Parse("2026-03-01T10:00:00.500+01:00");
        var end = DateTimeOffset.Parse("2026-03-01T10:00:01+01:00");

        await api.EventsAsync("private", start, end, CancellationToken.None);

        Assert.IsNotNull(eventsUrl);
        Assert.Contains("timeMin=2026-03-01T10%3A00%3A00.0000000%2B01%3A00", eventsUrl);
        Assert.Contains("timeMax=2026-03-01T10%3A00%3A01.0000000%2B01%3A00", eventsUrl);
    }

    [TestMethod]
    public async Task CalendarPaginatesFiltersAndUsesCalendarZoneForLocalTimes()
    {
        List<string> requests = [];
        using var client = new HttpClient(new Handler(request =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            requests.Add(url);
            if (url.Contains("calendarList"))
            {
                return """{"items":[{"id":"calendar@example.com","timeZone":"Europe/Stockholm"}]}""";
            }

            return url.Contains("pageToken=")
                ? """{"items":[{"id":"busy","start":{"dateTime":"2026-03-01T10:00:00"},"end":{"dateTime":"2026-03-01T11:00:00"}}]}"""
                : """{"items":[{"id":"free","transparency":"transparent"},{"id":"declined","attendees":[{"self":true,"responseStatus":"declined"}]},{"id":"cancelled","status":"cancelled"}],"nextPageToken":"a+b"}""";
        }));
        var api = new GoogleApi(client, (profile, _) => Task.FromResult(profile));

        List<CalendarEvent> events = await api.EventsAsync("work",
            Calendar.ParseInstant("2026-03-01T08:00:00Z"),
            Calendar.ParseInstant("2026-03-01T12:00:00Z"), CancellationToken.None);

        Assert.AreEqual(3, requests.Count);
        Assert.Contains("pageToken=a%2Bb", requests[2]);
        Assert.AreEqual(Calendar.ParseInstant("2026-03-01T09:00:00Z"), events.Single().Start);
        Assert.AreEqual("google:work:calendar@example.com", events[0].Source);
    }

    [TestMethod]
    public async Task MailRetrievesExternalTextButNotAttachedText()
    {
        List<string> requests = [];
        using var client = new HttpClient(new Handler(request =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            requests.Add(url);
            return url.Contains("/attachments/")
                ? """{"data":"Y2Fmw6k"}"""
                : """{"id":"1","payload":{"mimeType":"multipart/mixed","parts":[{"mimeType":"text/plain","body":{"attachmentId":"body-id"}},{"mimeType":"text/plain","headers":[{"name":"Content-Disposition","value":"attachment"}],"body":{"attachmentId":"file-id"}},{"mimeType":"multipart/mixed","filename":"forwarded.eml","parts":[{"mimeType":"text/plain","body":{"data":"c2VjcmV0"}}]}]}}""";
        }));
        var mail = new GoogleMail(new GoogleApi(client, (_, _) => Task.FromResult("fake")));

        var result = await mail.ReadAsync("private", "1", CancellationToken.None);

        Assert.AreEqual(2, requests.Count);
        Assert.AreEqual(1, result["bodies"]!.AsArray().Count);
        Assert.AreEqual("café", (string?)result["bodies"]![0]!["text"]);
    }

    [TestMethod]
    public async Task MissingNonemptyTextBodyFailsRatherThanReturningIncompleteMessage()
    {
        using var client = new HttpClient(new Handler(_ =>
            """{"payload":{"mimeType":"text/plain","body":{"size":10}}}"""));
        var mail = new GoogleMail(new GoogleApi(client, (_, _) => Task.FromResult("fake")));

        await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => mail.ReadAsync("private", "1", CancellationToken.None));
    }

    [TestMethod]
    public async Task RejectsInvalidAccountAndExternalUrlBeforeGettingToken()
    {
        int tokenRequests = 0;
        using var client = new HttpClient(new Handler(_ => throw new AssertFailedException("Unexpected HTTP request.")));
        var api = new GoogleApi(client, (_, _) => { tokenRequests++; return Task.FromResult("fake"); });

        await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
            api.GetAsync("", "https://gmail.googleapis.com/", CancellationToken.None));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            api.GetAsync("account@example.com", "https://evil.invalid/", CancellationToken.None));
        Assert.AreEqual(0, tokenRequests);
    }

    [TestMethod]
    public async Task CancellationAfterTokenRetrievalDoesNotSendRequest()
    {
        using var cancellation = new CancellationTokenSource();
        using var client = new HttpClient(new Handler(_ => throw new AssertFailedException("Unexpected HTTP request.")));
        var api = new GoogleApi(client, (_, _) =>
        {
            cancellation.Cancel();
            return Task.FromResult("fake");
        });

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            () => api.GetAsync("private", "https://gmail.googleapis.com/", cancellation.Token));
    }

    [TestMethod]
    public async Task ProviderErrorsAreNotReturnedAsEmptyResults()
    {
        using var client = new HttpClient(new Handler(_ => throw new HttpRequestException("provider failed")));
        var api = new GoogleApi(client, (_, _) => Task.FromResult("fake"));

        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => api.EventsAsync("private",
            Calendar.ParseInstant("2026-03-01T08:00:00Z"),
            Calendar.ParseInstant("2026-03-01T12:00:00Z"), CancellationToken.None));
    }

    private sealed class Handler(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(respond(request), Encoding.UTF8, "application/json"),
            });
        }

    }

    private sealed class FakeHttpClientFactory(HttpMessageHandler handler) : global::Google.Apis.Http.IHttpClientFactory
    {
        public ConfigurableHttpClient CreateHttpClient(CreateHttpClientArgs args) =>
            new(new ConfigurableMessageHandler(handler));
    }

    private sealed class ErrorHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("""{"error":"invalid_grant"}""", Encoding.UTF8, "application/json"),
            });
    }
}
