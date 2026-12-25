using System.Collections.Concurrent;
using System.Diagnostics;
using Kepler.Calls;
using Kepler.Compensation;
using Kepler.Configuration;
using Kepler.Contracts;
using Kepler.Hosting;
using Kepler.Registry;
using Kepler.Transport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kepler.Core.Tests;

/// <summary>Compensation in a node as an application builds it.</summary>
public sealed class CompensationNodeTests : IAsyncDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("kepler-").FullName;
    private readonly List<ServiceProvider> _nodes = [];
    private readonly Memory _memory = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Records => Path.Combine(_root, "records");

    public sealed record Payment(string Account, decimal Amount);

    private sealed class Memory : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<(Payment Payment, CompensationContext Context, IReadOnlyDictionary<string, string?> Headers, int Scope)> Undone { get; } = new();

        public ConcurrentQueue<string> Log { get; } = new();

        public bool IsDown { get; set; }

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Log.Enqueue($"{logLevel} {formatter(state, exception)}");

        public void Dispose()
        {
        }
    }

    private sealed class Scoped
    {
        private static int _last;

        public int Number { get; } = Interlocked.Increment(ref _last);
    }

    private sealed class CancelPayment(Memory memory, Scoped scope) : ICompensation<Payment>
    {
        public Task CompensateAsync(Payment arguments, CompensationContext context, CancellationToken cancellationToken)
        {
            if (memory.IsDown)
            {
                throw new InvalidOperationException("down");
            }

            memory.Undone.Enqueue((arguments, context, CallContext.Current.Headers, scope.Number));
            return Task.CompletedTask;
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var each in _nodes)
        {
            await each.DisposeAsync();
        }

        Directory.Delete(_root, recursive: true);
    }

    [Fact, Parity("KP-TXN-01"), Parity("KP-TXN-02")]
    public async Task A_step_is_undone_by_the_node_or_by_the_next_one()
    {
        _memory.IsDown = true;
        var node = await StartAsync();
        var step = node.GetRequiredService<Undoable<Payment, CancelPayment>>();
        string? id = null;
        Assert.Equal(3, await step.RunAsync(new("good", 1.10m), (_, _) => Task.FromResult(3), Token));
        await step.RunAsync(new("good", 1.10m), (_, _) => Task.CompletedTask, Token);
        using (new CallContext { Headers = CallContext.Empty.Headers.Add("tenant", "7").Add("own.token", "s3cret").Add(KeplerKeys.HostToken.Name, "t0ken") }.Use())
        {
            await Assert.ThrowsAsync<TimeoutException>(() => step.RunAsync(new("bad", 2.20m), (given, _) =>
            {
                id = given;
                // S9b-7
                var file = Assert.Single(Directory.GetFiles(Records, "*.json"));
                Assert.Contains("tenant", File.ReadAllText(file), StringComparison.Ordinal);
                Assert.DoesNotContain("s3cret", File.ReadAllText(file), StringComparison.Ordinal);
                Assert.DoesNotContain("t0ken", File.ReadAllText(file), StringComparison.Ordinal);
                throw new TimeoutException();
            }, Token));
        }

        await UntilAsync(() => _memory.Log.Any(line => line.StartsWith("Warning Cannot undo step", StringComparison.Ordinal)));
        await StopAsync(node);
        _memory.IsDown = false;

        var next = await StartAsync();
        await UntilAsync(() => Directory.GetFiles(Records, "*.json").Length == 0);

        var (payment, context, headers, _) = Assert.Single(_memory.Undone);
        Assert.Equal((new Payment("bad", 2.20m), new CompensationContext(id!, CompensationReason.ProcessEnded)), (payment, context));
        Assert.Equal("7", Assert.Single(headers).Value);
        // What a step worked on can be secret
        Assert.DoesNotContain(_memory.Log, line => line.Contains("bad", StringComparison.Ordinal));
        await StopAsync(next);
    }

    [Fact]
    public async Task Each_attempt_has_a_scope_of_its_own()
    {
        var node = await StartAsync();
        var step = node.GetRequiredService<Undoable<Payment, CancelPayment>>();
        for (var i = 0; i < 2; i++)
        {
            await Assert.ThrowsAsync<TimeoutException>(() => step.RunAsync(new("bad", i), (_, _) => throw new TimeoutException(), Token));
        }

        await UntilAsync(() => _memory.Undone.Count == 2);
        Assert.Equal(2, _memory.Undone.Select(each => each.Scope).Distinct().Count());
    }

    [Fact]
    public async Task It_starts_after_the_services_and_stops_before_them()
    {
        var node = await StartAsync();

        Assert.Equal(["KeplerNode", "CompensationNode"], node.GetServices<IHostedService>().Select(service => service.GetType().Name));
    }

    /// <summary>D18.</summary>
    [Fact]
    public async Task Switched_off_the_node_starts_without_a_directory_and_a_step_fails()
    {
        var node = await StartAsync((KeplerKeys.CompensationEnabled.Name, "false"), (KeplerKeys.CompensationDirectory.Name, ""));

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => node.GetRequiredService<Undoable<Payment, CancelPayment>>().RunAsync(new("a", 1), (_, _) => Task.CompletedTask, Token));

        Assert.Contains(KeplerKeys.CompensationEnabled.Name, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Switched_on_without_a_directory_the_node_does_not_start() =>
        Assert.Equal(KeplerKeys.CompensationDirectory.Name, (await Assert.ThrowsAsync<InvalidSettingException>(() => StartAsync((KeplerKeys.CompensationDirectory.Name, "")))).Key);

    [Fact]
    public async Task A_second_node_with_the_same_directory_does_not_start()
    {
        await StartAsync();

        await Assert.ThrowsAsync<IOException>(() => StartAsync());
    }

    [Fact]
    public void A_name_belongs_to_one_compensation_and_a_compensation_has_one_name()
    {
        using var twice = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
            .AddKepler(kepler => kepler.AddCompensation<Payment, CancelPayment>("a").AddCompensation<string, CancelText>("a")).BuildServiceProvider();

        Assert.Throws<ContractException>(twice.GetRequiredService<Compensator>);
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddKepler(kepler => kepler.AddCompensation<Payment, CancelPayment>("a").AddCompensation<Payment, CancelPayment>("b")));
    }

    private sealed class CancelText : ICompensation<string>
    {
        public Task CompensateAsync(string arguments, CompensationContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var started = Stopwatch.StartNew(); !condition();)
        {
            Assert.InRange(started.Elapsed.TotalSeconds, 0, 10);
            await Task.Delay(5, Token);
        }
    }

    private static async Task StopAsync(ServiceProvider node)
    {
        foreach (var service in node.GetServices<IHostedService>().Reverse())
        {
            await service.StopAsync(Token);
        }

        await node.DisposeAsync();
    }

    private async Task<ServiceProvider> StartAsync(params (string Key, string Value)[] settings)
    {
        var transport = new MemoryTransport();
        var all = new Dictionary<string, string?>
        {
            [KeplerKeys.AddressCheck.Name] = "false",
            [KeplerKeys.CompensationEnabled.Name] = "true",
            [KeplerKeys.CompensationInterval.Name] = "10",
            [KeplerKeys.CompensationDirectory.Name] = Records,
            [KeplerKeys.AccessTokenHeader.Name] = "own.token",
        };
        foreach (var (key, value) in settings)
        {
            all[key] = value;
        }

        var node = new ServiceCollection().AddLogging(logging => logging.AddProvider(_memory)).AddSingleton(_memory).AddScoped<Scoped>()
            .AddSingleton<IServiceRegistry>(new InMemoryRegistry(new InMemoryRegistry.Store())).AddSingleton<IChannelFactory>(transport).AddSingleton<IChannelListenerFactory>(transport)
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(all).Build())
            .AddKepler(kepler => kepler.AddCompensation<Payment, CancelPayment>("cancel-payment"))
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        _nodes.Add(node);
        foreach (var service in node.GetServices<IHostedService>())
        {
            await service.StartAsync(Token);
        }

        return node;
    }
}
