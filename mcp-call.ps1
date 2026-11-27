param([string]$Tool, [string]$ArgsJson = "{}", [string]$OutFile)
# Calls one tia-portal MCP tool by piping JSON-RPC into a fresh TiaMcp.exe.
$exe = "D:\Cloude ai\TiaOpennessTest\TiaMcp.exe"
$init = '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"harness","version":"1"}}}'
$note = '{"jsonrpc":"2.0","method":"notifications/initialized"}'
$call = '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"' + $Tool + '","arguments":' + $ArgsJson + '}}'
$out = ($init, $note, $call) -join "`n" | & $exe
$resp = $out | Where-Object { $_ -match '"id":2' } | Select-Object -First 1
$obj = $resp | ConvertFrom-Json
$text = ($obj.result.content | ForEach-Object { $_.text }) -join "`n"
if ($obj.result.isError) { $text = "ERROR: " + $text }
if ($OutFile) { [IO.File]::WriteAllText($OutFile, $text, (New-Object Text.UTF8Encoding($true))); "written $OutFile ($($text.Length) chars)" } else { $text }
