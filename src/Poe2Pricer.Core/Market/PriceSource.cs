using System.Text.Json.Nodes;

namespace Poe2Pricer.Core.Market;

// Prices as the overlay control sees them. Adapters: NinjaPrices (poe.ninja) and FrozenPrices
// (the golden-master check and tests). Step 6.5 replaces the poe.ninja side.
public interface IPrices
{
    // The book to price with; the very first load takes ~20 s. Faults: poe.ninja error.
    Task<PriceBook> GetAsync();

    // The book that is there now, null while the first load runs.
    PriceBook? Ready { get; }
}

// Prices that are there are used at once; a stale set is refreshed in the background and
// shows with the next check. Only the very first load is waited for (it takes ~20 s:
// 23 categories, one request per second). One load at a time: another league cancels the
// running load, and until its prices are there none are given out — better none than the
// wrong league's. "Neu laden" asks poe.ninja again even within MaxAge; the
// old prices stay until the new ones are there. Whoever waits for prices (the overlay) is not
// cancelled by a reload or another league: the wait ends with the next load that succeeds for
// the league then chosen, or with its error (code review).
public sealed class NinjaPrices : IPrices, IDisposable
{
    private readonly Dictionary<GameId, NinjaClient> clients;
    private GameId game;
    private readonly Lock gate = new(); // the overlay control and the app window both ask
    private string? league;
    private Task<PriceBook>? loading;
    private CancellationTokenSource? cancel;
    private TaskCompletionSource<PriceBook>? waiting; // callers while there are no prices
    // The league "current" stands for is being asked (one request) while there are prices already.
    private TaskCompletionSource? asking;
    private static readonly TimeSpan AskingWait = TimeSpan.FromSeconds(3);
    private DateTimeOffset loadedAt;
    private volatile PriceBook? current;

    private readonly TimeSpan retryPause, maxAge;

    public NinjaPrices(Settings settings, NinjaClient? client = null, TimeSpan? retryPause = null, TimeSpan? maxAge = null)
    {
        game = GameId.Poe2;
        league = settings.LeagueOf(game);
        clients = new() { [GameId.Poe2] = client ?? new NinjaClient(), [GameId.Poe1] = new NinjaClient(game: GameId.Poe1) };
        this.maxAge = maxAge ?? NinjaClient.MaxAge;
        this.retryPause = retryPause ?? Tuning.Control.PricesRetryPause;
    }

    // A refresh in the background failed; the old prices stay in use.
    public event Action<Exception>? Failed;

    public PriceBook? Ready => current;

    public GameId Game => game;

    // true: another league or the other game, its prices are being loaded now.
    public bool Apply(Settings s, GameId? played = null)
    {
        lock (gate)
        {
            var next = played ?? game;
            if (next == game && s.LeagueOf(next) == league)
                return false;
            game = next;
            league = s.LeagueOf(next);
            current = null;
            Start(fresh: false, background: false);
            return true;
        }
    }

    public Task<PriceBook> GetAsync()
    {
        lock (gate)
        {
            if (current is { } book)
            {
                if (DateTimeOffset.UtcNow - loadedAt > maxAge && loading is not { IsCompleted: false })
                    Start(fresh: false, background: true);
                // A new league may have begun since: its name is waited for, the prices of the old
                // one would look right and be wrong. Without an answer the known prices stand.
                return asking is { Task.IsCompleted: false } name ? NamedAsync(name.Task) : Task.FromResult(book);
            }
            // A load that failed is not tried again at once: without a network every look of
            // the automatic scan would start one, a request and an error line each second.
            // Until the pause is over the callers get the error of the last one.
            if (loading is { IsFaulted: true } failed && DateTimeOffset.UtcNow - loadedAt < retryPause)
                return Task.FromException<PriceBook>(failed.Exception!.GetBaseException());
            if (loading is null || loading.IsCompleted)
                Start(fresh: false, background: false);
            waiting ??= new TaskCompletionSource<PriceBook>(TaskCreationOptions.RunContinuationsAsynchronously);
            return waiting.Task;
        }
    }

    private async Task<PriceBook> NamedAsync(Task name)
    {
        await Task.WhenAny(name, Task.Delay(AskingWait));
        Task<PriceBook> next;
        lock (gate)
        {
            if (current is { } book)
                return book;
            // Failed already: nobody would end the wait any more.
            next = loading is { IsFaulted: true } failed ? failed : (waiting ??= new TaskCompletionSource<PriceBook>(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
        return await next;
    }

    // The load itself (for the status line): cancelled when replaced.
    public Task<PriceBook> ReloadAsync()
    {
        lock (gate)
            return Start(fresh: true, background: false);
    }

    // Under the gate. A load still running is cancelled: only one at a time.
    private Task<PriceBook> Start(bool fresh, bool background)
    {
        cancel?.Cancel();
        var source = new CancellationTokenSource();
        cancel = source;
        var token = source.Token;
        var wanted = league;
        var ninja = clients[game];
        loadedAt = DateTimeOffset.UtcNow;
        asking?.TrySetResult();
        var asked = asking = wanted is null && current is not null ? new(TaskCreationOptions.RunContinuationsAsynchronously) : null;
        var task = Task.Run(
            async () =>
            {
                var name = wanted;
                try
                {
                    name ??= NinjaClient.DefaultLeague(await ninja.LeaguesAsync(token));
                    lock (gate)
                        if (!token.IsCancellationRequested && current is { } old && old.League != name)
                            current = null; // another league: better no prices than the old one's
                }
                finally
                {
                    asked?.TrySetResult();
                }
                var book = await ninja.PricesAsync(name, token, fresh);
                lock (gate)
                {
                    token.ThrowIfCancellationRequested();
                    current = book;
                    waiting?.TrySetResult(book);
                    waiting = null;
                }
                return book;
            },
            token
        );
        _ = task.ContinueWith(
            t =>
            {
                var error = t.Exception!.GetBaseException();
                lock (gate)
                {
                    if (!ReferenceEquals(loading, t))
                        return; // replaced meanwhile
                    loadedAt = DateTimeOffset.UtcNow; // the pause before the next try counts from the failure
                    waiting?.TrySetException(error);
                    waiting = null;
                }
                if (background)
                    Failed?.Invoke(error);
            },
            TaskContinuationOptions.OnlyOnFaulted
        );
        loading = task;
        return task;
    }

    public void Dispose()
    {
        cancel?.Cancel();
        foreach (var client in clients.Values)
            client.Dispose();
    }
}

// The poe.ninja cache files as NinjaClient wrote them, read once without any request
// (work/golden-fixtures/ninja/<league>/<category>.json).
public sealed class FrozenPrices : IPrices
{
    public FrozenPrices(string fixtures)
    {
        var league = Directory.GetDirectories(Path.Combine(fixtures, "ninja")).Single();
        var book = new PriceBook(Path.GetFileName(league));
        JsonNode Body(string type) =>
            JsonNode.Parse(JsonNode.Parse(File.ReadAllText(Path.Combine(league, type + ".json")))!["Body"]!.GetValue<string>())!;
        foreach (var type in NinjaClient.ExchangeTypes)
            book.AddExchange(Body(type), type);
        foreach (var type in NinjaClient.UniqueTypes)
            book.AddUniques(Body(type), type);
        Ready = book;
    }

    public PriceBook Ready { get; }

    PriceBook? IPrices.Ready => Ready;

    public Task<PriceBook> GetAsync() => Task.FromResult(Ready);
}
