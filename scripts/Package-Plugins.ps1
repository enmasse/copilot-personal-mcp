#Requires -Version 7.4

<#
.SYNOPSIS
Creates self-contained, RID-specific plugin archives.

.DESCRIPTION
Publishes the requested provider as a self-contained .NET single-file server,
copies its Agent Plugin manifest and documentation, writes an exact RID
specific mcp.json, and creates a plugin archive and checksum.
The script never reads OAuth client files, tokens, or live Copilot settings.

.PARAMETER Provider
Google, Microsoft, or All.

.PARAMETER Runtime
.NET runtime identifier to publish.

.PARAMETER Version
Release version written into package names and the plugin manifest copy.

.PARAMETER OutputRoot
Directory that receives the archives and SHA256SUMS.txt.

.EXAMPLE
pwsh ./scripts/Package-Plugins.ps1 -Runtime win-x64 -Version 0.1.0
#>
[CmdletBinding()]
param(
    [ValidateSet('Google', 'Microsoft', 'All')]
    [string] $Provider = 'All',

    [ValidateSet(
        'win-x64',
        'win-arm64',
        'osx-x64',
        'osx-arm64',
        'linux-x64',
        'linux-arm64',
        'linux-musl-x64',
        'linux-musl-arm64')]
    [Parameter(Mandatory)]
    [string] $Runtime,

    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$')]
    [string] $Version,

    [string] $OutputRoot = (Join-Path $PSScriptRoot '..\dist')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$outputRootPath = [IO.Path]::GetFullPath($OutputRoot)
$definitions = @(
    @{
        Name = 'Google'
        Plugin = 'masse-google-mcp'
        Project = 'src\PersonalMcp.Google\PersonalMcp.Google.csproj'
        Server = 'PersonalMcp.Google'
        ToolPrefix = 'masse-google'
    },
    @{
        Name = 'Microsoft'
        Plugin = 'masse-microsoft-mcp'
        Project = 'src\PersonalMcp.Microsoft\PersonalMcp.Microsoft.csproj'
        Server = 'PersonalMcp.Microsoft'
        ToolPrefix = 'masse-microsoft'
    }
) | Where-Object { $Provider -eq 'All' -or $_.Name -eq $Provider }

New-Item -ItemType Directory -Path $outputRootPath -Force | Out-Null
$archivePaths = [Collections.Generic.List[string]]::new()

function New-PluginArchive
{
    param(
        [Parameter(Mandatory)]
        [string] $Root,

        [Parameter(Mandatory)]
        [string] $Executable,

        [Parameter(Mandatory)]
        [string] $Destination
    )

    $archive = [IO.Compression.ZipFile]::Open(
        $Destination,
        [IO.Compression.ZipArchiveMode]::Create)
    try
    {
        foreach ($file in Get-ChildItem -LiteralPath $Root -File -Recurse)
        {
            $relative = [IO.Path]::GetRelativePath($Root, $file.FullName).Replace('\', '/')
            $entry = $archive.CreateEntry($relative)
            $entry.LastWriteTime = [DateTimeOffset]::new(1980, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
            $entry.ExternalAttributes = if ($file.FullName -eq $Executable) { 0x81ED -shl 16 } else { 0x81A4 -shl 16 }
            $input = [IO.File]::OpenRead($file.FullName)
            $output = $entry.Open()
            try
            {
                $input.CopyTo($output)
            }
            finally
            {
                $output.Dispose()
                $input.Dispose()
            }
        }
    }
    finally
    {
        $archive.Dispose()
    }
}

foreach ($definition in $definitions)
{
    $pluginSource = Join-Path $repositoryRoot "plugins\$($definition.Plugin)"
    $stage = Join-Path $outputRootPath ".$($definition.Plugin)-$Runtime-$([Guid]::NewGuid().ToString('N'))"
    $publish = Join-Path $stage 'bin'
    $binaryName = $definition.Server + $(if ($Runtime.StartsWith('win-')) { '.exe' } else { '' })
    $archive = Join-Path $outputRootPath "$($definition.Plugin)-$Version-$Runtime.zip"
    try
    {
        New-Item -ItemType Directory -Path $publish -Force | Out-Null
        Copy-Item -Path (Join-Path $pluginSource '*') -Destination $stage -Recurse -Force -ErrorAction Stop
        Copy-Item -LiteralPath (Join-Path $repositoryRoot 'LICENSE') -Destination $stage -Force -ErrorAction Stop

        & dotnet publish (Join-Path $repositoryRoot $definition.Project) `
            --configuration Release `
            --runtime $Runtime `
            --self-contained true `
            --output $publish `
            --nologo `
            -p:PublishSingleFile=true `
            -p:IncludeNativeLibrariesForSelfExtract=true `
            -p:DebugSymbols=false `
            -p:DebugType=None
        if ($LASTEXITCODE -ne 0)
        {
            throw "Publishing $($definition.Name) for $Runtime failed with exit code $LASTEXITCODE."
        }

        $binary = Join-Path $publish $binaryName
        if (-not (Test-Path -LiteralPath $binary -PathType Leaf))
        {
            throw "Publishing $($definition.Name) did not produce $binaryName."
        }

        if (Test-Path -LiteralPath $binary -PathType Leaf)
        {
            if (Get-Command codesign -ErrorAction SilentlyContinue)
            {
                if ($Runtime.StartsWith('osx-'))
                {
                    & codesign --force --sign - $binary
                    if ($LASTEXITCODE -ne 0)
                    {
                        throw "Ad-hoc signing failed for $binaryName."
                    }
                }
            }
            elseif ($Runtime.StartsWith('osx-'))
            {
                throw 'codesign is required to package a macOS RID.'
            }
        }

        $manifest = Get-Content -LiteralPath (Join-Path $stage 'plugin.json') -Raw | ConvertFrom-Json
        $manifest.version = $Version
        $manifest | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $stage 'plugin.json') -Encoding utf8NoBOM

        $mcp = @{
            '$schema' = 'https://agent-plugins.org/schemas/1.0.0/mcp.schema.json'
            mcpServers = @{
                $definition.ToolPrefix = @{
                    type = 'stdio'
                    command = "`${PLUGIN_ROOT}/bin/$binaryName"
                    cwd = '${PLUGIN_ROOT}'
                }
            }
        }
        $mcp | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $stage 'mcp.json') -Encoding utf8NoBOM

        if (Test-Path -LiteralPath $archive)
        {
            Remove-Item -LiteralPath $archive -Force -ErrorAction Stop
        }

        New-PluginArchive -Root $stage -Executable $binary -Destination $archive
        $archivePaths.Add($archive)
        Write-Output "Packaged $(Split-Path -Leaf $archive)"
    }
    finally
    {
        if (Test-Path -LiteralPath $stage)
        {
            Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Stop
        }
    }
}

$checksumLines = foreach ($archive in $archivePaths)
{
    $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $(Split-Path -Leaf $archive)"
}
$checksumLines | Set-Content -LiteralPath (Join-Path $outputRootPath 'SHA256SUMS.txt') -Encoding ascii
