namespace Kepler.Shop;

/// <summary>The names of the services, as the page shows them. Those of .NET instances are also the first argument of their process.</summary>
internal static class Roles
{
    public const string Stock = "stock";
    public const string Prices = "prices";
    public const string Payments = "payments";
    public const string Delivery = "delivery";
}

/// <summary>An instance of a service, whether it runs or not.</summary>
/// <param name="IsDirected">Whether the viewer may kill it and slow it down. What only one instance does would be missing otherwise.</param>
/// <param name="IsNext">Has the stock level of the next version, and runs only in scene 5.</param>
internal sealed record InstanceSpec(string Name, string Service, bool IsJava, bool IsDirected = false, bool IsNext = false)
{
    public static InstanceSpec StockJava { get; } = new("stock-java", Roles.Stock, IsJava: true, IsDirected: true);

    public static InstanceSpec StockNet { get; } = new("stock-net", Roles.Stock, IsJava: false, IsDirected: true);

    public static InstanceSpec PricesJava { get; } = new("prices-java", Roles.Prices, IsJava: true, IsDirected: true);

    public static InstanceSpec PricesNet { get; } = new("prices-net", Roles.Prices, IsJava: false, IsDirected: true);

    public static InstanceSpec PaymentsJava { get; } = new("payments-java", Roles.Payments, IsJava: true);

    public static InstanceSpec DeliveryNet { get; } = new("delivery-net", Roles.Delivery, IsJava: false);

    public static InstanceSpec StockJavaNext { get; } = new("stock-java-next", Roles.Stock, IsJava: true, IsNext: true);

    /// <summary>Those that run unless a scene or the viewer has changed something.</summary>
    public static IReadOnlyList<InstanceSpec> Usual { get; } = [StockJava, StockNet, PricesJava, PricesNet, PaymentsJava, DeliveryNet];
}
