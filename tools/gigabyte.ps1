# Turns Gigabyte Control Center off without removing it. "gigabyte.ps1 -On" puts everything back.
# Needs administrator rights.
param([switch]$On, [string]$Log)
$home32 = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32'
$folder = 'C:\Program Files\GIGABYTE\Control Center'
function Say($text) { if ($Log) { Add-Content -LiteralPath $Log -Value $text -Encoding utf8 } else { $text } }
function Step($name, [scriptblock]$do) { try { & $do; Say "OK   $name" } catch { Say "FAIL $name - $($_.Exception.Message)" } }
$ErrorActionPreference = 'Stop'

if ($On) {
    Step 'service starts with Windows' { Set-Service GprocSrvc -StartupType Automatic; Start-Service GprocSrvc }
    Step 'GCC starts with Windows' { Enable-ScheduledTask -TaskPath '\' -TaskName 'GCC' | Out-Null }
    Step 'hints start with Windows' { Set-ItemProperty $home32 -Name GCCOSD -Value ([byte[]](2,0,0,0,0,0,0,0,0,0,0,0)) -Type Binary }
    Step 'GCC started' { Start-ScheduledTask -TaskPath '\' -TaskName 'GCC' }
    return
}
# Autostart first, so that nothing brings the programs back. This is the same switch as in Task Manager.
Step 'GCC does not start with Windows' { Disable-ScheduledTask -TaskPath '\' -TaskName 'GCC' | Out-Null }
Step 'hints do not start with Windows' {
    if (-not (Test-Path $home32)) { New-Item $home32 -Force | Out-Null }
    Set-ItemProperty $home32 -Name GCCOSD -Value ([byte[]](3,0,0,0,0,0,0,0,0,0,0,0)) -Type Binary
}
# Manual, not disabled: GCC can still start its service when it is opened by hand.
Step 'service stopped' { Set-Service GprocSrvc -StartupType Manual; Stop-Service GprocSrvc -Force }
Step 'programs closed' {
    Get-Process GCC, OSDwindow -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith($folder, [StringComparison]::OrdinalIgnoreCase) } | Stop-Process -Force
}
