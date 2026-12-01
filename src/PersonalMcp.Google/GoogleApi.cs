using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using PersonalMcp.Core;

namespace PersonalMcp.Google;

internal sealed class GoogleApi
{
    private readonly HttpClient http;
    private readonly Func<string, CancellationToken, Task<string>> getToken;

    public GoogleApi()
        : this(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(60) },
            GoogleAuth.GetAccessTokenAsync)
    {
    }

    internal GoogleApi(HttpClient http, Func<string, CancellationToken, Task<string>> getToken)
    {
        this.http = http;
        this.getToken = getToken;
    }

    public async Task<JsonObject> GetAsync(string account, string url, CancellationToken cancellationToken)
    {
        account = AccountIdentity.RequireAccount(account);

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo)
            || uri.Host is not ("www.googleapis.com" or "gmail.googleapis.com"))
        {
            throw new InvalidDataException("Invalid Google API URL.");
        }

        string token = await getToken(account, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken))?.AsObject()
            ?? throw new InvalidDataException("Google returned an invalid response.");
    }

    public async Task<List<CalendarEvent>> EventsAsync(
        string account,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken)
    {
        if (start >= end)
        {
            throw new ArgumentException("The end must be after the start.");
        }

        DateTimeOffset queryStart = RoundDownToSecond(start);
        DateTimeOffset queryEnd = RoundDownToSecond(end);
        if (queryEnd < end)
        {
            queryEnd = queryEnd.AddSeconds(1);
        }

        List<CalendarEvent> result = [];
        await foreach (JsonObject calendar in PagesAsync(account, "https://www.googleapis.com/calendar/v3/users/me/calendarList", cancellationToken))
        {
            string id = Required(calendar, "id");
            string calendarId = EscapePathSegment(id);
            string zone = Required(calendar, "timeZone");
            string url = $"https://www.googleapis.com/calendar/v3/calendars/{calendarId}/events"
                + $"?singleEvents=true&showDeleted=false&timeMin={Uri.EscapeDataString(queryStart.ToString("O"))}"
                + $"&timeMax={Uri.EscapeDataString(queryEnd.ToString("O"))}";
            await foreach (JsonObject item in PagesAsync(account, url, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if ((string?)item["status"] == "cancelled" || (string?)item["transparency"] == "transparent")
                {
                    continue;
                }

                JsonArray? attendees = item["attendees"] as JsonArray;
                if (attendees?.Any(a => (bool?)a?["self"] == true && (string?)a?["responseStatus"] == "declined") == true)
                {
                    continue;
                }

                DateTimeOffset eventStart = EventTime(item["start"]?.AsObject(), zone);
                DateTimeOffset eventEnd = EventTime(item["end"]?.AsObject(), zone);
                if (eventStart >= eventEnd)
                {
                    throw new InvalidDataException("Google event has an invalid interval.");
                }

                if (eventEnd <= start || eventStart >= end)
                {
                    continue;
                }

                result.Add(new CalendarEvent
                {
                    Id = Required(item, "id"),
                    Source = $"google:{account}:{id}",
                    Uid = (string?)item["iCalUID"],
                    Subject = (string?)item["summary"],
                    Start = eventStart,
                    End = eventEnd,
                });
            }
        }

        return result;
    }

    public async IAsyncEnumerable<JsonObject> PagesAsync(
        string account,
        string url,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string? page = null;
        for (int count = 0; count < 1000; count++)
        {
            string next = page is null ? url : $"{url}{(url.Contains('?') ? '&' : '?')}pageToken={Uri.EscapeDataString(page)}";
            JsonObject response = await GetAsync(account, next, cancellationToken);
            foreach (JsonNode? item in response["items"]?.AsArray() ?? [])
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return item?.AsObject() ?? throw new InvalidDataException("Invalid Google list item.");
            }

            page = (string?)response["nextPageToken"];
            if (string.IsNullOrEmpty(page))
            {
                yield break;
            }
        }

        throw new InvalidOperationException("Google pagination limit exceeded; result is incomplete.");
    }

    private static string Required(JsonObject item, string key) =>
        (string?)item[key] is { Length: > 0 } value ? value
            : throw new InvalidDataException($"Google response is missing {key}.");

    internal static string EscapePathSegment(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value is "." or "..")
        {
            throw new ArgumentException("Invalid Google resource identifier.", nameof(value));
        }

        return Uri.EscapeDataString(value);
    }

    private static DateTimeOffset RoundDownToSecond(DateTimeOffset value) =>
        value.AddTicks(-(value.Ticks % TimeSpan.TicksPerSecond));

    private static DateTimeOffset EventTime(JsonObject? value, string calendarZone)
    {
        if (value is null)
        {
            throw new InvalidDataException("Google event is missing its time.");
        }

        if ((string?)value["dateTime"] is string instant)
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(instant, @"(Z|[+-]\d{2}:\d{2})$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {
                return PersonalMcp.Core.Calendar.ParseInstant(instant);
            }

            string eventZone = (string?)value["timeZone"] ?? calendarZone;
            return PersonalMcp.Core.Calendar.LocalTimeToUtc(
                DateTime.Parse(instant, CultureInfo.InvariantCulture), eventZone);
        }

        string date = Required(value, "date");
        DateTime local = DateTime.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        return PersonalMcp.Core.Calendar.LocalTimeToUtc(local, calendarZone);
    }
}
