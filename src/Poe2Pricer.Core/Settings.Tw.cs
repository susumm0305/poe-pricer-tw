namespace Poe2Pricer.Core;

// 繁中版新增的設定；與上游的設定存在同一個檔案。
public sealed partial record Settings
{
    // 讀取方式。false（預設）：按一次鍵只讀一次畫面，符合官方開發者規範（"Reading from the screen
    // … may only be performed once per manual key press"）。true：持續讀取並跟隨標籤，使用者自行承擔風險。
    public bool AutomaticReading { get; init; }

    // 按鍵讀取後，價格在畫面上停留的秒數。
    public double ManualSeconds { get; init; } = 6;

    // 地面掉落物標價。
    public bool GroundPrices { get; init; } = true;
    // 滑鼠指著物品時按鍵查價（倉庫、背包、祭祀獎勵、商店…任何有物品說明視窗的地方）。
    public bool HoverPrices { get; init; } = true;
    // POE2 靈魂之井（褻瀆三選一）：標出每個選項的階級與數值範圍。
    public bool Desecration { get; init; } = true;
    public decimal GroundMinimum { get; init; } = 1;
    // "low"：混沌石（POE1）／崇高石（POE2）；"div"：神聖石。
    public string GroundMinimumUnit { get; init; } = "low";
    public int GroundFontSize { get; init; } = 17;

    // 自動讀取的更新率與效能取捨："saver"、"balanced"、"fast"。
    public string Performance { get; init; } = "balanced";

    // POE1 的聯盟；null：目前的一般（非專家）聯盟。League 是 POE2 的。
    public string? LeaguePoe1 { get; init; }

    // 遊戲用戶端語言。"auto"：讀遊戲設定檔。
    public string ClientLanguage { get; init; } = "auto";

    // 診斷模式中的「回報問題」鍵：保存當下畫面與辨識紀錄。
    public string ReportKey { get; init; } = "Ctrl+Alt+P";

    // 自動更新遊戲名稱資料。
    public bool UpdateGameData { get; init; } = true;

    [System.Text.Json.Serialization.JsonIgnore]
    public string? ToldLanguage => ClientLanguage is "auto" or "" ? null : GameLanguage.Known(ClientLanguage);

    public string? LeagueOf(GameId game) => game == GameId.Poe1 ? LeaguePoe1 : League;
}
