using System.Net;
using System.Text;
using Microsoft.Identity.Client;
using PersonalMcp.Core;
using PersonalMcp.Microsoft;

namespace PersonalMcp.Tests;

[TestClass]
public sealed class MicrosoftProviderTests
{
    [TestMethod]
    public async Task CachedMicrosoftSessionDoesNotOpenBrowser()
    {
        int interactiveCalls = 0;
        using var cancellation = new CancellationTokenSource();

        string result = await MicrosoftAuth.PreferSilentAsync(
            true,
            token =>
            {
                Assert.AreEqual(cancellation.Token, token);
                return Task.FromResult("cached");
            },
            _ =>
            {
                interactiveCalls++;
                return Task.FromResult("interactive");
            },
            cancellation.Token);

        Assert.AreEqual("cached", result);
        Assert.AreEqual(0, interactiveCalls);
    }

    [TestMethod]
    public async Task MicrosoftSessionRequiringInteractionOpensBrowserOnce()
    {
        int silentCalls = 0;
        int interactiveCalls = 0;
        using var cancellation = new CancellationTokenSource();

        string result = await MicrosoftAuth.PreferSilentAsync(
            true,
            _ =>
            {
                silentCalls++;
                return Task.FromException<string>(new MsalUiRequiredException("interaction_required", "Sign-in required."));
            },
            token =>
            {
                Assert.AreEqual(cancellation.Token, token);
                interactiveCalls++;
                return Task.FromResult("interactive");
            },
            cancellation.Token);

        Assert.AreEqual("interactive", result);
        Assert.AreEqual(1, silentCalls);
        Assert.AreEqual(1, interactiveCalls);
    }

    [TestMethod]
    public async Task MissingMicrosoftSessionStartsInteractiveSignIn()
    {
        int silentCalls = 0;
        int interactiveCalls = 0;

        string result = await MicrosoftAuth.PreferSilentAsync(
            false,
            _ =>
            {
                silentCalls++;
                return Task.FromResult("cached");
            },
            _ =>
            {
                interactiveCalls++;
                return Task.FromResult("interactive");
            },
            CancellationToken.None);

        Assert.AreEqual("interactive", result);
        Assert.AreEqual(0, silentCalls);
        Assert.AreEqual(1, interactiveCalls);
    }

    [TestMethod]
    public async Task UnexpectedSilentFailureDoesNotOpenBrowser()
    {
        bool interactiveCalled = false;

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => MicrosoftAuth.PreferSilentAsync(
            true,
            _ => Task.FromException<string>(new InvalidOperationException("Cache failure.")),
            _ =>
            {
                interactiveCalled = true;
                return Task.FromResult("interactive");
            },
            CancellationToken.None));

