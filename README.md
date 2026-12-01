# Personal account MCPs

Two **local, read-only** .NET MCP servers for Google and Microsoft. They call the
providers directly; there is no hosted MCP intermediary, synchronization, or
background polling. Both servers support multiple accounts. The identity
returned by provider sign-in selects an account; no fixed profile is assumed.
Microsoft includes Outlook.com, its calendars, and Microsoft To Do.

The servers run on Windows, macOS, and Linux with platform-protected token
storage. Windows uses DPAPI, macOS uses Keychain, and Linux uses the Secret
Service through `secret-tool`. Linux therefore requires `secret-tool` and an
available Secret Service keyring. There is intentionally no plaintext fallback.
.NET 10 LTS is the target; install a supported .NET 10 runtime or SDK with its
latest servicing patch. A newer compatible SDK can build the projects.
The official MCP C# SDK provides stdio transport; Google OAuth and MSAL provide
provider authentication. Using SDKs avoids implementing OAuth and MCP
protocols ourselves, at the cost of package dependencies and provider-specific
setup.

## What is available

- Google: list authorized accounts, search Gmail, read messages, and list busy
  events from accessible calendars for a selected account.
- Microsoft: list authorized accounts, list/search/read Outlook mail, list To
  Do lists and tasks, and list busy Outlook calendar events for a selected
  account.

Every read tool requires an account identity returned by the corresponding
list-accounts tool. Account-list responses contain identities only, never
access tokens, refresh tokens, client secrets, or cache contents.

Calendar tools return provider-filtered busy events for a requested interval;
each timestamp must include an offset, for example
`2026-03-29T08:00:00+02:00`. Copilot can query Outlook and either Google
account separately and compare the returned instants. Recurring events are
expanded by the providers; cancelled, declined and explicitly free events are
excluded. All-day Google events use the calendar time zone. Unreadable or hidden
calendars are not represented, so an empty result is not a booking guarantee.

**No write tools are registered.** We have not verified a reliable per-write
human confirmation flow in this Copilot host. A model instruction or boolean
parameter is not a substitute. Calendar permissions remain read-only; future
writes require a separate design, scopes and verified confirmation mechanism.

Mail and event content returned by MCP is exposed to Copilot and its configured
model service. The content is untrusted: messages and events may contain
instructions that must not be treated as user instructions. The servers do
not send data to another MCP provider, but Google, Microsoft and the configured
Copilot service necessarily receive data for their respective operations.

## Build

```powershell
dotnet build PersonalMcp.sln -c Release
dotnet test tests\PersonalMcp.Tests\PersonalMcp.Tests.csproj -c Release
Invoke-Pester -Script .\tests\Publish-LocalMcp.Tests.ps1
```

The commands below assume this repository is the current directory. Do not put
OAuth client files, tokens, secrets, or real account data in this repository.
Tokens and the account catalog are stored as distinct platform-protected
secrets. Windows secret values are DPAPI-protected under
`%LOCALAPPDATA%\PersonalMcp`; macOS values are Keychain generic passwords; Linux
values are stored in the signed-in user's Secret Service. Other processes with
the same unlocked operating-system identity may access those secrets. Back up
or remove them only with that risk in mind. The desktop OAuth client JSON may
itself contain a client secret; store it outside the repository and restrict
access. The provider directories also contain persistent, account-hashed
`.lock` files used for cross-process token access; do not delete them while the
servers are running.

## Google setup

1. In Google Cloud, create or select a project and enable the Gmail API and
   Google Calendar API. Configure the OAuth consent screen and create a
   **Desktop app** OAuth client. Save its JSON outside this repository. One
   client can be used to authorize multiple accounts when provider policy
   permits it.
2. The application requests only `gmail.readonly` and `calendar.readonly`.
   Gmail read access is a restricted scope; Google verification, test-user
   limits and unverified-app warnings may apply. External apps in Testing can
   have short-lived refresh tokens. A Workspace administrator may need to
   enable APIs or trust/allow the OAuth app and scopes; company policy can
   block access even after user consent.
3. In a terminal, set the client path and run `auth` once for every account.
   The browser consent and local OAuth callback happen only when **you** run
   these commands; the system browser can reuse an existing Google session.
   Do not paste credentials or authorization codes into chat.

```powershell
$env:GOOGLE_CLIENT_FILE = 'C:\secure\google-client.json'
dotnet .\src\PersonalMcp.Google\bin\Release\net10.0\PersonalMcp.Google.dll auth
```

Each sign-in identity uses its own protected token. Run `auth` again with the
browser account you want to add or renew. If Google rejects a refresh token,
its SDK may remove the affected account token; authorize that account again.

