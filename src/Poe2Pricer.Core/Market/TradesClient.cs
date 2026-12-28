using System.Net;
using System.Text.Json;
using PoeTw.Core.Market;

namespace Poe2Pricer.Core.Market;

// The hourly record of the game's currency exchange, as GGG publishes it for everyone (no
// account, no key): https://web.poecdn.com/api/currency-exchange[/poe2]/<hour>. An hour that is
// over never changes, so each is asked for once and kept in memory; the current one is not
// published until it ends. Whatever goes wrong here leaves poe.ninja's prices in use.
public sealed class TradesClient : IDisposable
{
    private const int Hours = 3;

    // The items' names by the ids the record uses (NameData.Ids of the game); set at the start.
    public static Func<GameId, IReadOnlyDictionary<string, (string English, string Art)>>? Names { get; set; }

    private readonly HttpClient client;
    private readonly GameId game;
    private readonly TimeSpan spacing;
    private readonly Dictionary<(string League, long Hour), ExchangeTrades.Hour> kept = [];
    private readonly Dictionary<long, DateTimeOffset> missing = [];

    public TradesClient(GameId game, HttpMessageHandler? handler = null, TimeSpan? spacing = null)
    {
        this.game = game;
        this.spacing = spacing ?? Tuning.Control.RequestSpacing;
        if (handler is null)
        {
            var own = Connecting.Handler();
            own.AutomaticDecompression = DecompressionMethods.All; // 4 MB as it is, 0.2 MB compressed
            handler = own;
        }
        client = new HttpClient(handler) { BaseAddress = new Uri("https://web.poecdn.com"), Timeout = Tuning.Control.RequestTimeout, MaxResponseContentBufferSize = Tuning.Control.ResponseLimit };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.UserAgent);
    }

    // null: nothing to be had for this league now.
    public async Task<ExchangeTrades?> TradesAsync(string league, DateTimeOffset now, CancellationToken token = default)
    {
        if (Names?.Invoke(game) is not { Count: > 0 } names)
            return null;
        long current = now.ToUnixTimeSeconds() / 3600 * 3600;
        foreach (var old in kept.Keys.Where(k => k.League != league || k.Hour < current - 24 * 3600).ToArray())
            kept.Remove(old);
        // All hours together within one request's time-out: a host that does not answer must not hold up the rest.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(Tuning.Control.RequestTimeout);
        var hours = new List<ExchangeTrades.Hour>();
        // The newest first; one hour further back when the last one is not published yet.
        for (int back = 1; back <= Hours + 1 && hours.Count < Hours; back++)
            if (await HourAsync(league, current - back * 3600, now, limit.Token) is { Count: > 0 } hour)
                hours.Insert(0, hour);
        token.ThrowIfCancellationRequested();
        var trades = new ExchangeTrades(game, hours, names);
        return trades.LowPerDivine > 0 ? trades : null;
    }

    private async Task<ExchangeTrades.Hour?> HourAsync(string league, long at, DateTimeOffset now, CancellationToken token)
    {
        if (kept.TryGetValue((league, at), out var known))
            return known;
        if (missing.TryGetValue(at, out var asked) && now - asked < Tuning.Control.PricesMaxAge)
            return null;
        try
        {
            await Task.Delay(spacing, token);
            using var answer = await client.GetAsync($"/api/currency-exchange/{(game == GameId.Poe2 ? "poe2/" : "")}{at}", token);
            answer.EnsureSuccessStatusCode();
            await using var body = await answer.Content.ReadAsStreamAsync(token);
            // The prices of an hour are those at its end.
            var hour = ExchangeTrades.Read(body, league, DateTimeOffset.FromUnixTimeSeconds(at + 3600));
            if (hour.Count > 0)
                return kept[(league, at)] = hour;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or IOException or FormatException) { }
        missing[at] = now;
        return null;
    }

    public void Dispose() => client.Dispose();
}
