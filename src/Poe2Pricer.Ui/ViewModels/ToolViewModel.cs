using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Poe2Pricer.Core;
using Poe2Pricer.Core.Market;

namespace Poe2Pricer.Ui.ViewModels;

// 下拉選單的一項；文字隨介面語言改變。
public sealed record Choice(string Value, string Key, object?[]? Args = null)
{
    public string Text => Texts.Get(Key, Args ?? []);
    public override string ToString() => Text;
    // 清單每次重建；同一個值就是同一個選項（Args 是陣列，預設的比較會認為不同，下拉選單就空白）。
    public bool Equals(Choice? other) => other?.Value == Value;
    public override int GetHashCode() => Value.GetHashCode();
}

// 主頁：目前遊戲的狀態、讀取方式、地面標價、診斷、資料與設定檔。
// 這一頁的每個選項改了就生效並存檔，不需要按「儲存」。
public sealed class ToolViewModel : ObservableObject
{
    private readonly SettingsViewModel store;
    private readonly Action<StatusMessage> report;
    private Settings settings;
    private string minimum;
    private bool minimumInvalid, running;
    private string state = "", diagnosis = "";
    private string[] leaguesPoe1 = [];

    // write：測試用，取代寫入 settings.json。
    public ToolViewModel(Settings settings, SettingsViewModel store, Action<StatusMessage> report, Action<Settings>? write = null)
    {
        (this.settings, this.store, this.report) = (settings, store, report);
        this.write = write;
        minimum = Shown(settings.GroundMinimum);
        store.Saved += s => this.settings = s;
        DiagnosisCommand = new RelayCommand(() => Act?.Invoke(running ? "diagnosis-stop" : "diagnosis-start"));
        ActCommand = new RelayCommand<string>(what => Act?.Invoke(what!));
        Texts.Changed += () =>
        {
            foreach (var name in new[] { nameof(Seconds), nameof(Sizes), nameof(Units), nameof(Performances), nameof(Languages), nameof(LeaguesPoe1), nameof(DiagnosisButton) })
                OnPropertyChanged(name);
            foreach (var name in new[] { nameof(SecondsChosen), nameof(SizeChosen), nameof(UnitChosen), nameof(PerformanceChosen), nameof(LanguageChosen), nameof(LeaguePoe1) })
                OnPropertyChanged(name);
        };
    }

    private readonly Action<Settings>? write;

    // 按鈕要做的事，由程式執行：diagnosis-start、diagnosis-stop、diagnosis-folder、diagnosis-clear、
    // data-update、data-rollback、settings-backup、settings-restore、settings-reset。
    public event Action<string>? Act;
    public IRelayCommand DiagnosisCommand { get; }
    public IRelayCommand<string> ActCommand { get; }

    private void Set(Func<Settings, Settings> change, string property)
    {
        if (change(settings) == settings)
            return;
        if (store.Change(change, write))
            report(StatusMessage.Ok(Texts.Get("Saved")));
        OnPropertyChanged(property);
    }

    // 目前的遊戲、聯盟、價格時間、名稱資料版本（程式定時更新）。
    public string State { get => state; set => SetProperty(ref state, value); }

    public bool ByKey { get => !settings.AutomaticReading; set => Reading(!value); }
    public bool Automatic { get => settings.AutomaticReading; set => Reading(value); }

    // 開啟自動讀取前先說明官方規範與風險；取消就維持按鍵讀取。
    public Func<bool>? AskAutomatic { get; set; }

    private void Reading(bool automatic)
    {
        if (automatic != settings.AutomaticReading && (!automatic || AskAutomatic?.Invoke() != false))
            Set(s => s with { AutomaticReading = automatic }, nameof(Automatic));
        OnPropertyChanged(nameof(ByKey));
        OnPropertyChanged(nameof(Automatic));
    }

    public bool GroundPrices { get => settings.GroundPrices; set => Set(s => s with { GroundPrices = value }, nameof(GroundPrices)); }
    public bool HoverPrices { get => settings.HoverPrices; set => Set(s => s with { HoverPrices = value }, nameof(HoverPrices)); }
    public bool Desecration { get => settings.Desecration; set => Set(s => s with { Desecration = value }, nameof(Desecration)); }
    public bool UpdateGameData { get => settings.UpdateGameData; set => Set(s => s with { UpdateGameData = value }, nameof(UpdateGameData)); }

