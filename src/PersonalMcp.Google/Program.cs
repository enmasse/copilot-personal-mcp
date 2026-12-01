using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PersonalMcp.Core;
using PersonalMcp.Google;

if (args is ["version"])
{
    Console.WriteLine(typeof(GoogleTools).Assembly.GetName().Version);
    return;
}

if (args.Length is 1 or 2 && args[0] == "auth")
{
    string account = await GoogleAuth.AuthorizeAsync(args.ElementAtOrDefault(1), CancellationToken.None);
    Console.Error.WriteLine($"Google authorization completed for {account}.");
    return;
}

if (args.Length == 4 && args[0] == "events")
{
    DateTimeOffset start = Calendar.ParseInstant(args[2]);
    DateTimeOffset end = Calendar.ParseInstant(args[3]);
    if (start >= end)
    {
        throw new ArgumentException("The end must be after the start.");
    }

    var events = await new GoogleApi().EventsAsync(args[1], start, end, CancellationToken.None);
    Console.WriteLine(JsonSerializer.Serialize(events));
    return;
}

if (args.Length != 0)
{
    throw new ArgumentException("Use no arguments, version, auth [client-file], or events <account> <start> <end>.");
}

HostApplicationBuilder builder = Host.CreateApplicationBuilder();
builder.Logging.ClearProviders();
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Services.AddSingleton<GoogleApi>();
builder.Services.AddSingleton<GoogleMail>();
builder.Services.AddMcpServer().WithStdioServerTransport().WithTools<GoogleTools>();
await builder.Build().RunAsync();
