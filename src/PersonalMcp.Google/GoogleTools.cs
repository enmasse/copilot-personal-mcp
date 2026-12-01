using System.ComponentModel;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using PersonalMcp.Core;

namespace PersonalMcp.Google;

[McpServerToolType]
internal sealed class GoogleTools(GoogleApi api, GoogleMail mail)
{
    [McpServerTool, Description("List authorized Google account identities. No token material is returned.")]
    public async Task<IReadOnlyList<string>> GoogleListAccountsAsync(CancellationToken cancellationToken) =>
        await GoogleAuth.ListAccountsAsync(cancellationToken);

    [McpServerTool, Description("Search Gmail in one authorized Google account. Returns message IDs; use google_read_mail to read a message.")]
    public async Task<JsonObject> GoogleSearchMailAsync(
        [Description("Authorized Google account identity from google_list_accounts")] string account,
        [Description("Gmail search syntax")] string query,
        CancellationToken cancellationToken,
        [Description("Optional nextPageToken from an earlier result")] string? pageToken = null) =>
        await api.GetAsync(account,
            $"https://gmail.googleapis.com/gmail/v1/users/me/messages?maxResults=50&q={Uri.EscapeDataString(query)}"
                + (string.IsNullOrEmpty(pageToken) ? "" : $"&pageToken={Uri.EscapeDataString(pageToken)}"),
            cancellationToken);

    [McpServerTool, Description("Read a Gmail message by ID in one authorized Google account.")]
    public async Task<JsonObject> GoogleReadMailAsync(string account, string messageId, CancellationToken cancellationToken) =>
        await mail.ReadAsync(account, messageId, cancellationToken);

    [McpServerTool, Description("Read busy events from all accessible calendars in one authorized Google account, expanding recurring events. Times must include UTC offsets.")]
    public async Task<List<CalendarEvent>> GoogleCalendarEventsAsync(
        string account,
        string start,
        string end,
        CancellationToken cancellationToken)
    {
        DateTimeOffset from = Calendar.ParseInstant(start);
        DateTimeOffset to = Calendar.ParseInstant(end);
        if (from >= to)
        {
            throw new ArgumentException("The end must be after the start.");
        }

        return await api.EventsAsync(account, from, to, cancellationToken);
    }
}