    public string Minimum
    {
        get => minimum;
        set
        {
            if (!SetProperty(ref minimum, value))
                return;
            MinimumInvalid = !Numbers.TryParse(value, out decimal number) || number < 0;
            if (!MinimumInvalid)
                Set(s => s with { GroundMinimum = number }, nameof(Minimum));
        }
    }

    public bool MinimumInvalid { get => minimumInvalid; private set => SetProperty(ref minimumInvalid, value); }

    private static string Shown(decimal number) => number.ToString(CultureInfo.InvariantCulture).Replace(".", Texts.DecimalSeparator);

    public IReadOnlyList<Choice> Seconds => [.. new[] { 3, 4, 6, 8, 10, 15, 30 }.Select(n => new Choice(n.ToString(CultureInfo.InvariantCulture), "ToolSeconds", [n]))];
    public Choice? SecondsChosen
    {
        get => Seconds.FirstOrDefault(c => c.Value == settings.ManualSeconds.ToString(CultureInfo.InvariantCulture));
        set { if (value is not null) Set(s => s with { ManualSeconds = double.Parse(value.Value, CultureInfo.InvariantCulture) }, nameof(SecondsChosen)); }
    }

    public IReadOnlyList<Choice> Sizes => [.. new[] { 13, 15, 17, 19, 22, 26 }.Select(n => new Choice(n.ToString(CultureInfo.InvariantCulture), "ToolSize", [n]))];
    public Choice? SizeChosen
    {
        get => Sizes.FirstOrDefault(c => c.Value == settings.GroundFontSize.ToString(CultureInfo.InvariantCulture));
        set { if (value is not null) Set(s => s with { GroundFontSize = int.Parse(value.Value, CultureInfo.InvariantCulture) }, nameof(SizeChosen)); }
    }

    public IReadOnlyList<Choice> Units => [new("low", "ToolUnitLow"), new("div", "ToolUnitDivine")];
    public Choice? UnitChosen
    {
        get => Units.FirstOrDefault(c => c.Value == settings.GroundMinimumUnit);
        set { if (value is not null) Set(s => s with { GroundMinimumUnit = value.Value }, nameof(UnitChosen)); }
    }

    public IReadOnlyList<Choice> Performances => [new("saver", "ToolSaver"), new("balanced", "ToolBalanced"), new("fast", "ToolFast")];
    public Choice? PerformanceChosen
    {
        get => Performances.FirstOrDefault(c => c.Value == settings.Performance);
        set { if (value is not null) Set(s => s with { Performance = value.Value }, nameof(PerformanceChosen)); }
    }

    public IReadOnlyList<Choice> Languages => [new("auto", "ToolLanguageAuto"), new(GameLanguage.Chinese, "ToolLanguageChinese"), new(GameLanguage.English, "ToolLanguageEnglish"), new(GameLanguage.German, "ToolLanguageGerman")];
    public Choice? LanguageChosen
    {
        get => Languages.FirstOrDefault(c => c.Value == settings.ClientLanguage);
        set { if (value is not null) Set(s => s with { ClientLanguage = value.Value }, nameof(LanguageChosen)); }
    }

    // POE1 的聯盟（POE2 的在「設定」頁）。
    public IReadOnlyList<LeagueChoice> LeaguesPoe1 =>
    [
        new(null, leaguesPoe1.Length > 0 ? Texts.Get("LeagueAuto", NinjaClient.DefaultLeague(leaguesPoe1)) : Texts.Get("LeagueAutoCurrent")),
        .. leaguesPoe1.Append(settings.LeaguePoe1).OfType<string>().Distinct().Select(l => new LeagueChoice(l, l)),
    ];
    public LeagueChoice? LeaguePoe1
    {
        get => LeaguesPoe1.FirstOrDefault(l => l.Value == settings.LeaguePoe1);
        set { if (value is not null) Set(s => s with { LeaguePoe1 = value.Value }, nameof(LeaguePoe1)); }
    }

    public void SetLeaguesPoe1(string[] names)
    {
        leaguesPoe1 = names;
        OnPropertyChanged(nameof(LeaguesPoe1));
        OnPropertyChanged(nameof(LeaguePoe1));
    }

    // 診斷進行中：按鈕變成「停止並匯出」。
    public bool Diagnosing
    {
        get => running;
        set
        {
            SetProperty(ref running, value);
            OnPropertyChanged(nameof(DiagnosisButton));
        }
    }
    public string DiagnosisButton => Texts.Get(running ? "ToolDiagnosisStop" : "ToolDiagnosisStart");
    public string Diagnosis { get => diagnosis; set => SetProperty(ref diagnosis, value); }
}