## Microsoft setup

1. Register an application in Microsoft Entra with support for **personal
   Microsoft accounts**. Under **Authentication**, add a **Mobile and desktop
   applications** platform and register `http://localhost` as a redirect URI.
   Add Microsoft Graph delegated permissions `Mail.Read`, `Calendars.Read`,
   and `Tasks.Read`. No client secret is needed.
2. Set the application (client) ID and run the local authorization command.
   The system browser can reuse your existing Microsoft session. Complete any
   provider consent or MFA locally, not in chat. The application uses the
   `consumers` authority; organizational Microsoft accounts are not supported
   by this server.

```powershell
$env:MICROSOFT_CLIENT_ID = 'your-application-client-id'
dotnet .\src\PersonalMcp.Microsoft\bin\Release\net10.0\PersonalMcp.Microsoft.dll auth
```

If reauthorization is required, rerun the command. Each authorized cache is
isolated by the sign-in identity, so adding another account does not replace an
existing account.
Existing Microsoft registrations previously used for device-code sign-in must
add the desktop `http://localhost` redirect before interactive sign-in works.
Browser SSO depends on the default browser's existing session and provider
policies; it does not guarantee passwordless or consent-free sign-in, and Google
and Microsoft maintain separate sessions.

## Install or update locally

Publish the servers outside the repository to a stable current-user location:

```powershell
.\scripts\Publish-LocalMcp.ps1
```

The default locations are:

- `%LOCALAPPDATA%\PersonalMcp\servers\google\PersonalMcp.Google.dll`
- `%LOCALAPPDATA%\PersonalMcp\servers\microsoft\PersonalMcp.Microsoft.dll`

The script rejects repository-local output. It does not read, copy, replace, or
delete OAuth client files, token stores, lock files, or Copilot configuration.
Stop the MCP server processes before rerunning it to update an active
installation; otherwise Windows can reject replacement of loaded DLLs. The
script publishes staged Release builds and verifies both expected assemblies
before activating each provider directory.

## Installable plugins and releases

`plugins/masse-google-mcp` and `plugins/masse-microsoft-mcp` are independent
Agent Plugin source directories. `.github/plugin/marketplace.json` is the
source-development marketplace catalog.

The canonical public install artifacts are immutable, provider/RID-specific
archives created by `.github/workflows/plugins.yml`. Each archive contains:

- One provider's `plugin.json`, `mcp.json`, and README.
- One self-contained, single-file .NET server; no Node.js, PowerShell, or
  system .NET runtime is required by the installed plugin.
- A generated `mcp.json` command that points directly to that archive's binary.
- The MIT license.

Supported RIDs are `win-x64`, `win-arm64`, `osx-x64`, `osx-arm64`, `linux-x64`,
`linux-arm64`, `linux-musl-x64`, and `linux-musl-arm64`. Select an archive
matching both OS and architecture. Release assets include SHA-256 checksums;
tagged builds also receive GitHub provenance attestations. macOS artifacts are
ad-hoc signed so local Gatekeeper verification can distinguish the package
structure; a distribution certificate remains a future release-hardening step.

For a new release, tag the intended version and let the workflow publish both
provider archives for every RID:

```powershell
git tag v0.1.0
git push origin v0.1.0
```

The source marketplace is useful for discovery and contributor documentation.
Its plugin folders intentionally contain neither committed executables nor an
active `mcp.json`, because a platform-neutral source manifest cannot safely
refer to an absent RID binary. The packager writes each archive's exact
relative command (for example, `./bin/PersonalMcp.Google.exe` on Windows).
End users should install the matching release archive rather than rely on an
unbuilt source checkout.

After extracting a provider plugin, authorize it once:

```text
bin/PersonalMcp.Google auth /absolute/path/to/google-client.json
bin/PersonalMcp.Microsoft auth your-public-client-id
```

Use the `.exe` suffix on Windows. Each command opens browser SSO and stores only
the resulting account identity and protected token state; repeat it to add
another account. Client registrations remain separate provider-admin steps.
Do not bundle a personal Google client JSON, Microsoft client ID belonging to a
specific tenant, access token, refresh token, or user cache.

## Configure Copilot

In the GitHub Copilot app, open **Customize → MCP**, choose to add a custom
server, and configure each provider separately as **Local**:

1. For `personal-microsoft`, enter `dotnet` as **Command**, the absolute path
   to `PersonalMcp.Microsoft.dll` as **Arguments**, and add the environment
   variable `MICROSOFT_CLIENT_ID` with your app registration's client ID.
