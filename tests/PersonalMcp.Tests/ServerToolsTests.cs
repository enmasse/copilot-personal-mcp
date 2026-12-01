using System.Diagnostics;
using System.Text.Json;

namespace PersonalMcp.Tests;

[TestClass]
public sealed class ServerToolsTests
{
    [TestMethod]
    public async Task ServersExposeOnlyReadTools()
    {
        string[] google = await ListToolsAsync("PersonalMcp.Google");
        string[] microsoft = await ListToolsAsync("PersonalMcp.Microsoft");

        CollectionAssert.AreEquivalent(
            new[] { "google_list_accounts", "google_search_mail", "google_read_mail", "google_calendar_events" }, google);
        CollectionAssert.AreEquivalent(
            new[] { "microsoft_list_accounts", "outlook_list_mail", "outlook_search_mail", "outlook_read_mail", "outlook_calendar_events", "todo_lists", "todo_tasks" }, microsoft);
    }

    private static async Task<string[]> ListToolsAsync(string project)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PersonalMcp.sln")))
        {
            directory = directory.Parent;
        }

        Assert.IsNotNull(directory);
        string configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent?.Name
            ?? throw new InvalidOperationException("Missing build configuration.");
        string dll = Path.Combine(directory.FullName, "src", project, "bin", configuration, "net10.0", $"{project}.dll");
        var info = new ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        info.ArgumentList.Add(dll);
        using Process process = Process.Start(info) ?? throw new InvalidOperationException("Could not start server.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""");
            string init = await process.StandardOutput.ReadLineAsync(timeout.Token)
                ?? throw new InvalidOperationException("Server closed before initialization.");
            using JsonDocument initResponse = JsonDocument.Parse(init);
            Assert.IsTrue(initResponse.RootElement.TryGetProperty("result", out _), init);
            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""");
            string tools = await process.StandardOutput.ReadLineAsync(timeout.Token)
                ?? throw new InvalidOperationException("Server closed before listing tools.");
            using JsonDocument result = JsonDocument.Parse(tools);
            string[] names = result.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray()
                .Select(tool => tool.GetProperty("name").GetString() ?? throw new InvalidDataException("Tool has no name."))
                .ToArray();
            foreach (JsonElement tool in result.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray())
            {
                string name = tool.GetProperty("name").GetString()
                    ?? throw new InvalidDataException("Tool has no name.");
                if (name.EndsWith("list_accounts", StringComparison.Ordinal))
                {
                    continue;
                }

                string[] required = tool.GetProperty("inputSchema").GetProperty("required")
                    .EnumerateArray()
                    .Select(item => item.GetString() ?? throw new InvalidDataException("Required argument has no name."))
                    .ToArray();
                Assert.Contains("account", required, $"{name} must require an account.");
            }
            string writeTool = project == "PersonalMcp.Google" ? "google_send_mail" : "outlook_send_mail";
            string writeRequest = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 3,
                method = "tools/call",
                @params = new { name = writeTool, arguments = new { } },
            });
            await process.StandardInput.WriteLineAsync(writeRequest);
            string rejected = await process.StandardOutput.ReadLineAsync(timeout.Token)
                ?? throw new InvalidOperationException("Server closed before rejecting the write.");
            using JsonDocument writeResponse = JsonDocument.Parse(rejected);
            Assert.IsTrue(writeResponse.RootElement.TryGetProperty("error", out _)
                || (writeResponse.RootElement.TryGetProperty("result", out JsonElement payload)
                    && payload.TryGetProperty("isError", out JsonElement isError) && isError.GetBoolean()), rejected);
            if (project == "PersonalMcp.Microsoft")
            {
                await process.StandardInput.WriteLineAsync(
                    """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"outlook_calendar_events","arguments":{"account":"account@example.com","start":"2026-03-01T10:00:00Z","end":"2026-03-01T09:00:00Z"}}}""");
                string failed = await process.StandardOutput.ReadLineAsync(timeout.Token)
                    ?? throw new InvalidOperationException("Server closed before rejecting the incomplete query.");
                using JsonDocument failureResponse = JsonDocument.Parse(failed);
                Assert.IsTrue(failureResponse.RootElement.TryGetProperty("error", out _)
                    || (failureResponse.RootElement.TryGetProperty("result", out JsonElement failure)
                        && failure.TryGetProperty("isError", out JsonElement failedFlag) && failedFlag.GetBoolean()), failed);
            }

            return names;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
    }
}
