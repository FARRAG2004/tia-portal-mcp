# Builds TiaMcp.exe (Openness MCP server) and SimHost.exe (PLCSIM Advanced host) with the
# .NET Framework 4.8 compiler that ships with Windows. They must stay separate processes:
# PLCSIM Advanced instances shut down when Openness is loaded in the same process.
$api = "C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48"
$sim = "C:\Program Files (x86)\Common Files\Siemens\PLCSIMADV\API\8.0"
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
Set-Location $PSScriptRoot
& $csc /nologo /platform:x64 /out:TiaMcp.exe `
    "/r:$api\Siemens.Engineering.Base.dll" `
    "/r:$api\Siemens.Engineering.Step7.dll" `
    "/r:$api\Siemens.Engineering.WinCCUnified.dll" `
    "/r:$api\Siemens.Engineering.WinCC.dll" `
    "/r:$api\Siemens.Engineering.WinCC.Extension.dll" `
    /r:System.Web.Extensions.dll /r:System.Drawing.dll /r:System.Xml.Linq.dll `
    TiaMcp.cs TiaOps.cs HmiOps.cs LibOps.cs LadOps.cs ProjectOps.cs ComfortTemplate.cs XrefOps.cs WatchOps.cs SdOps.cs HmiLogOps.cs ReportOps.cs SecurityOps.cs AuditOps.cs NetworkOps.cs HmiTextListOps.cs
if (-not $?) { exit 1 }
# A rebuilt exe has a new hash: register it in TIA's Openness allow list (one UAC prompt)
# so TIA doesn't ask "allow access?" every time the server starts.
& "$PSScriptRoot\allow-openness.ps1" -Exe "$PSScriptRoot\TiaMcp.exe"
# SimHost.exe is locked while it runs; stopping it also stops its PLCSIM instances.
Get-Process SimHost -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
& $csc /nologo /platform:x64 /out:SimHost.exe `
    "/r:$sim\Siemens.Simatic.Simulation.Runtime.Api.x64.dll" `
    /r:System.Web.Extensions.dll `
    SimHost.cs SimOps.cs
