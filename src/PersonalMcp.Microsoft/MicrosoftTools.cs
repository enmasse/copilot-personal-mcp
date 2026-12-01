using System.ComponentModel;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using PersonalMcp.Core;

namespace PersonalMcp.Microsoft;

[McpServerToolType]
internal sealed class MicrosoftTools(MicrosoftApi api)
{
    [McpServerTool, Description("List authorized Microsoft account identities. No token material is returned.")]
    public async Task<IReadOnlyList<string>> MicrosoftListAccountsAsync(CancellationToken cancellationToken) =>
        await MicrosoftAuth.ListAccountsAsync(cancellationToken);

    [McpServerTool, Description("List up to 50 recent Outlook messages. Use outlook_read_mail to read a message.")]
    public async Task<JsonObject> OutlookListMailAsync(string account, int skip, CancellationToken cancellationToken) =>
        await api.GetAsync(account, $"https://graph.microsoft.com/v1.0/me/messages?$top=50&$skip={NonNegative(skip)}&$select=id,subject,from,receivedDateTime,bodyPreview,isRead",
            cancellationToken);

    [McpServerTool, Description("Search Outlook mail using Microsoft Graph message search syntax.")]
    public async Task<JsonObject> OutlookSearchMailAsync(string account, string query, CancellationToken cancellationToken) =>
        await api.GetAsync(account, $"https://graph.microsoft.com/v1.0/me/messages?$top=50&$search={Uri.EscapeDataString($"\"{query}\"")}", cancellationToken);

    [McpServerTool, Description("Read an Outlook message by ID.")]
    public async Task<JsonObject> OutlookReadMailAsync(string account, string messageId, CancellationToken cancellationToken) =>
        await api.GetAsync(account, $"https://graph.microsoft.com/v1.0/me/messages/{MicrosoftApi.EscapeId(messageId)}", cancellationToken);

    [McpServerTool, Description("List Microsoft To Do task lists.")]
    public async Task<List<JsonObject>> TodoListsAsync(string account, CancellationToken cancellationToken)
    {
        List<JsonObject> lists = [];
        await foreach (JsonObject item in api.PagesAsync(account, "https://graph.microsoft.com/v1.0/me/todo/lists", cancellationToken))
        {
            lists.Add(item);
        }

        return lists;
    }

    [McpServerTool, Description("List tasks in a Microsoft To Do list.")]
    public async Task<List<JsonObject>> TodoTasksAsync(string account, string listId, CancellationToken cancellationToken)
    {
        List<JsonObject> tasks = [];
        await foreach (JsonObject item in api.PagesAsync(account, $"https://graph.microsoft.com/v1.0/me/todo/lists/{MicrosoftApi.EscapeId(listId)}/tasks", cancellationToken))
        {
            tasks.Add(item);
        }

        return tasks;
    }

    [McpServerTool, Description("Read busy Outlook calendar events, expanding recurring events. Times must include UTC offsets.")]
    public async Task<List<CalendarEvent>> OutlookCalendarEventsAsync(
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

    private static int NonNegative(int value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        return value;
    }

}
