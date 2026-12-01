# Masse Google MCP

Local, read-only access to Gmail and Google Calendar for any number of
explicitly authorized Google accounts.

## Install from a release

Download the archive matching both your operating system and CPU architecture.
Do not mix binaries from another RID. Extract the archive and install the
resulting plugin directory in a Copilot client that supports Agent Plugins.
The packaged server is self-contained; Node.js, PowerShell, and a system .NET
runtime are not required.
The source directory intentionally has no active `mcp.json`, because no
platform-neutral command can reference a missing RID binary. Packaging writes
the exact, relative `bin/PersonalMcp.Google[.exe]` command into each archive.

## Authorize an account

Run the packaged server once for each account:

```text
bin/PersonalMcp.Google auth /absolute/path/to/google-desktop-client.json
```

On Windows, use `bin\PersonalMcp.Google.exe`. The command opens the system
browser. The Google client file remains outside the repository. The verified
account identity and its protected token are stored in the operating system's
secret store. To add another account, repeat the command and select the other
identity during browser sign-in.

The app must have Gmail API and Google Calendar API enabled. It requests only
read-only scopes. Testing-mode and Workspace policy/verification warnings are
provider-controlled and may require administrator action.

## Use

Call `google_list_accounts`, then pass one returned identity to every Gmail or
Google Calendar read call. The list returns identities only, never token
material. Copilot can combine results from this plugin and the Microsoft plugin;
the server itself does not copy or synchronize events.

See the repository README for protected-storage behavior, legacy migration, and
revocation. The source marketplace is for development; RID release archives are
the canonical install artifacts.
