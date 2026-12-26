using Kepler.Calls;

namespace Kepler.Interop.Tests;

/// <summary>Java and .NET clients against .NET providers: the exit tests of slice S4.</summary>
public sealed class ToNetTests(Oracle oracle)
{
    private readonly string _root = $"/net{Guid.NewGuid():N}";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact, Parity("KP-SRV-01", "KP-SRV-02", "KP-INV-14", "KP-WIRE-01")]
    public async Task An_unmodified_Java_client_matches_the_expected_results_on_Hessian_1_and_2()
    {
        await using var provider = await ProviderAsync();

        var results = await Task.WhenAll(
            oracle.ClientAsync(_root, [("com.kepler.serial.serialid.serial", "default")], "table"),
            oracle.ClientAsync(_root, [("com.kepler.serial.serialid.serial", "hessian2")], "table"));

        ExpectedResults.Match("java-net", 1, results[0]);
        ExpectedResults.Match("java-net", 2, results[1]);
    }

    [Fact, Parity("KP-INV-10", "KP-SRV-02")]
    public async Task Generic_calls_from_an_unmodified_Java_client_match_the_expected_results()
    {
        await using var provider = await ProviderAsync((JavaToJavaTests.Automatic, "true"));

        var results = await Task.WhenAll(
            oracle.ClientAsync(_root, [("com.kepler.serial.serialid.serial", "default")], "generics"),
            oracle.ClientAsync(_root, [("com.kepler.serial.serialid.serial", "hessian2")], "generics"));

        ExpectedResults.Match("java-net", 1, results[0], "generic.tsv");
        ExpectedResults.Match("java-net", 2, results[1], "generic.tsv");
    }

    [Theory, Parity("KP-SRV-01", "KP-SRV-02", "KP-INV-01")]
    [InlineData(1, "default")]
    [InlineData(2, "hessian2")]
    public async Task The_NET_client_matches_the_expected_results_too(int serial, string name)
    {
        await using var provider = await ProviderAsync();
        await using var client = await Node.StartAsync(oracle, _root, kepler => kepler.AddClient<IOracleService>(), ("com.kepler.serial.serialid.serial", name));

        ExpectedResults.Match("net-net", serial, await new ClientTable(client.Get<IOracleService>(), client.Get<GenericClient>()).RunAsync());
    }

    /// <summary>Three providers replace each other while Java calls them. Java itself loses calls here: it has no drain.</summary>
    [Fact, Parity("KP-SRV-08", "KP-SRV-07")]
    public async Task A_rolling_stop_under_load_fails_no_call_from_Java()
    {
        var provider = await ProviderAsync();
        await using var client = oracle.StartClient(_root, [], "load", "16", "12");
        await client.LineAsync("READY", TimeSpan.FromSeconds(60));

        for (var round = 0; round < 3; round++)
        {
            var next = await ProviderAsync();
            // For Java to find it and connect
            await Task.Delay(1500, Cancel);
            await provider.StopAsync();
            provider = next;
        }

        var lines = await client.CompletedAsync(TimeSpan.FromMinutes(1));
        await provider.DisposeAsync();
        var load = Assert.Single(lines, line => line.StartsWith("LOAD ", StringComparison.Ordinal));
        Assert.True(load.EndsWith(" failures=0", StringComparison.Ordinal), string.Join('\n', lines));
        Assert.DoesNotContain("calls=0 ", load, StringComparison.Ordinal);
    }

    [Theory, Parity("KP-SEC-01", "KP-SEC-02")]
    [InlineData("s3cret", true)]
    [InlineData("wrong", false)]
    public async Task Java_clients_authenticate_with_both_tokens(string secret, bool succeeds)
    {
        const string AccessTokens = "com.kepler.token.impl.accesstokencontext.";
        const string ConnectTokens = "com.kepler.token.impl.connecttokencontext.enabled";
        await using var provider = await ProviderAsync(
            (AccessTokens + "enabled", "true"), (AccessTokens + "token_profile", "s3cret"), (ConnectTokens, "true"), ("com.kepler.host.host.token_publish", "true"));

        await using var client = oracle.StartClient(
            _root, [("com.kepler.header.headers.enabled", "true"), (AccessTokens + "enabled", "true"), (AccessTokens + "token_profile", secret), (ConnectTokens, "true")], "once");

        var line = await client.LineAsync("ONCE ", TimeSpan.FromSeconds(60));
        Assert.Equal(succeeds ? "hi" : "com.kepler.KeplerRemoteException: A credential is missing or wrong", line);
    }

    [Fact, Parity("KP-INV-15")]
    public async Task A_Java_client_learns_which_rules_its_arguments_break()
    {
        await using var provider = await Node.StartAsync(oracle, _root, kepler => kepler.Serve<IOracleService, OracleService>().AddValidation());

        await using var client = oracle.StartClient(_root, [], "once");

        Assert.Equal("com.kepler.KeplerValidateException: [value=is too short]", await client.LineAsync("ONCE ", TimeSpan.FromSeconds(60)));
    }

    private Task<Node> ProviderAsync(params (string Key, string Value)[] settings) =>
        Node.StartAsync(oracle, _root, kepler => kepler.Serve<IOracleService, OracleService>(), settings);
}
