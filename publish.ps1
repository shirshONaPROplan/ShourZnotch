# Publishes ShourZnotch and its hook relay into app\. Stops the ShourZnotch running from app\ first (it locks its files).
# Start it again with:  explorer.exe "<this folder>\app\ShourZnotch.exe"
$root = $PSScriptRoot
Get-Process ShourZnotch -ErrorAction SilentlyContinue | Where-Object Path -eq "$root\app\ShourZnotch.exe" | Stop-Process -Confirm:$false
Start-Sleep -Seconds 2
dotnet publish "$root\src\ShourZnotch.csproj" -c Release -o "$root\app" --nologo -v q | Select-String 'error|rror\(s\)|arning\(s\)'
if ($LASTEXITCODE -ne 0) { exit 1 }
dotnet publish "$root\tools\ShourZnotchSignal\ShourZnotchSignal.csproj" -c Release -o "$root\app" --nologo -v q | Select-String 'error|rror\(s\)'
if ($LASTEXITCODE -ne 0) { exit 1 }
Get-Item "$root\app\ShourZnotch.dll", "$root\app\shourznotch-signal.exe" | ForEach-Object { "{0}  {1:HH:mm:ss}" -f $_.Name, $_.LastWriteTime }
