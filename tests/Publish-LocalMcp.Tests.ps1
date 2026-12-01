Describe 'Publish-LocalMcp' {
    It 'publishes runnable provider assemblies outside the repository' {
        $repositoryRoot = Split-Path -Parent $PSScriptRoot
        $script = Join-Path $repositoryRoot 'scripts\Publish-LocalMcp.ps1'
        $outputRoot = Join-Path $TestDrive 'servers'

        & $script -OutputRoot $outputRoot

        (Test-Path -LiteralPath (Join-Path $outputRoot 'google\PersonalMcp.Google.dll') -PathType Leaf) | Should Be $true
        (Test-Path -LiteralPath (Join-Path $outputRoot 'microsoft\PersonalMcp.Microsoft.dll') -PathType Leaf) | Should Be $true
    }

    It 'rejects publishing inside the repository' {
        $repositoryRoot = Split-Path -Parent $PSScriptRoot
        $script = Join-Path $repositoryRoot 'scripts\Publish-LocalMcp.ps1'
        $threw = $false

        try
        {
            & $script -OutputRoot (Join-Path $repositoryRoot 'build-test')
        }
        catch
        {
            $threw = $true
        }

        $threw | Should Be $true
    }

    It 'derives the default install path without LOCALAPPDATA environment assumptions' {
        $repositoryRoot = Split-Path -Parent $PSScriptRoot
        $script = Join-Path $repositoryRoot 'scripts\Publish-LocalMcp.ps1'
        $content = Get-Content -LiteralPath $script -Raw

        $content | Should Match '\[Environment\]::GetFolderPath'
        $content | Should Not Match '\$env:LOCALAPPDATA'
    }
}
