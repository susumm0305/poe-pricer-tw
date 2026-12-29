# 產生可直接安裝的 Windows 安裝程式（在 GitHub 的 Windows 執行環境執行，本機也可以）。
#   pwsh tools/tw/package.ps1 [-Version 0.1.0] [-Out dist]
# 內容：自帶 .NET 執行環境的程式、辨識模型、官方名稱資料、說明與授權。安裝時若缺少 VC++ 執行階段會自動補上。
param([string]$Version = '', [string]$Out = 'dist')
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '../..')
function Run([scriptblock]$command) { & $command; if ($LASTEXITCODE) { throw "失敗（$LASTEXITCODE）：$command" } }

if (-not $Version) { $Version = (dotnet msbuild src/Poe2Pricer.App -getProperty:Version).Trim() }
Remove-Item work/publish, work/installer, $Out -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory $Out | Out-Null
Run { python tools/tw/fetch_models.py }
Run { dotnet publish src/Poe2Pricer.App -c Release -r win-x64 --self-contained true -o work/publish "-p:Version=$Version" -p:RestoreLockedMode=true --nologo }

# 少了任何一個必要檔案就不打包；不得帶入 OpenCV 的 FFmpeg（LGPL，本程式用不到）。
foreach ($file in 'poe2pricer.exe', 'LICENSE', 'THIRD_PARTY_NOTICES.md', 'data/tw/names-poe1.json', 'data/tw/names-poe2.json', 'data/tw/desecration-poe2.json', 'data/ocr/PP-OCRv6_det_small.onnx',
                  'data/ocr/PP-OCRv6_rec_small.onnx', 'data/catalog/catalog.json', 'data/guide/README.html', 'onnxruntime.dll', 'OpenCvSharpExtern.dll') {
  if (-not (Test-Path "work/publish/$file")) { throw "發佈內容缺少 $file" }
}
if ($extra = Get-ChildItem work/publish -Recurse -File | Where-Object Name -match 'ffmpeg') { throw "發佈內容含有 $($extra.FullName)" }

# 與 Poe2Pricer.App.csproj 的 Velopack 套件同版。
$vpk = ([xml](Get-Content src/Poe2Pricer.App/Poe2Pricer.App.csproj)).SelectSingleNode("//PackageReference[@Include='Velopack']").Version
if (-not (dotnet tool list -g | Select-String "^vpk\s+$([regex]::Escape($vpk))\s")) { Run { dotnet tool update -g vpk --version $vpk --allow-downgrade } }
# packId 不可與設定資料夾同名：安裝位置是 %LOCALAPPDATA%\<packId>。
Run { vpk pack --packId poe-pricer-tw-app --packVersion $Version --packDir work/publish --runtime win-x64 --channel win --framework vcredist143-x64 --mainExe poe2pricer.exe `
        --packTitle 'POE 繁中查價' --packAuthors 'poe-pricer-tw' --icon assets/poe2pricer.ico --shortcuts StartMenuRoot --noPortable --outputDir work/installer }
Copy-Item work/installer/* $Out
$sums = Get-ChildItem $Out -File | Sort-Object Name | ForEach-Object { "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)" }
[IO.File]::WriteAllText((Join-Path (Resolve-Path $Out) 'SHA256SUMS.txt'), ($sums -join "`n") + "`n")
$sums | Write-Output
