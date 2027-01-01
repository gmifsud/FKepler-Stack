using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Kepler.Calls;
using Kepler.Hosting;

namespace Kepler.Interop.Tests;

/// <summary>The .NET client against Java providers: the exit tests of slice S3.</summary>
public sealed class NetToJavaTests(Oracle oracle)
{
    private readonly string _root = $"/net{Guid.NewGuid():N}";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact, Parity("KP-INV-01", "KP-INV-03", "KP-INV-09", "KP-WIRE-01")]
    public async Task The_client_matches_the_expected_results_on_Hessian_1_and_2()
    {
        await using var provider = await oracle.ProviderAsync(_root);
        foreach (var (serial, name) in ((int, string)[])[(1, "default"), (2, "hessian2")])
        {
            await using var node = await NodeAsync(("com.kepler.serial.serialid.serial", name));

            var results = await new ClientTable(node.Get<IOracleService>(), node.Get<GenericClient>()).RunAsync();

            ExpectedResults.Match("net-java", serial, results);
        }
    }

    [Theory, Parity("KP-INV-09")]
    [InlineData("default")]
    [InlineData("hessian2")]
    public async Task A_caller_without_any_contract_gets_an_object_as_its_fields(string serial)
    {
        await using var provider = await oracle.ProviderAsync(_root);
        await using var node = await NodeAsync(kepler => kepler.AddGenericClient(ClientTable.Key), ("com.kepler.serial.serialid.serial", serial));

        var result = await node.Get<GenericClient>().InvokeAsync(ClientTable.Key, "genericSample", [], [], Cancel);

        var order = Assert.IsAssignableFrom<IDictionary<object, object?>>(result);
        Assert.Equal(42L, order["id"]);
        Assert.Equal(19.90m, order["total"]);
        Assert.Equal("PAID", Assert.IsAssignableFrom<IDictionary<object, object?>>(order["state"])["name"]);
        Assert.Equal(["a", "b"], Assert.IsAssignableFrom<IEnumerable<object?>>(order["lines"]));
        Assert.Equal(2, Assert.IsAssignableFrom<IDictionary<object, object?>>(order["qty"])["a"]);
    }

    /// <summary>Both publish the address of a network, and the provider listens on loopback only. So it is on WSL2, where loopback has a second address.</summary>
    [Fact, Parity("KP-REG-15")]
    public async Task A_provider_on_this_machine_is_found_although_it_listens_on_loopback_only()
    {
        var network = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(each => each.OperationalStatus == OperationalStatus.Up
            && each.NetworkInterfaceType != NetworkInterfaceType.Loopback
            && each.GetIPProperties().UnicastAddresses.Any(address => address.Address.AddressFamily == AddressFamily.InterNetwork));
        Assert.SkipWhen(network is null, "This machine has no network but loopback");
        (string, string)[] published = [("com.kepler.host.impl.serverhost.pattern", Regex.Escape(network.Name)), ("com.kepler.host.impl.serverhost.check", "false")];
        await using var provider = await oracle.ProviderAsync(_root, published);
        await using var node = await NodeAsync(published);
        await using var strict = await NodeAsync([.. published, ("com.kepler.connection.impl.defaultconnect.establish_loop", "false"), ("com.kepler.invoker.impl.actualinvoker.timeout", "1000")]);

        Assert.Equal("x", await node.Get<IOracleService>().TextAsync("x", Cancel));
        // So the published address alone does not do
        Assert.Equal(FailureCode.Unavailable, (await Assert.ThrowsAsync<KeplerException>(() => strict.Get<IOracleService>().TextAsync("x", Cancel))).Code);
    }

    [Fact, Parity("KP-RES-03")]
    public async Task An_untagged_call_never_reaches_a_tagged_provider()
    {
        await using var provider = await oracle.ProviderAsync(_root, ("com.kepler.host.host.tag", "canary"));
        await using var node = await NodeAsync(("com.kepler.invoker.impl.actualinvoker.timeout", "1000"));
        var service = node.Get<IOracleService>();

        using (new CallContext { Tag = "canary" }.Use())
        {
            Assert.Equal("x", await service.TextAsync("x", Cancel));
        }

        Assert.Equal(FailureCode.Unavailable, (await Assert.ThrowsAsync<KeplerException>(() => service.TextAsync("x", Cancel))).Code);
    }

    [Fact, Parity("KP-RES-12", "KP-RES-11")]
    public async Task Killing_the_provider_fails_its_calls_at_once_and_another_takes_over()
    {
        await using var node = await NodeAsync();
        var service = node.Get<IOracleService>();
        Task<string>[] calls;
        var killed = new Stopwatch();
        await using (await oracle.ProviderAsync(_root))
        {
            await service.TextAsync("x", Cancel);
            calls = [.. Enumerable.Range(0, 10).Select(_ => service.SlowAsync(60_000, Cancel))];
            await Task.Delay(300, Cancel);
            killed.Start();
        }

        foreach (var call in calls)
        {
            Assert.Equal(FailureCode.ConnectionLost, (await Assert.ThrowsAsync<KeplerException>(() => call)).Code);
        }

        // Includes the end of the process. Java waits for the timeout of 60 seconds
        Assert.InRange(killed.ElapsedMilliseconds, 0, 3000);
        await using var next = await oracle.ProviderAsync(_root);
        Assert.Equal("x", await service.TextAsync("x", Cancel));
    }

    private Task<Node> NodeAsync(params (string Key, string Value)[] settings) => NodeAsync(kepler => kepler.AddClient<IOracleService>(), settings);

    private Task<Node> NodeAsync(Action<KeplerBuilder> register, params (string Key, string Value)[] settings) =>
        Node.StartAsync(oracle, _root, register, settings);
}
