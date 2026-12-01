using System.Diagnostics;
using System.Runtime.Versioning;

namespace PersonalMcp.Core;

[SupportedOSPlatform("linux")]
public sealed class LinuxSecretServiceStore : IProtectedSecretStore
{
    public bool Exists(string provider, string key) =>
        Read(provider, key) is not null;

    public byte[]? Read(string provider, string key)
    {
        ProcessResult result = Run("lookup", provider, key);
        if (result.ExitCode == 1)
        {
            return null;
        }

        EnsureSuccess(result, "read");
        try
        {
            return Convert.FromBase64String(result.Output.TrimEnd());
        }
        catch (FormatException exception)
        {
            throw new InvalidDataException("Linux secret service returned invalid protected data.", exception);
        }
    }

    public void Write(string provider, string key, byte[] data)
    {
        ProcessResult result = Run("store", provider, key, Convert.ToBase64String(data));
        EnsureSuccess(result, "write");
    }

    public void Delete(string provider, string key)
    {
        ProcessResult result = Run("clear", provider, key);
        EnsureSuccess(result, "delete");
    }

    private static ProcessResult Run(string operation, string provider, string key, string? input = null)
    {
        string command = operation switch
        {
            "store" => "store",
            "lookup" => "lookup",
            "clear" => "clear",
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };
        var start = new ProcessStartInfo("secret-tool")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(command);
        if (command == "store")
        {
            start.ArgumentList.Add("--label=PersonalMcp protected secret");
        }

        start.ArgumentList.Add("application");
        start.ArgumentList.Add("PersonalMcp");
        start.ArgumentList.Add("provider");
        start.ArgumentList.Add(AccountIdentity.RequireProvider(provider));
        start.ArgumentList.Add("key");
        start.ArgumentList.Add(key);
        using Process process = Process.Start(start)
            ?? throw new InvalidOperationException("Unable to start secret-tool. Install libsecret tools to use protected storage.");
        if (input is not null)
        {
            process.StandardInput.Write(input);
        }

        process.StandardInput.Close();
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return new ProcessResult(process.ExitCode, output, error);
    }

    private static void EnsureSuccess(ProcessResult result, string operation)
    {
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"Linux secret service {operation} failed. Ensure secret-tool and a Secret Service keyring are available.");
        }
    }

    private sealed record ProcessResult(int ExitCode, string Output, string Error);
}
