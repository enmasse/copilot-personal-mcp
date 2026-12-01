using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using PersonalMcp.Core;

namespace PersonalMcp.Microsoft;

internal sealed class MicrosoftApi
{
    private readonly HttpClient http;
    private readonly Func<string, CancellationToken, Task<string>> getToken;

    public MicrosoftApi()
        : this(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(60) },
            MicrosoftAuth.GetTokenAsync)
    {
    }

    internal MicrosoftApi(HttpClient http, Func<string, CancellationToken, Task<string>> getToken)
    {
        this.http = http;
        this.getToken = getToken;
    }

    public async Task<JsonObject> GetAsync(string account, string url, CancellationToken cancellationToken)
    {
        account = AccountIdentity.RequireAccount(account);
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            || uri.Scheme != Uri.UriSchemeHttps || uri.Host != "graph.microsoft.com" || uri.Port != 443
            || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
        {
            throw new InvalidDataException("Invalid Microsoft Graph URL.");
        }

        string token = await getToken(account, cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("Prefer", "outlook.timezone=\"UTC\"");
        try
        {
            using HttpResponseMessage response = await http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"Microsoft Graph request failed with HTTP {(int)response.StatusCode}.");
            }

            JsonNode? result = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return result as JsonObject ?? throw new InvalidDataException("Microsoft Graph returned an invalid response.");
        }
        catch (JsonException)
        {
            throw new InvalidDataException("Microsoft Graph returned an invalid response.");
        }
        catch (HttpRequestException)
        {
            throw new HttpRequestException("Microsoft Graph request failed.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Microsoft Graph request timed out.");
        }
    }

    public async IAsyncEnumerable<JsonObject> PagesAsync(
        string account,
        string url,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string? next = url;
        for (int count = 0; next is not null && count < 1000; count++)
        {
            JsonObject response = await GetAsync(account, next, cancellationToken);
            JsonArray values = response["value"]?.AsArray()
                ?? throw new InvalidDataException("Microsoft Graph list response is missing its value array.");
            foreach (JsonNode? item in values)
            {
                yield return item?.AsObject() ?? throw new InvalidDataException("Invalid Microsoft Graph list item.");
            }

            next = (string?)response["@odata.nextLink"];
        }

        if (next is not null)
        {
            throw new InvalidOperationException("Microsoft pagination limit exceeded; result is incomplete.");
        }
    }

    public async Task<List<CalendarEvent>> EventsAsync(
        string account,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken)
    {
        List<CalendarEvent> result = [];
        await foreach (JsonObject calendar in PagesAsync(account, "https://graph.microsoft.com/v1.0/me/calendars", cancellationToken))
        {
            string id = Required(calendar, "id");
            string url = $"https://graph.microsoft.com/v1.0/me/calendars/{EscapeId(id)}/calendarView"
                + $"?startDateTime={Uri.EscapeDataString(start.ToString("O"))}&endDateTime={Uri.EscapeDataString(end.ToString("O"))}";
            await foreach (JsonObject item in PagesAsync(account, url, cancellationToken))
            {
                if ((bool?)item["isCancelled"] == true || (string?)item["showAs"] == "free"
                    || (string?)item["responseStatus"]?["response"] == "declined")
                {
                    continue;
                }

                result.Add(new CalendarEvent
                {
                    Id = Required(item, "id"),
                    Source = $"microsoft:{account}:{id}",
                    Uid = (string?)item["iCalUId"],
                    Subject = (string?)item["subject"],
                    Start = EventTime(item["start"]?.AsObject()),
                    End = EventTime(item["end"]?.AsObject()),
                });
            }
        }

        return result;
    }

    private static string Required(JsonObject item, string key) =>
        (string?)item[key] ?? throw new InvalidDataException($"Microsoft Graph response is missing {key}.");

    internal static string EscapeId(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value is "." or "..")
        {
            throw new ArgumentException("An ID must identify a resource.", nameof(value));
        }

        return Uri.EscapeDataString(value);
    }

    private static DateTimeOffset EventTime(JsonObject? value)
    {
        if (value is null || (string?)value["timeZone"] != "UTC")
        {
            throw new InvalidDataException("Expected Microsoft Graph event time in UTC.");
        }

        string dateTime = Required(value, "dateTime");
        if (!DateTimeOffset.TryParse(dateTime, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset instant))
        {
            throw new InvalidDataException("Microsoft Graph returned an invalid event time.");
        }

        return instant;
    }
}
