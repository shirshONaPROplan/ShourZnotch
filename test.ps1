# Builds and runs ShourZnotch's behaviour tests. Nothing on screen; results are printed.
$root = $PSScriptRoot
$out = Join-Path $env:TEMP 'shourznotch-tests'
New-Item -ItemType Directory -Force $out | Out-Null
dotnet publish "$root\tools\ShourZnotchSignal\ShourZnotchSignal.csproj" -c Release --nologo -v q -o "$out\relay" | Select-String 'error'
$env:SHOURZNOTCH_RELAY = "$out\relay\shourznotch-signal.exe"
dotnet build "$root\tests\ShourZnotch.Tests.csproj" -c Release --nologo -v q -o "$out\bin" | Select-String 'error|rror\(s\)'
if ($LASTEXITCODE -ne 0) { exit 1 }
Remove-Item "$out\logic-result.txt" -ErrorAction SilentlyContinue
$run = Start-Process "$out\bin\ShourZnotch.Tests.exe" -WorkingDirectory $out -Wait -PassThru
Get-Content "$out\logic-result.txt"
exit $run.ExitCode
