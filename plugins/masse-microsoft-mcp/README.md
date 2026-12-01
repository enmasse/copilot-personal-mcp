# Masse Microsoft MCP

Local, read-only access to Outlook mail, calendars, and Microsoft To Do for any
number of explicitly authorized Microsoft personal accounts.

## Install from a release

Download the archive matching both your operating system and CPU architecture.
Do not mix binaries from another RID. Extract the archive and install the
resulting plugin directory in a Copilot client that supports Agent Plugins.
The packaged server is self-contained; Node.js, PowerShell, and a system .NET
runtime are not required.
The source directory intentionally has no active `mcp.json`, because no
platform-neutral command can reference a missing RID binary. Packaging writes
the exact, relative `bin/PersonalMcp.Microsoft[.exe]` command into each archive.

## Authorize an account

Run the packaged server once for each account:

```text
bin/PersonalMcp.Microsoft auth your-public-client-id
```

On Windows, use `bin\PersonalMcp.Microsoft.exe`. The client ID is a public app
registration identifier, not a secret. The command opens the system browser and
stores the authorized account's identity, client ID, and protected token cache.
To add another account, repeat the command and select the other identity during
browser sign-in.

The Entra registration must support personal Microsoft accounts, use a public
desktop-client redirect, and request only `Mail.Read`, `Calendars.Read`, and
`Tasks.Read`.

## Use

Call `microsoft_list_accounts`, then pass one returned identity to every
Outlook, calendar, or To Do read call. The list returns identities only, never
token material. Copilot can combine results from this plugin and the Google
plugin; the server itself does not synchronize events.

See the repository README for protected-storage behavior, legacy migration, and
revocation. The source marketplace is for development; RID release archives are
the canonical install artifacts.
