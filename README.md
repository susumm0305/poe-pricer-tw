# POE 繁中查價（poe-pricer-tw）

Path of Exile 1／2 **國際服繁體中文客戶端**的即時物價疊加工具。按一次快速鍵，讀取一次遊戲畫面，在地上的物品標籤、滑鼠指著的物品與遊戲面板旁顯示 官方通貨交易所成交紀錄與 poe.ninja 的市價。

以 [saxe78/poe2pricer](https://github.com/saxe78/poe2pricer)（MIT）為基礎的修改版，POE2 面板功能來自原作者。這不是官方軟體，與 Grinding Gear Games 無關。

> **目前狀態：測試版，實機驗收尚未完成。** 離線測試、Windows 安裝測試與使用者實機回報的結果、未完成與已知限制，都記錄在 [docs/tw/STATUS.md](docs/tw/STATUS.md)。

## 功能

| 功能 | POE1 | POE2 |
| --- | --- | --- |
| 地面掉落物標價（整疊總價、最低價值、字體大小） | ✓ | ✓ |
| 滑鼠指著物品查價（倉庫、背包、祭祀獎勵、商店、獎勵介面） | ✓ | ✓ |
| 祭祀恩賜之物、倉庫頁籤整頁標價 | — | ✓ |
| 遠征遺跡獎勵、符文連鎖 | — | ✓ |
| 換界石、碑牌、島嶼傳聞 | — | ✓ |
| 靈魂之井褻瀆三選一：推定階級、數值範圍與來源 | — | ✓ |
| 自動判斷遊戲、語言與聯盟 | ✓ | ✓ |
| 遊戲名稱資料自動更新、還原上一版 | ✓ | ✓ |
| 一鍵診斷與離線重現 | ✓ | ✓ |

**看名稱無法確定價值的物品不標價**（稀有裝備、未鑑定傳奇等），辨識沒有把握時也不顯示。

## 安裝

1. 從 [Releases](https://github.com/susumm0305/poe-pricer-tw/releases) 下載 `poe-pricer-tw-app-win-Setup.exe` 並執行。不需要系統管理員權限，也不必另外安裝 .NET。
2. 遊戲設成無邊框視窗。
3. 進遊戲按 `Alt+F`。

需要 64 位元 Windows 10 2004 以上；建議 Windows 11。安裝檔沒有數位簽章，SmartScreen 提示時按「其他資訊 → 仍要執行」。完整說明在程式內的「說明」，或 [data/guide/README.html](data/guide/README.html)。

## 帳號風險

沒有任何第三方工具得到 GGG 認可，**無法保證帳號不受處分**。

GGG [開發者文件](https://www.pathofexile.com/developer/docs/index)（2026-12-28 查閱）規定：

> Reading from the screen or clipboard may only be performed once per manual key press.

因此預設是「按鍵讀取」：一次按鍵只讀一次畫面。「自動讀取」（持續讀取、價格跟著標籤移動）**不符合這項規定**，預設關閉，開啟前會顯示風險說明。

本程式不修改遊戲檔案、不讀寫遊戲記憶體、不注入、不攔截封包、不送出按鍵或點擊、不需要帳號密碼或 Cookie、不使用 AI 服務。只讀取遊戲的設定檔（語言、介面大小）與 Client.txt（版本、所在區域）。

## 開發

- [docs/tw/STATUS.md](docs/tw/STATUS.md)：進度、決策、證據、未完成項目（以此為準）
- [docs/tw/ACCEPTANCE.md](docs/tw/ACCEPTANCE.md)：驗收標準
- [docs/tw/DESECRATION.md](docs/tw/DESECRATION.md)：褻瀆詞綴辨識的規則、資料來源與限制
- [docs/tw/DEVELOPMENT.md](docs/tw/DEVELOPMENT.md)：架構、測試、診斷重現、發佈、上游同步
- 上游面板辨識的原理與限制：[poe2pricer 1.6.1 README](https://github.com/saxe78/poe2pricer/blob/v1.6.1/README.md)

## 授權

程式碼為 MIT（[LICENSE](LICENSE)，原作者 saxe78）。第三方元件見 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。遊戲名稱、圖示與文字屬於 Grinding Gear Games，不在 MIT 授權範圍內。
