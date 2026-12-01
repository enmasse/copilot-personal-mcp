using System.Net;
using System.Net.Http.Headers;
using System.Text;
using PersonalMcp.Core;
using PersonalMcp.Google;
using PersonalMcp.Microsoft;

namespace PersonalMcp.Tests;

[TestClass]
public sealed class ProviderApiTests
{
    [TestMethod]
    public async Task GoogleUsesRequestedAccountForEveryPageAndConvertsAllDayEvents()
    {
        List<string?> tokens = [];
        using var client = new HttpClient(new FakeHandler(request =>
        {
            tokens.Add(request.Headers.Authorization?.Parameter);
            string url = request.RequestUri?.ToString() ?? throw new InvalidOperationException();
            if (url.Contains("calendarList"))
            {
                return """{"items":[{"id":"calendar-id","timeZone":"Europe/Stockholm"}]}""";
            }

            return """{"items":[{"id":"day","iCalUID":"uid","start":{"date":"2026-03-29"},"end":{"date":"2026-03-30"}}]}""";
        }));
        var api = new GoogleApi(client, (account, _) => Task.FromResult($"{account}-test-token"));

        List<CalendarEvent> result = await api.EventsAsync(
            "work@example.com", Calendar.ParseInstant("2026-03-28T00:00:00Z"),
            Calendar.ParseInstant("2026-03-31T00:00:00Z"), CancellationToken.None);

        Assert.AreEqual(2, tokens.Count);
        Assert.IsTrue(tokens.All(token => token == "work@example.com-test-token"));
        Assert.AreEqual("google:work@example.com:calendar-id", result.Single().Source);
        Assert.AreEqual(Calendar.ParseInstant("2026-03-28T23:00:00Z"), result[0].Start);
        Assert.AreEqual(Calendar.ParseInstant("2026-03-29T22:00:00Z"), result[0].End);
    }

    [TestMethod]
    public async Task MicrosoftRejectsExternalPaginationLinksBeforeSendingCredentials()
    {
        int requests = 0;
        using var client = new HttpClient(new FakeHandler(_ =>
        {
            requests++;
            return """{"value":[],"@odata.nextLink":"https://untrusted.invalid/next"}""";
        }));
        var api = new MicrosoftApi(client, (_, _) => Task.FromResult("test-token"));

        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in api.PagesAsync("account@example.com", "https://graph.microsoft.com/v1.0/me/calendars", CancellationToken.None))
            {
            }
        });
        Assert.AreEqual(1, requests);
    }

    [TestMethod]
    public async Task ProviderRequestsUseTheSelectedAccountToken()
    {
        List<string?> googleTokens = [];
        using var googleClient = new HttpClient(new FakeHandler(request =>
        {
            googleTokens.Add(request.Headers.Authorization?.Parameter);
            return """{}""";
        }));
        var google = new GoogleApi(googleClient, (account, _) => Task.FromResult($"google:{account}"));

        List<string?> microsoftTokens = [];
        using var microsoftClient = new HttpClient(new FakeHandler(request =>
        {
            microsoftTokens.Add(request.Headers.Authorization?.Parameter);
            return """{}""";
        }));
        var microsoft = new MicrosoftApi(
            microsoftClient,
            (account, _) => Task.FromResult($"microsoft:{account}"));

        await google.GetAsync("one@example.com", "https://gmail.googleapis.com/gmail/v1/users/me/profile", CancellationToken.None);
        await google.GetAsync("two@example.com", "https://gmail.googleapis.com/gmail/v1/users/me/profile", CancellationToken.None);
        await microsoft.GetAsync("one@outlook.com", "https://graph.microsoft.com/v1.0/me", CancellationToken.None);
        await microsoft.GetAsync("two@outlook.com", "https://graph.microsoft.com/v1.0/me", CancellationToken.None);

        CollectionAssert.AreEqual(
            new[] { "google:one@example.com", "google:two@example.com" },
            googleTokens.ToArray());
        CollectionAssert.AreEqual(
            new[] { "microsoft:one@outlook.com", "microsoft:two@outlook.com" },
            microsoftTokens.ToArray());
    }

    [TestMethod]
    public async Task GmailMessageReturnsDecodedTextWithoutAttachments()
    {
        using var client = new HttpClient(new FakeHandler(_ =>
            """{"id":"1","payload":{"mimeType":"multipart/alternative","headers":[],"parts":[{"mimeType":"text/plain","filename":"","body":{"data":"SGVsbG8gd29ybGQ"}},{"mimeType":"application/pdf","filename":"a.pdf","body":{"data":"cHJpdmF0ZQ"}}]}}"""));
        var api = new GoogleApi(client, (_, _) => Task.FromResult("test-token"));
        var mail = new GoogleMail(api);

        var result = await mail.ReadAsync("private", "1", CancellationToken.None);

        Assert.AreEqual("Hello world", (string?)result["bodies"]?[0]?["text"]);
        Assert.AreEqual(1, result["bodies"]?.AsArray().Count);
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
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
}
