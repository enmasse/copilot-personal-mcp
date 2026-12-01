Describe 'Plugin packaging' {
    It 'validates plugin manifests and the marketplace' {
        $repositoryRoot = Split-Path -Parent $PSScriptRoot
        & (Join-Path $repositoryRoot 'scripts\Validate-Plugins.ps1')
    }

    It 'creates a self-contained RID package with an exact plugin command' {
        $repositoryRoot = Split-Path -Parent $PSScriptRoot
        $outputRoot = Join-Path $TestDrive 'dist'
        $extractRoot = Join-Path $TestDrive 'extract'
        & (Join-Path $repositoryRoot 'scripts\Package-Plugins.ps1') `
            -Provider Google `
            -Runtime win-x64 `
            -Version 0.1.0 `
            -OutputRoot $outputRoot

        $archive = Get-ChildItem -LiteralPath $outputRoot -Filter '*.zip' | Select-Object -First 1
        $archive | Should Not BeNullOrEmpty
        Expand-Archive -LiteralPath $archive.FullName -DestinationPath $extractRoot
        $mcp = Get-Content -LiteralPath (Join-Path $extractRoot 'mcp.json') -Raw | ConvertFrom-Json
        $mcp.mcpServers.'masse-google'.command | Should Be '${PLUGIN_ROOT}/bin/PersonalMcp.Google.exe'
        (Test-Path -LiteralPath (Join-Path $extractRoot 'bin\PersonalMcp.Google.exe')) | Should Be $true
        (Test-Path -LiteralPath (Join-Path $extractRoot 'plugin.json')) | Should Be $true
        (Get-Content -LiteralPath (Join-Path $outputRoot 'SHA256SUMS.txt') -Raw) |
            Should Match '^[0-9a-f]{64}  masse-google-mcp-'
    }

    It 'marks Unix server entries as executable in ZIP metadata' {
        $repositoryRoot = Split-Path -Parent $PSScriptRoot
        $outputRoot = Join-Path $TestDrive 'dist'
        & (Join-Path $repositoryRoot 'scripts\Package-Plugins.ps1') `
            -Provider Google `
            -Runtime linux-x64 `
            -Version 0.1.0 `
            -OutputRoot $outputRoot

        $archivePath = (Get-ChildItem -LiteralPath $outputRoot -Filter '*linux-x64.zip' |
            Select-Object -First 1).FullName
        Add-Type -AssemblyName System.IO.Compression
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive = [IO.Compression.ZipFile]::OpenRead($archivePath)
        try
        {
            $entry = $archive.GetEntry('bin/PersonalMcp.Google')
            (($entry.ExternalAttributes -shr 16) -band 0xFFF) | Should Be 0x1ED
        }
        finally
        {
            $archive.Dispose()
        }
    }
}
