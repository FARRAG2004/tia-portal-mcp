# Registers TiaMcp.exe in the TIA Portal Openness allow list, so TIA stops asking
# "The application ... is attempting to access TIA Portal" after every rebuild.
# TIA stores: HKLM\SOFTWARE\Siemens\Automation\Openness\AllowList\<exe name>\Entry
#   Path = full exe path, DateModified = file LastWriteTime in UTC "yyyy/MM/dd HH:mm:ss.fff",
#   FileHash = SHA-256 of the file, Base64.
# Writing HKLM needs Administrator rights: the script re-launches itself elevated (one UAC prompt).
param([string[]]$Exe = @("$PSScriptRoot\TiaMcp.exe"))

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
    $argList = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Exe " + (($Exe | ForEach-Object { "`"$_`"" }) -join ',')
    $p = Start-Process powershell.exe -Verb RunAs -ArgumentList $argList -Wait -PassThru
    if ($p.ExitCode -ne 0) { Write-Host "Allow-list update failed or was cancelled (exit $($p.ExitCode))."; exit 1 }
    Write-Host "Allow list updated for: $($Exe -join ', ')"
    exit 0
}

foreach ($e in $Exe) {
    $file = Get-Item -LiteralPath $e -ErrorAction Stop
    $sha = [Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::OpenRead($file.FullName)
    try { $hash = [Convert]::ToBase64String($sha.ComputeHash($stream)) } finally { $stream.Dispose() }
    $date = $file.LastWriteTimeUtc.ToString("yyyy/MM/dd HH:mm:ss.fff", [Globalization.CultureInfo]::InvariantCulture)
    $key = "HKLM:\SOFTWARE\Siemens\Automation\Openness\AllowList\$($file.Name)\Entry"
    New-Item -Path $key -Force | Out-Null
    Set-ItemProperty -Path $key -Name Path -Value $file.FullName
    Set-ItemProperty -Path $key -Name DateModified -Value $date
    Set-ItemProperty -Path $key -Name FileHash -Value $hash
    Write-Host "Allowed $($file.FullName) ($date UTC, $hash)"
}
exit 0
