# 專案權威狀態文件

本檔是唯一的進度依據；其他文件與它不一致時以本檔為準。不含任何個人資料、設備資訊或診斷內容。

## 目標

以 [saxe78/poe2pricer](https://github.com/saxe78/poe2pricer)（MIT）為基礎，做成同時支援 POE1 與 POE2 國際服**繁體中文客戶端**的 Windows 物價疊加工具：安裝後直接使用，不需命令列或手動更新資料。

## 重要決策

| 編號 | 決策 | 依據 |
| --- | --- | --- |
| D1 | 預設「按鍵讀取」：每按一次鍵只讀一次畫面。「自動讀取」（持續掃描、跟隨移動）有做，但預設關閉，啟用前顯示規則與風險 | GGG [開發者文件](https://www.pathofexile.com/developer/docs/index)（2026-12-28 查閱）的疊加層規則："Reading from the screen or clipboard may only be performed once per manual key press."，違反者開發者與使用者都可能被終止帳號 |
| D2 | 繁中 OCR 採用 PP-OCRv6（ONNX，本機 CPU 執行），不用 Windows OCR | 用遊戲實際字型（Noto Sans CJK TC）合成的標籤，14–32 px 逐字正確率 94–99 %，錯誤多為可正規化的異體字與標點；不必安裝 Windows 語言套件，離線重現結果一致 |
| D3 | 名稱只用官方資料對照，不用機器翻譯或 LLM | 需求 |
| D4 | 不能可靠判定就不顯示價格，並記錄原因 | 需求 |
| D5 | 自有程式放在獨立專案 `src/PoeTw.Core`，上游檔案只加必要接點 | 降低日後合併上游的衝突 |
| D6 | 未鑑定傳奇、稀有裝備不估價 | 價值取決於看不見的資訊 |

## 來源版本（2026-12-28）

| 項目 | 版本 |
| --- | --- |
| 上游 poe2pricer | v1.6.1（50bcf45） |
| POE1 資料 | 3.30.0.9.2 |
| POE2 資料 | 1.0.1.2.2 |
| 價格 | poe.ninja 公開 API |
