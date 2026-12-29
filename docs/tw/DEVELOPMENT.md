# 開發與維護說明

給日後維護的人或 AI。先讀 [STATUS.md](STATUS.md)（進度與決策）與 [ACCEPTANCE.md](ACCEPTANCE.md)（驗收標準，不得為了過關放寬）。

## 專案組成

| 路徑 | 內容 | 目標平台 |
| --- | --- | --- |
| `src/PoeTw.Core` | 本專案的核心：名稱字典、繁中 OCR、地面標籤、說明視窗、估價、追蹤、診斷紀錄、資料更新、褻瀆詞綴（`Desecration`，見 [DESECRATION.md](DESECRATION.md)） | net10.0（可在 Linux 測試） |
| `src/PoeTw.Replay` | 離線工具：場景評分、重現診斷 ZIP、加入回歸案例 | net10.0 |
| `src/Poe2Pricer.Core`、`.Ui`、`.App` | 上游程式。繁中版只加接點：`Ground/GroundGameWindow.cs`、`Ground/RevealPanel.cs`、`PanelTexts.cs`、`Settings.Tw.cs`、`ToolViewModel.cs`、`DiagnosticControl.cs`、`PlayerInput.cs` | Windows |
| `tests/PoeTw.Tests` | 核心測試 | Linux／Windows |
| `tests/PoeTw.WinTests` | 面板文字、疊加層整體行為（用假的遊戲畫面） | Windows |
| `data/tw` | 官方繁中／英文名稱（每款遊戲一份）、POE2 面板文字、褻瀆詞綴表、版本清單 | |
| `tools/tw` | 資料匯出、測試場景、打包、上游同步 | |

按鍵後的流程：擷取遊戲視窗一次 → POE2 面板 → 褻瀆三選一 → 滑鼠指著的說明視窗 → 地面標籤。
地面標籤：偵測文字行 → `PlateFinder` 找底板 → 辨識 → `LabelMatcher` 與官方名稱比對 → `GroundValuer` 估價 → `TagLayout` 排位置。
**任何一步不確定就回傳原因、不顯示價格**（`NoPrice`）。

## 建置與測試

需要 .NET SDK 10.0.402 以上（`global.json`）、Python 3.12 以上。

```bash
python3 tools/tw/fetch_models.py
```

```bash
dotnet run --project tests/PoeTw.Tests -c Release
```

Windows 才能執行 `tests/PoeTw.WinTests` 與主程式；Linux 上可加 `-p:EnableWindowsTargeting=true` 只做編譯檢查。

離線評分（字型用 Noto Sans CJK TC；CI 有完整指令）：

```bash
python3 tools/tw/make_scenes.py --data data/tw --priced tests/fixtures/priced-names.json --font <字型檔> --out /tmp/scenes --count 10 --seed 1
```

```bash
dotnet run --project src/PoeTw.Replay -c Release -- bench /tmp/scenes --list --gate
```

`--gate` 依 ACCEPTANCE.md 的 A1～A4（以及褻瀆場景的 C3、C6、C7、C10）判定，未達標時結束代碼不為 0。

## 處理使用者的診斷 ZIP

診斷資料是私人資料：**不要提交到這個公開專案**，也不要貼進 Issue。

```bash
dotnet run --project src/PoeTw.Replay -c Release -- session <診斷.zip>
```

用目前的程式重讀每張畫面，與當時結果比較（相同／改變／不再辨識／新辨識，結束代碼 3 表示有改變）。修正前後各跑一次即可比較。

```bash
dotnet run --project src/PoeTw.Replay -c Release -- adopt <診斷.zip> f0012.jpg <專案外的資料夾>/poe1-dense
```

把一張畫面轉成 `bench` 的案例，**人工改成正確答案**後長期作為回歸測試。ZIP 內的「摘要.md」列出最常漏標的文字與沒測到的機制。

## 自動流程（GitHub Actions）

| 檔案 | 觸發 | 作用 |
| --- | --- | --- |
| `ci.yml` | 推送、PR | 測試、場景評分、打包，並在 Windows 上實際安裝、啟動、解除安裝 |
| `release.yml` | 推送標籤 `v*` | 同樣的檢查全部通過後才建立 Release |
| `data.yml` | 每 6 小時、手動 | 偵測遊戲改版 → 匯出名稱與褻瀆詞綴表 → 驗證 → 發佈到 `data` 這個 pre-release |
| `upstream.yml` | 每週一、手動 | 偵測上游新版 → 試合併到 `upstream/<版本>` 分支 → 以 Issue 回報（沒有開啟 Issues 時，這次執行會顯示失敗並附摘要）。不會自行併入 `main` 或發佈。另外比對 ExileAppraiser 的褻瀆辨識程式有沒有改動，只回報 |

排程只在預設分支 `main` 上執行。

### 發佈新版

1. `Directory.Build.props` 的 `Version`（第二個 PropertyGroup）改成新版本。
2. CI 全部通過後，在 GitHub 的 Releases 頁面建立同名標籤的 Release（目標選 `main`）並發佈，或直接推送標籤，例如 `v0.2.0`。流程會測試、打包，約 10 分鐘後補上安裝檔。雲端開發環境不能推送標籤，要由專案擁有者操作。名稱含 `-`（`v0.2.0-beta1`）會標成 pre-release。
3. 舊版 Release 保留；要還原時，下載舊版安裝檔直接安裝即可，設定會保留。

### 遊戲改版後

- 名稱：`data.yml` 自動處理。欄位位置改變時會失敗並保留舊資料，通常等 `pathofexile-dat` 更新或調整 `tools/tw/build_data.mjs`。
- 褻瀆詞綴表：`data.yml` 自動處理；沒有通過驗證時的處理見 [DESECRATION.md](DESECRATION.md)。
- 面板詞綴（換界石、碑牌、傳聞）：`data.yml` 只提醒不同，要用 `export_panels.mjs` 與 `panel_texts.py` 重新產生 `data/tw/panels-poe2.json`，並確認 `PanelTests`。

### 合併上游

```bash
tools/tw/sync_upstream.sh --check
```

```bash
tools/tw/sync_upstream.sh v1.7.0
```

上游的推送網址固定設成無效位址，不可能誤推。`README.md`、使用說明、`CHANGELOG.md`、`release.yml` 保留本專案版本（`.gitattributes`）；其他衝突會中止並列出檔案。合併後要通過全部 CI，再併入 `main`。

## 不可改變的規則

- 不讀寫遊戲記憶體、不注入、不攔截封包、不送出輸入、不修改遊戲檔案。
- 預設維持「一次按鍵、一次讀取」；`OverlayTests` 會檢查。
- 自動更新只指向本專案（`AppInfo`），不得下載原作者的版本。
- 名稱只用官方資料，不用機器翻譯或 LLM。
