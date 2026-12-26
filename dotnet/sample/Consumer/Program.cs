using Kepler;
using Kepler.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddKepler(kepler => kepler.UseZooKeeper().AddClient<IOrders>());

using var host = builder.Build();
await host.StartAsync();

var order = await host.Services.GetRequiredService<IOrders>().GetSampleAsync();
Console.WriteLine($"ORDER {order.Id} {order.Total} {order.State}");

await host.StopAsync();

/// <summary>The part of the Java interface that this application uses.</summary>
[KeplerService("oracle.OracleService", Version = "1.2.3", Catalog = "cat")]
internal interface IOrders
{
    [KeplerName("genericSample")]
    Task<Order> GetSampleAsync();
}

[KeplerType("oracle.Order")]
internal sealed class Order
{
    public long Id { get; set; }

    public decimal? Total { get; set; }

    public OrderState? State { get; set; }
}

[KeplerType("oracle.Order$State")]
internal enum OrderState
{
    [KeplerName("NEW")]
    New,

    [KeplerName("PAID")]
    Paid,
}
