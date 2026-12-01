using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PersonalMcp.Microsoft;

if (args is ["version"])
{
    Console.WriteLine(typeof(MicrosoftTools).Assembly.GetName().Version);
    return;
}

if (args.Length is 1 or 2 && args[0] == "auth")
{
    string account = await MicrosoftAuth.AuthorizeAsync(args.ElementAtOrDefault(1), CancellationToken.None);
    Console.Error.WriteLine($"Microsoft authorization completed for {account}.");
    return;
}

if (args.Length != 0)
{
    throw new ArgumentException("Use no arguments, version, or auth [client-id].");
}

HostApplicationBuilder builder = Host.CreateApplicationBuilder();
builder.Logging.ClearProviders();
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Services.AddSingleton<MicrosoftApi>();
builder.Services.AddMcpServer().WithStdioServerTransport().WithTools<MicrosoftTools>();
await builder.Build().RunAsync();
