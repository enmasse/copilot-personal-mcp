#Requires -Version 7.4

<#
.SYNOPSIS
Publishes the local Google and Microsoft MCP servers to a stable directory.

.DESCRIPTION
Builds each server in Release mode into a temporary directory, then replaces the
corresponding stable provider directory. The script does not read or modify
OAuth client files, tokens, locks, or Copilot configuration. Stop running MCP
processes before replacing an existing installation.

.PARAMETER OutputRoot
Root directory that receives the google and microsoft server folders. Defaults
to the current user's LocalApplicationData PersonalMcp\servers directory.

.EXAMPLE
.\scripts\Publish-LocalMcp.ps1
#>
[CmdletBinding()]
param(
    [string] $OutputRoot = (Join-Path (
        [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
    ) 'PersonalMcp\servers')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$outputRootPath = [IO.Path]::GetFullPath($OutputRoot)
if ($outputRootPath -eq $repositoryRoot -or $outputRootPath.StartsWith($repositoryRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase))
{
    throw 'OutputRoot must be outside the repository.'
}

$projects = @(
    @{
        Name = 'google'
        Project = Join-Path $repositoryRoot 'src\PersonalMcp.Google\PersonalMcp.Google.csproj'
        Assembly = 'PersonalMcp.Google.dll'
    },
    @{
        Name = 'microsoft'
        Project = Join-Path $repositoryRoot 'src\PersonalMcp.Microsoft\PersonalMcp.Microsoft.csproj'
        Assembly = 'PersonalMcp.Microsoft.dll'
    }
)

New-Item -ItemType Directory -Path $outputRootPath -Force | Out-Null
foreach ($project in $projects)
{
    $target = Join-Path $outputRootPath $project.Name
    $stage = Join-Path $outputRootPath ".$($project.Name)-publish-$([Guid]::NewGuid().ToString('N'))"
    try
    {
        & dotnet publish $project.Project --configuration Release --output $stage --nologo
        if ($LASTEXITCODE -ne 0)
        {
            throw "Publishing $($project.Name) failed with exit code $LASTEXITCODE."
        }

        if (-not (Test-Path -LiteralPath (Join-Path $stage $project.Assembly) -PathType Leaf))
        {
            throw "Publishing $($project.Name) did not produce $($project.Assembly)."
        }

        if (Test-Path -LiteralPath $target)
        {
            Remove-Item -LiteralPath $target -Recurse -Force -ErrorAction Stop
        }

        Move-Item -LiteralPath $stage -Destination $target -ErrorAction Stop
        Write-Output "Published $($project.Name) to $target"
    }
    finally
    {
        if (Test-Path -LiteralPath $stage)
        {
            Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Stop
        }
    }
}