        Assert.IsFalse(interactiveCalled);
    }

    [TestMethod]
    public async Task CancellationDoesNotOpenBrowserAfterSilentFailure()
    {
        bool interactiveCalled = false;
        using var cancellation = new CancellationTokenSource();

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => MicrosoftAuth.PreferSilentAsync(
            true,
            _ =>
            {
                cancellation.Cancel();
                return Task.FromException<string>(new MsalUiRequiredException("interaction_required", "Sign-in required."));
            },
            _ =>
            {
                interactiveCalled = true;
                return Task.FromResult("interactive");
            },
            cancellation.Token));

        Assert.IsFalse(interactiveCalled);
    }

    [TestMethod]
    public async Task CalendarReadsAllPagesAndExcludesNonBusyEvents()
    {
        List<string> requests = [];
        using var client = new HttpClient(new Handler(request =>
        {
            Assert.AreEqual("Bearer", request.Headers.Authorization?.Scheme);
            Assert.AreEqual("test-token", request.Headers.Authorization?.Parameter);
            Assert.IsTrue(request.Headers.GetValues("Prefer").Contains("outlook.timezone=\"UTC\""));
            string url = request.RequestUri?.AbsoluteUri ?? throw new InvalidOperationException();
            requests.Add(url);
            if (url.EndsWith("/me/calendars"))
            {
                return Ok("""{"value":[{"id":"one"}],"@odata.nextLink":"https://graph.microsoft.com/v1.0/me/calendars?page=2"}""");
            }

            if (url.EndsWith("calendars?page=2"))
            {
                return Ok("""{"value":[{"id":"two"}]}""");
            }

            if (url.Contains("/one/calendarView"))
            {
                return Ok("""
                    {"value":[
                      {"id":"busy","iCalUId":"uid","subject":"meeting","start":{"dateTime":"2026-03-29T09:00:00+02:00","timeZone":"UTC"},"end":{"dateTime":"2026-03-29T10:00:00+02:00","timeZone":"UTC"}},
                      {"id":"free","showAs":"free"},
                      {"id":"declined","responseStatus":{"response":"declined"}},
                      {"id":"cancelled","isCancelled":true}
                    ]}
                    """);
            }

            return Ok("""{"value":[{"id":"allday","start":{"dateTime":"2026-03-29T00:00:00.0000000","timeZone":"UTC"},"end":{"dateTime":"2026-03-30T00:00:00.0000000","timeZone":"UTC"}}]}""");
        }));
        var api = new MicrosoftApi(client, (_, _) => Task.FromResult("test-token"));

        List<CalendarEvent> events = await api.EventsAsync(
            "account@example.com",
            Calendar.ParseInstant("2026-03-29T00:00:00Z"),
            Calendar.ParseInstant("2026-03-31T00:00:00Z"),
            CancellationToken.None);

        Assert.AreEqual(4, requests.Count);
        Assert.AreEqual(2, events.Count);
        Assert.AreEqual(Calendar.ParseInstant("2026-03-29T07:00:00Z"), events[0].Start);
        Assert.AreEqual(Calendar.ParseInstant("2026-03-29T08:00:00Z"), events[0].End);
        Assert.AreEqual("microsoft:account@example.com:one", events[0].Source);
        Assert.AreEqual(Calendar.ParseInstant("2026-03-30T00:00:00Z"), events[1].End);
    }

    [TestMethod]
    public async Task TodoTasksFollowPagesAndEscapeListId()
    {
        List<string> urls = [];
        using var client = new HttpClient(new Handler(request =>
        {
            string url = request.RequestUri?.AbsoluteUri ?? throw new InvalidOperationException();
            urls.Add(url);
            return urls.Count == 1
                ? Ok("""{"value":[{"id":"first"}],"@odata.nextLink":"https://graph.microsoft.com/v1.0/me/todo/lists/list%2Fid/tasks?page=2"}""")
                : Ok("""{"value":[{"id":"second"}]}""");
        }));
        var tools = new MicrosoftTools(new MicrosoftApi(client, (_, _) => Task.FromResult("test-token")));

        var tasks = await tools.TodoTasksAsync("account@example.com", "list/id", CancellationToken.None);

        Assert.AreEqual(2, tasks.Count);
        Assert.AreEqual("first", (string?)tasks[0]["id"]);
        Assert.AreEqual("second", (string?)tasks[1]["id"]);
        Assert.IsTrue(urls[0].Contains("/list%2Fid/tasks"));
        Assert.AreEqual(2, urls.Count);
    }

    [TestMethod]
    public async Task InvalidResourceIdsAreRejectedBeforeAnyRequest()
    {
        using var client = new HttpClient(new Handler(_ => throw new AssertFailedException("Unexpected request.")));
        var tools = new MicrosoftTools(new MicrosoftApi(client, (_, _) => Task.FromResult("test-token")));

        await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
            tools.OutlookReadMailAsync("account@example.com", "..", CancellationToken.None));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
            tools.TodoTasksAsync("account@example.com", "", CancellationToken.None));
    }

    [TestMethod]
    public async Task GraphErrorsDoNotExposeRequestOrResponseDetails()
    {
        using var client = new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("sensitive server response"),
        }));
        var api = new MicrosoftApi(client, (_, _) => Task.FromResult("test-token"));

        HttpRequestException error = await Assert.ThrowsExactlyAsync<HttpRequestException>(() =>
            api.GetAsync("account@example.com", "https://graph.microsoft.com/v1.0/me/messages?secret=private", CancellationToken.None));

        Assert.AreEqual("Microsoft Graph request failed.", error.Message);
        Assert.IsNull(error.InnerException);
    }

    [TestMethod]
    public async Task InvalidGraphJsonDoesNotExposeResponseDetails()
    {
        using var client = new HttpClient(new Handler(_ => Ok("{\"private mail\":")));
        var api = new MicrosoftApi(client, (_, _) => Task.FromResult("test-token"));

        InvalidDataException error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            api.GetAsync("account@example.com", "https://graph.microsoft.com/v1.0/me/messages", CancellationToken.None));

        Assert.AreEqual("Microsoft Graph returned an invalid response.", error.Message);
        Assert.IsNull(error.InnerException);
    }

    [TestMethod]
    public async Task GraphTimeoutIsNotCallerCancellation()
    {
        using var client = new HttpClient(new Handler(_ => throw new OperationCanceledException("private details")));
        var api = new MicrosoftApi(client, (_, _) => Task.FromResult("test-token"));

        TimeoutException error = await Assert.ThrowsExactlyAsync<TimeoutException>(() =>
            api.GetAsync("account@example.com", "https://graph.microsoft.com/v1.0/me/messages", CancellationToken.None));

        Assert.AreEqual("Microsoft Graph request timed out.", error.Message);
    }

    [TestMethod]
    public async Task CancellationIsNotReportedAsTimeout()
    {
        using var client = new HttpClient(new Handler(_ => throw new AssertFailedException("Unexpected request.")));
        var api = new MicrosoftApi(client, (_, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult("test-token");
        });
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
            api.GetAsync("account@example.com", "https://graph.microsoft.com/v1.0/me/messages", cancellation.Token));
    }

    [TestMethod]
    public async Task TokenCacheLockSerializesAccessAndHonorsCancellation()
    {
        string directory = Path.Combine(AppContext.BaseDirectory, $"microsoft-lock-{Guid.NewGuid():N}");
        try
        {
            await using (ProtectedFileLock held = await MicrosoftAuth.AcquireAccountLockAsync(
                "account@example.com", directory, CancellationToken.None))
            {
                using var cancellation = new CancellationTokenSource();
                Task<ProtectedFileLock> waiting = MicrosoftAuth.AcquireAccountLockAsync(
                    "account@example.com", directory, cancellation.Token);
                Assert.IsFalse(waiting.IsCompleted);
                cancellation.Cancel();
                await Assert.ThrowsAsync<OperationCanceledException>(async () => await waiting);
            }

            await using ProtectedFileLock acquired = await MicrosoftAuth.AcquireAccountLockAsync(
                "account@example.com", directory, CancellationToken.None);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task MicrosoftAuthorizationWaitsForAccountTokenLockBeforeSaving()
    {
        var backend = new SecretStoreTests.MemoryProtectedStore();
        string root = Path.Combine(Path.GetTempPath(), $"microsoft-save-{Guid.NewGuid():N}");
        await using ProtectedFileLock held = await MicrosoftAuth.AcquireAccountLockAsync(
            "account@example.com", root, CancellationToken.None);
        try
        {
            Task saving = MicrosoftAuth.SaveAccountAsync(
                "account@example.com",
                "client-id",
                [1, 2, 3],
                CancellationToken.None,
                root,
                backend);

            Assert.IsFalse(saving.IsCompleted);
            held.Dispose();
            await saving;

            Assert.IsNotNull(new SecretStore(
                "microsoft",
                "account@example.com",
                root,
                backend).Read());
            CollectionAssert.AreEqual(
                new[] { "account@example.com" },
                new AccountStore("microsoft", root, backend).List().ToArray());
        }
        finally
        {
            held.Dispose();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static HttpResponseMessage Ok(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(response(request));
        }
    }
}
