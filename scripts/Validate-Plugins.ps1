#Requires -Version 7.4

<#
.SYNOPSIS
Validates the plugin marketplace, manifests, versions, and package templates.

.DESCRIPTION
Checks manifest-to-marketplace consistency, required Agent Plugins schema
identifiers, package-relative commands, and common credential file patterns.
It does not install a plugin, authenticate, or modify live Copilot settings.

.PARAMETER ExpectedVersion
Optional release version that every catalog and plugin manifest must match.

.EXAMPLE
pwsh ./scripts/Validate-Plugins.ps1 -ExpectedVersion 0.1.0
#>
[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$')]
    [string] $ExpectedVersion
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$marketplacePath = Join-Path $repositoryRoot '.github\plugin\marketplace.json'
$marketplace = Get-Content -LiteralPath $marketplacePath -Raw | ConvertFrom-Json
if ([string]::IsNullOrWhiteSpace($marketplace.name) -or $marketplace.plugins.Count -ne 2)
{
    throw 'Marketplace must have a name and exactly the Google and Microsoft plugins.'
}

$seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($entry in $marketplace.plugins)
{
    if (-not $seen.Add([string]$entry.name))
    {
        throw "Duplicate marketplace plugin: $($entry.name)."
    }

    $pluginRoot = [IO.Path]::GetFullPath((Join-Path $repositoryRoot $entry.source))
    $manifestPath = Join-Path $pluginRoot 'plugin.json'
    $mcpPath = Join-Path $pluginRoot 'mcp.json'
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $mcp = Get-Content -LiteralPath $mcpPath -Raw | ConvertFrom-Json
    if ($manifest.'$schema' -ne 'https://agent-plugins.org/schemas/1.0.0/plugin.schema.json')
    {
        throw "Invalid plugin schema in $($entry.name)."
    }

    if ($mcp.'$schema' -ne 'https://agent-plugins.org/schemas/1.0.0/mcp.schema.json')
    {
        throw "Invalid MCP schema in $($entry.name)."
    }

    if ($manifest.name -ne $entry.name -or $manifest.version -ne $entry.version)
    {
        throw "Marketplace and plugin manifest disagree for $($entry.name)."
    }

    if ($ExpectedVersion -and $manifest.version -ne $ExpectedVersion)
    {
        throw "Expected version $ExpectedVersion but $($entry.name) is $($manifest.version)."
    }

    $servers = @($mcp.mcpServers.PSObject.Properties)
    if ($servers.Count -ne 1)
    {
        throw "$($entry.name) must expose one MCP server."
    }

    $command = [string]$servers[0].Value.command
    if (-not $command.StartsWith('${PLUGIN_ROOT}/bin/', [StringComparison]::Ordinal))
    {
        throw "$($entry.name) has a non-contained MCP command."
    }
}

if ($marketplace.metadata.version -ne $marketplace.plugins[0].version -or $marketplace.plugins[0].version -ne $marketplace.plugins[1].version)
{
    throw 'Marketplace and plugin versions must be equal.'
}

$sensitivePatterns = @(
    'GOCSPX-',
    'BEGIN (RSA |EC |OPENSSH )?PRIVATE KEY',
    'client_secret_[A-Za-z0-9._-]+\.apps\.googleusercontent\.com\.json'
)
$candidateFiles = Get-ChildItem -LiteralPath $repositoryRoot -File -Recurse -Force |
    Where-Object {
        $_.FullName -notmatch '\\(?:\.git|bin|obj|dist)(?:\\|$)'
    }
foreach ($file in $candidateFiles)
{
    if ($file.FullName -eq $MyInvocation.MyCommand.Path)
    {
        continue
    }

    $content = Get-Content -LiteralPath $file.FullName -Raw
    foreach ($pattern in $sensitivePatterns)
    {
        if ($content -match $pattern)
        {
            throw "A sensitive credential pattern was found in $($file.FullName)."
        }
    }
}

Write-Output "Validated $($seen.Count) plugin manifests without credential material."
