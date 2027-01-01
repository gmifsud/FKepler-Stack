using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Kepler.Contracts;
using Kepler.Hosting;
using Kepler.Shop;
using Kepler.Shop.Estate;
using Kepler.Transport;
using Microsoft.AspNetCore.Connections;

const int UsualPort = 5080;

if (args is [Roles.Stock or Roles.Prices or Roles.Delivery, .. var settings])
{
    await NetInstance.RunAsync(args[0], settings);
    return 0;
}

try
{
    await RunShopAsync(args switch
    {
        [] => UsualPort,
        ["--port", var text] when ushort.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) => port,
        _ => throw new ShopException("Usage: dotnet run --project sample/Shop [-- --port <number>]. 0 is any free port."),
    });
    return 0;
}
catch (ShopException problem)
{
    Console.Error.WriteLine(problem.Message);
    return 1;
}

static async Task RunShopAsync(int port)
{
    var jdk = Jdk.At(Environment.GetEnvironmentVariable("JAVA_HOME"));
    // From the first moment, so that whatever has been started ends in order
    using var ends = new CancellationTokenSource();
    void End(PosixSignalContext signal)
    {
        signal.Cancel = true;
        ends.Cancel();
    }

    using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, End);
    using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, End);
    using var hangUp = PosixSignalRegistration.Create(PosixSignal.SIGHUP, End);
    try
    {
        var build = await JavaBuild.RunAsync(jdk, ends.Token);
        using var zooKeeper = await ZooKeeperProcess.StartAsync(jdk, build, ends.Token);
        var undo = Directory.CreateTempSubdirectory("kepler-shop-undo");
        try
        {
            await using var app = Create(port, jdk, build, zooKeeper, undo.FullName);
            await PlayAsync(app, port, ends.Token);
        }
        finally
        {
            undo.Delete(recursive: true);
        }
    }
    catch (OperationCanceledException) when (ends.IsCancellationRequested)
    {
        // Somebody has closed it
    }
}

static WebApplication Create(int port, Jdk jdk, JavaBuild build, ZooKeeperProcess zooKeeper, string undo)
{
    var builder = WebApplication.CreateSlimBuilder();
    builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, port));
    // If it cannot start, the shop says why itself
    builder.Logging.SetMinimumLevel(LogLevel.Warning).AddFilter("Microsoft.Extensions.Hosting.Internal.Host", LogLevel.None);
    builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>(Instances.Settings(zooKeeper.Address).Select(each => KeyValuePair.Create(each.Key, (string?)each.Value)))
    {
        ["com.kepler.ack.impl.ackfuture.timeout"] = "5000",
        ["com.kepler.invoker.impl.competeinvoker.actived"] = "true",
        ["com.kepler.transaction.impl.defaulttransaction.actived"] = "true",
        // For a real shop, a directory that outlasts the machine. Here, the payments are gone with the process, too
        ["com.kepler.transaction.impl.filepersistent.dir"] = undo,
    });
    builder.Services.AddSingleton(jdk).AddSingleton(build).AddSingleton(zooKeeper)
        .AddSingleton<Journal>().AddSingleton<CallWatch>().AddSingleton<Instances>().AddSingleton<Traffic>().AddSingleton<Scenes>()
        .AddSingleton<IContractObserver, MismatchWatch>()
        .AddSingleton<IChannelFactory, LoopbackChannels>()
        .AddKepler(kepler => kepler.UseZooKeeper()
            .AddClient<IStock>().AddClient<IPrices>().AddClient<IPayments>().AddClient<IDelivery>().AddClient<IStage>()
            .AddCompensation<Order, ReturnPayment>("return-payment"));
    var app = builder.Build();
    Web.Map(app, zooKeeper);
    return app;
}

static async Task PlayAsync(WebApplication app, int port, CancellationToken cancellationToken)
{
    try
    {
        await app.StartAsync(cancellationToken);
    }
    catch (Exception failure) when (failure is IOException { InnerException: AddressInUseException } or SocketException)
    {
        throw new ShopException($"Port {port} is in use, or not allowed. Choose another one: dotnet run --project sample/Shop -- --port <number>", failure);
    }

    using var stop = cancellationToken.Register(app.Lifetime.StopApplication);
    using var watch = app.Services.GetRequiredService<CallWatch>();
    using var instances = app.Services.GetRequiredService<Instances>();
    var journal = app.Services.GetRequiredService<Journal>();
    _ = app.Services.GetRequiredService<ZooKeeperProcess>().Ended.ContinueWith(
        _ => journal.Say("ZooKeeper has ended by itself. The instances that run go on, but no other can join. Start the shop again."), TaskScheduler.Default);
    Console.WriteLine("Starting the instances.");
    await app.Services.GetRequiredService<Scenes>().ResetAsync();
    Console.WriteLine($"The shop is open: {app.Urls.Single()}");
    try
    {
        await app.Services.GetRequiredService<Traffic>().RunAsync(app.Lifetime.ApplicationStopping);
    }
    finally
    {
        await app.StopAsync(CancellationToken.None);
    }
}
