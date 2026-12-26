using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Kepler.Calls;
using Kepler.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kepler.Interop.Tests;

/// <summary>The exit test of slice P2: what a consumer says if its contract does not fit a Java provider.</summary>
public sealed class ContractDriftTests(Oracle oracle)
{
    /// <summary>Lacks <c>lines</c>, and misspells <c>qty</c>.</summary>
    [KeplerType("oracle.Order")]
    internal sealed class DriftedOrder
    {
        public long Id { get; set; }

        public decimal? Total { get; set; }

        public OrderState? State { get; set; }

        public DateTimeOffset? When { get; set; }

        [KeplerName("qyt")]
        public Dictionary<string, int>? Quantities { get; set; }
    }

    [KeplerService("oracle.OracleService", Version = "1.2.3", Catalog = "cat")]
    internal interface IDrifted
    {
        Task<DriftedOrder> GenericSampleAsync();
    }

    [Theory]
    [InlineData("default")]
    [InlineData("hessian2")]
    public async Task Each_difference_gives_one_warning_and_one_count(string serial)
    {
        var (root, log) = ($"/drift{Guid.NewGuid():N}", new ContractWarnings());
        using var recorder = new TelemetryRecorder(sampling: null);
        await using var provider = await oracle.ProviderAsync(root);
        await using var node = await StartAsync<IDrifted>(root, serial, log, recorder);

        for (var call = 0; call < 3; call++)
        {
            Assert.Equal(42, (await node.Get<IDrifted>().GenericSampleAsync()).Id);
        }

        Assert.Equal(
            [
                "A provider has sent oracle.Order with the field lines, which",
                "A provider has sent oracle.Order with the field qty, which",
                "What a provider has sent as oracle.Order lacks the field qyt, which",
            ],
            log.Warnings.Select(warning => warning[..(warning.IndexOf(", which", StringComparison.Ordinal) + ", which".Length)]).Order(StringComparer.Ordinal));
        var counted = Assert.Single(recorder.Now("kepler.contract.mismatches"));
        Assert.Equal(("oracle.Order", 3), (counted.Tags["kepler.type"], counted.Value));
    }

    /// <summary>With declared exceptions, which bring fields that every Java exception has.</summary>
    [Theory]
    [InlineData("default")]
    [InlineData("hessian2")]
    public async Task A_contract_that_fits_gives_none(string serial)
    {
        var (root, log) = ($"/drift{Guid.NewGuid():N}", new ContractWarnings());
        using var recorder = new TelemetryRecorder(sampling: null);
        await using var provider = await oracle.ProviderAsync(root);
        await using var node = await StartAsync<IOracleService>(root, serial, log, recorder);
        var service = node.Get<IOracleService>();

        await service.GenericSampleAsync();
        await service.OrderAsync(Order.Sample(), ["a"]);
        await Assert.ThrowsAsync<OrderException>(() => service.DeclaredAsync("no"));

        Assert.Empty(log.Warnings);
        Assert.Empty(recorder.Now("kepler.contract.mismatches"));
    }

    private Task<Node> StartAsync<TService>(string root, string serial, ContractWarnings log, TelemetryRecorder recorder) where TService : class =>
        Node.StartAsync(oracle, root, kepler =>
        {
            kepler.AddClient<TService>();
            kepler.Services.AddSingleton<IMeterFactory>(recorder).AddSingleton<ILoggerProvider>(log);
        }, ("com.kepler.serial.serialid.serial", serial));

    /// <summary>The warnings about contracts.</summary>
    private sealed class ContractWarnings : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Warnings { get; } = new();

        public ILogger CreateLogger(string categoryName) => categoryName.EndsWith(".ContractLog", StringComparison.Ordinal) ? this : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Warnings.Enqueue(formatter(state, exception));

        public void Dispose()
        {
        }
    }
}
