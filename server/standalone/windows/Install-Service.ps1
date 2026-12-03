# Installs NoteHawk Server as a Windows service that starts with Windows.
# Right-click → Run with PowerShell (it asks for administrator rights). Data: C:\ProgramData\NoteHawk Server
$ErrorActionPreference = 'Stop'
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Start-Process powershell -Verb RunAs -ArgumentList "-ExecutionPolicy Bypass -File `"$PSCommandPath`""
    exit
}
$dest = Join-Path $env:ProgramFiles 'NoteHawk Server'
$data = Join-Path $env:ProgramData 'NoteHawk Server'
New-Item -ItemType Directory -Force $dest, $data | Out-Null
if (Get-Service NoteHawkServer -ErrorAction SilentlyContinue) { Stop-Service NoteHawkServer -Force; Start-Sleep 2 }
Copy-Item (Join-Path $PSScriptRoot 'NoteHawkServer.exe') $dest -Force
Copy-Item (Join-Path $PSScriptRoot 'wwwroot') $dest -Recurse -Force
$settings = Join-Path $dest 'appsettings.json'
if (-not (Test-Path $settings)) {
    @{ NoteHawk = @{ Port = 8686; DataFolder = $data } } | ConvertTo-Json | Set-Content $settings -Encoding UTF8
}
if (-not (Get-Service NoteHawkServer -ErrorAction SilentlyContinue)) {
    sc.exe create NoteHawkServer binPath= "`"$dest\NoteHawkServer.exe`"" start= delayed-auto DisplayName= "NoteHawk Server" | Out-Null
    sc.exe description NoteHawkServer "Sync server for the NoteHawk to-do list (web panel on port 8686)." | Out-Null
}
# Restart it if it stops unexpectedly (and when restarted from the web panel)
sc.exe failure NoteHawkServer reset= 86400 actions= restart/3000/restart/3000/restart/10000 | Out-Null
sc.exe failureflag NoteHawkServer 1 | Out-Null
if (-not (Get-NetFirewallRule -DisplayName 'NoteHawk Server' -ErrorAction SilentlyContinue)) {
    New-NetFirewallRule -DisplayName 'NoteHawk Server' -Direction Inbound -Protocol TCP -LocalPort 8686 -Action Allow -Profile Private,Domain | Out-Null
}
Start-Service NoteHawkServer
Write-Host "NoteHawk Server is installed and running. Opening the web panel..."
Start-Process 'http://localhost:8686'
