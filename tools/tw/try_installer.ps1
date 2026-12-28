# 實際安裝一次、啟動、關閉、解除安裝，確認每一步的結果。只在用完即丟的執行環境使用（會移除 %LOCALAPPDATA% 下的安裝與設定）。
param([string]$Setup)
$ErrorActionPreference = 'Stop'
if (-not $env:CI) { throw '只在 CI 執行' }
$app = "$env:LOCALAPPDATA/poe-pricer-tw-app"; $own = "$env:LOCALAPPDATA/poe-pricer-tw"
Start-Process $Setup -ArgumentList '--silent' -Wait
if (-not (Test-Path "$app/current/poe2pricer.exe")) { throw '安裝後找不到程式' }
# 安裝完成後程式會自行啟動；先關掉，再以「已看過首次說明」的狀態啟動，讓它走到主畫面。
Start-Sleep 3
Get-Process poe2pricer -ErrorAction SilentlyContinue | Where-Object Path -like "$($app -replace '/','\')*" | Stop-Process -Force
Start-Sleep 1
New-Item -ItemType Directory $own -Force | Out-Null
$version = (Get-Item "$app/current/poe2pricer.exe").VersionInfo.ProductVersion
Set-Content "$own/settings.json" '{"NoticeShown":true}' -NoNewline
$run = Start-Process "$app/current/poe2pricer.exe" -PassThru
Start-Sleep 25
$run.Refresh()
if ($run.HasExited) { Get-Content "$own/log.txt" -Tail 60 -ErrorAction SilentlyContinue; throw "程式啟動後結束（$($run.ExitCode)）" }
$log = Get-Content "$own/log.txt"
$log | Select-Object -Last 60 | Write-Output
"記憶體 $([math]::Round($run.WorkingSet64/1MB)) MB，CPU 時間 $([math]::Round($run.TotalProcessorTime.TotalSeconds,1)) 秒，版本 $version" | Write-Output
if ($log -match '^.*Error:.*Exception') { throw '紀錄中有例外' }
$run | Stop-Process -Force
Start-Sleep 1
Start-Process "$app/Update.exe" -ArgumentList '--uninstall', '--silent' -Wait
Start-Sleep 5
if (Test-Path "$app/current/poe2pricer.exe") { throw '解除安裝後程式仍在' }
if (Test-Path "$own/settings.json") { throw '解除安裝後設定仍在' }
'安裝、啟動、解除安裝皆成功' | Write-Output
