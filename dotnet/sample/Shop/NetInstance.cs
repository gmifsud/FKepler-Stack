using Kepler.Hosting;

namespace Kepler.Shop;

/// <summary>A .NET instance of one service: a process of its own, which the shop starts.</summary>
internal static class NetInstance
{
    private static readonly TimeSpan StopLimit = TimeSpan.FromSeconds(5);

    /// <param name="settings">Settings of Kepler, as <c>--name=value</c>.</param>
    public static async Task RunAsync(string service, string[] settings)
    {
        // From the first moment, because both starting and stopping wait for ZooKeeper, which may be gone as well
        var end = Task.Run(() => Console.OpenStandardInput().CopyTo(Stream.Null));
        _ = end.ContinueWith(_ => Task.Delay(StopLimit), TaskScheduler.Default).Unwrap().ContinueWith(_ => Environment.Exit(1), TaskScheduler.Default);
        var builder = Host.CreateApplicationBuilder(settings);
        // The shop reads standard output
        builder.Logging.ClearProviders().AddConsole(console => console.LogToStandardErrorThreshold = LogLevel.Trace).SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddSingleton<StageState>();
        builder.Services.AddKepler(kepler =>
        {
            kepler.UseZooKeeper().Serve<IStage, Stage>();
            _ = service switch
            {
                Roles.Stock => kepler.Serve<IStock, Stock>(),
                Roles.Prices => kepler.Serve<IPrices, Prices>(),
                _ => kepler.Serve<IDelivery, Delivery>(),
            };
        });
        using var host = builder.Build();
        await host.StartAsync();
        Console.WriteLine("READY");

        // Ends when the shop has stopped this instance, or is gone itself
        await end;
        await host.StopAsync();
    }

    private sealed class StageState
    {
        private int _busy;

        public int Delay { get; set; }

        public int Busy => Volatile.Read(ref _busy);

        public bool HasCouriers { get; set; } = true;

        public async Task WorkAsync()
        {
            Interlocked.Increment(ref _busy);
            try
            {
                await Task.Delay(Delay);
            }
            finally
            {
                Interlocked.Decrement(ref _busy);
            }
        }
    }

    private sealed class Stage(StageState state) : IStage
    {
        public Task SlowAsync(int millis)
        {
            state.Delay = millis;
            return Task.CompletedTask;
        }

        public Task<int> BusyAsync() => Task.FromResult(state.Busy);
    }

    private sealed class Stock(StageState state) : IStock
    {
        public async Task<StockLevel?> LevelAsync(string article)
        {
            await state.WorkAsync();
            return new StockLevel { Article = article, Available = 10 + article.Length };
        }
    }

    private sealed class Prices(StageState state) : IPrices
    {
        public async Task<decimal?> QuoteAsync(string article)
        {
            await state.WorkAsync();
            return 6.00m * article.Length;
        }

        public Task<decimal?> QuoteFastestAsync(string article) => QuoteAsync(article);
    }

    private sealed class Delivery(StageState state) : IDelivery
    {
        public Task BookAsync(string id) => state.HasCouriers ? Task.CompletedTask : throw new NoCourierException("There is no courier today");

        public Task HaveCouriersAsync(bool areThere)
        {
            state.HasCouriers = areThere;
            return Task.CompletedTask;
        }
    }
}
