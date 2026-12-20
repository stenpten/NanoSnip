param([Parameter(Mandatory)][int]$HostId, [Parameter(Mandatory)][int]$EditorId)
$ErrorActionPreference = 'Stop'
$stage = [IO.Path]::GetFullPath($PSScriptRoot)
if ([IO.Path]::GetFileName($stage) -notmatch '^\.nanosnip-update-[0-9]+$') { throw 'Invalid staging path' }
$base = [IO.Path]::GetDirectoryName($stage)
$names = @('NanoSnip.Editor.exe', 'NanoSnip.exe')
$hostPath = Join-Path $base 'NanoSnip.exe'
$processes = foreach ($processId in @($HostId, $EditorId)) {
    if ($processId -le 0) { continue }
    $process = Get-Process -Id $processId -ErrorAction SilentlyContinue
    if ($process) {
        # Hold the original process handle before signaling the host to quit.
        try { $null = $process.Handle } catch { if ($process.HasExited) { continue } else { throw } }
        $process
    }
}
$keepBackups = $false
[Console]::WriteLine('Ready')
try {
    foreach ($process in $processes) {
        if (-not $process.WaitForExit(30000)) { throw 'Timed out waiting for NanoSnip' }
    }
    # File.Replace creates the backup and swaps a single file atomically.
    # Install the host last. Undo both swaps if startup fails.
    foreach ($name in $names) {
        [IO.File]::Replace((Join-Path $stage $name), (Join-Path $base $name), (Join-Path $stage "$name.bak"))
    }
    Start-Process -FilePath $hostPath -WorkingDirectory $base -WindowStyle Hidden
} catch {
    $failure = $_
    foreach ($name in $names) {
        $backup = Join-Path $stage "$name.bak"
        if ([IO.File]::Exists($backup)) {
            try {
                [IO.File]::Replace($backup, (Join-Path $base $name), (Join-Path $stage "$name.failed"))
            } catch { $keepBackups = $true }
        }
    }
    if (-not $keepBackups -and [IO.File]::Exists($hostPath)) {
        Start-Process -FilePath $hostPath -WorkingDirectory $base -ArgumentList '--update-failed' -WindowStyle Hidden
    } else {
        Add-Type -AssemblyName System.Windows.Forms
        [void][System.Windows.Forms.MessageBox]::Show("Update failed. Backup folder is $stage", 'NanoSnip')
    }
    throw $failure
} finally {
    if (-not $keepBackups) {
        foreach ($name in $names) {
            foreach ($suffix in @('', '.bak', '.failed')) {
                [IO.File]::Delete((Join-Path $stage "$name$suffix"))
            }
        }
        [IO.File]::Delete($PSCommandPath)
        [IO.Directory]::Delete($stage)
    }
}