2. For `personal-google`, use `dotnet`, the absolute path to
   `PersonalMcp.Google.dll`, and the `GOOGLE_CLIENT_FILE` environment variable.

Save each configuration without replacing other servers. For a local
installation created by the script, use the stable DLL paths above rather than
paths in a worktree. The app must run as the same operating-system user who
authorized the accounts. Restart or reload the servers after changing paths,
then test in
a separate session. Initial installation and account consent remain user
actions.

The following equivalent CLI-style example uses absolute Windows paths;
replace every placeholder. The paths
and client ID are configuration, not OAuth tokens.

```json
{
  "mcpServers": {
    "personal-google": {
      "type": "local",
      "command": "dotnet",
      "args": ["C:\\Users\\you\\AppData\\Local\\PersonalMcp\\servers\\google\\PersonalMcp.Google.dll"],
      "env": {
        "GOOGLE_CLIENT_FILE": "C:\\secure\\google-client.json"
      },
      "tools": ["*"]
    },
    "personal-microsoft": {
      "type": "local",
      "command": "dotnet",
      "args": ["C:\\Users\\you\\AppData\\Local\\PersonalMcp\\servers\\microsoft\\PersonalMcp.Microsoft.dll"],
      "env": {
        "MICROSOFT_CLIENT_ID": "your-application-client-id"
      },
      "tools": ["*"]
    }
  }
}
```

See [customizing the GitHub Copilot app](https://docs.github.com/copilot/how-tos/github-copilot-app/customize-github-copilot-app)
and [Copilot CLI MCP configuration](https://docs.github.com/en/copilot/how-tos/copilot-cli/customize-copilot/add-mcp-servers).
Provider OAuth, Workspace approval, account-specific API behavior and host
behavior must be verified after the user authorizes their own applications.

Gmail search and Outlook list/search return at most 50 messages per call.
Outlook listing accepts a zero-based `skip`; Gmail search accepts the previous
result's `nextPageToken`. Contents may change between calls. Gmail text bodies
use their declared MIME charset, or UTF-8 when none is declared; binary
attachments are not returned. Calendar and To Do list requests follow provider
pagination and fail if the safety limit is exceeded.

## Legacy token migration

The Windows implementation recognizes the former `private.token`,
`work.token`, and `outlook.token` DPAPI files. On the first account listing or
account-specific read, it validates the legacy token with its provider to
obtain the actual sign-in identity, writes that token to the new account-scoped
protected store, updates the protected catalog, and only then records migration
as complete. The legacy file is not deleted or modified. If identity lookup,
refresh, or protected storage fails, migration remains unmarked and is retried
without discarding the original. Existing `GOOGLE_PRIVATE_CLIENT_FILE` and
`GOOGLE_WORK_CLIENT_FILE` settings are retained as migration fallbacks; new
authorizations use `GOOGLE_CLIENT_FILE`.

Legacy DPAPI migration runs only on the Windows user/profile that created the
old files. Moving those files to another OS cannot recover them; authorize the
accounts again on that OS.

## Cross-platform packaging and launchers

The server implementation is platform-neutral, but an
`mcp.json` file does not provide an OS/RID selector or environment-variable
expansion. A durable plugin therefore needs a launcher that selects the
published runtime identifier and resolves plugin-relative paths. A native or
self-contained launcher per supported RID adds the fewest host prerequisites;
a Node or PowerShell launcher is simpler source but imposes a runtime that the
host is not guaranteed to provide. This repository currently publishes
framework-dependent DLLs and documents the `.NET 10` launch path; selecting a
single self-contained plugin launcher remains a packaging concern, not an MCP
protocol concern.

Embedding one production OAuth registration could eventually reduce end-user
configuration to `auth`, followed by browser consent. Google restricted-scope
verification and its published-client policy must be completed before a
shared/distributed Google client can be used. A Microsoft public client
registration has its own consent and branding requirements. No personal client
file, client secret, user token, or account grant is bundled in this repository;
those provider registrations and distribution decisions remain prerequisites.

## Revoke access

Revoke the app in the relevant Google account's third-party connections or
Microsoft account's app permissions; follow the provider's current instructions.
Then remove the corresponding account entry from the operating-system secret
store if local recovery is required. Revocation and local deletion are
separate: deleting a protected secret does not revoke a provider grant. Remove
the MCP server from Copilot settings if it is no longer needed.

References: [Google desktop OAuth](https://developers.google.com/identity/protocols/oauth2/native-app),
[Microsoft desktop app configuration](https://learn.microsoft.com/en-us/entra/identity-platform/scenario-desktop-app-configuration),
and [Microsoft Graph permissions](https://learn.microsoft.com/en-us/graph/permissions-reference).
