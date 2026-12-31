$ErrorActionPreference = 'Stop'

function Remove-HelperBuild([string] $path) {
    # Windows PowerShell 5 can follow junctions during recursive removal.
    if ([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint) {
        throw "Unexpected link at $path"
    }
    foreach ($entry in [IO.Directory]::EnumerateFileSystemEntries($path)) {
        $attributes = [IO.File]::GetAttributes($entry)
        if ($attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Unexpected link at $entry"
        }
        if ($attributes -band [IO.FileAttributes]::Directory) {
            Remove-HelperBuild $entry
        } else {
            [IO.File]::Delete($entry)
        }
    }
    [IO.Directory]::Delete($path)
}

Push-Location -LiteralPath $PSScriptRoot
# Ctrl+C stops the PowerShell pipeline before the next statement runs. Exit
# from finally so powershell.exe -File cannot report that interruption as 0.
$status = 130
try {
    if (-not (Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue)) {
        [Console]::Error.WriteLine('dotnet was not found. Install a compatible .NET SDK as specified in global.json and add it to PATH. See README.md: Installation and quick start.')
        $status = 1
        return
    }

    & dotnet --version
    if ($LASTEXITCODE -ne 0) {
        [Console]::Error.WriteLine('Install a compatible .NET SDK as specified in global.json (newer stable feature bands and patches within the same major/minor version are accepted). See README.md: Installation and quick start.')
        $status = $LASTEXITCODE
        return
    }

    $bootstrap = Join-Path ([IO.Path]::GetTempPath()) ("tautick-helper-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $bootstrap | Out-Null
    try {
        # Limit the SDK's environment without changing the caller, Git or Desktop.
        $allowed = Get-Content -LiteralPath 'scripts/BuildHelper/sdk-environment.txt'
        $start = [Diagnostics.ProcessStartInfo]::new('dotnet')
        $start.UseShellExecute = $false
        $start.WorkingDirectory = $PSScriptRoot
        $start.Arguments = "build scripts/BuildHelper -c Debug --artifacts-path `"$bootstrap`" -noAutoResponse --nologo -v:q"
        foreach ($name in @($start.EnvironmentVariables.Keys)) {
            if (-not ($allowed | Where-Object { $name -like $_ })) {
                $start.EnvironmentVariables.Remove($name)
            }
        }
        $build = [Diagnostics.Process]::Start($start)
        try {
            $build.WaitForExit()
            if ($build.ExitCode -ne 0) {
                $status = $build.ExitCode
                return
            }
        }
        finally { $build.Dispose() }
        & dotnet "$bootstrap/bin/BuildHelper/debug/BuildHelper.dll" @args
        $status = $LASTEXITCODE
    }
    finally {
        try { Remove-HelperBuild $bootstrap }
        catch { [Console]::Error.WriteLine("Helper cleanup failed at $bootstrap. $_") }
    }
}
catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    $status = 1
}
finally {
    Pop-Location
    exit $status
}
