namespace Kepler.Shop;

/// <summary>Served by Java and by .NET. Reading, so Kepler may ask again if an instance is lost during the call.</summary>
[KeplerService("shop.Stock", Version = "1.0.0")]
public interface IStock
{
    [KeplerIdempotent]
    Task<StockLevel?> LevelAsync(string article);
}

/// <summary>What the shop knows of the Java class. The next version of that has one more field.</summary>
[KeplerType("shop.StockLevel")]
public sealed class StockLevel
{
    public string? Article { get; set; }

    public int Available { get; set; }
}

[KeplerService("shop.Prices", Version = "1.0.0")]
public interface IPrices
{
    [KeplerIdempotent]
    Task<decimal?> QuoteAsync(string article);

    /// <summary>Asks two instances at once, and takes the first answer.</summary>
    [KeplerIdempotent, KeplerCompete(Span = 2)]
    Task<decimal?> QuoteFastestAsync(string article);
}

/// <summary>Served by Java. Not repeated by Kepler, because paying is not reading.</summary>
[KeplerService("shop.Payments", Version = "1.0.0")]
public interface IPayments
{
    Task PayAsync(string id, decimal? amount);

    /// <summary>Can be repeated, and comes before the payment if that is late.</summary>
    Task RefundAsync(string id);

    /// <summary>What was taken and not given back.</summary>
    Task<decimal?> TakenAsync();
}

/// <summary>Served by .NET.</summary>
[KeplerService("shop.Delivery", Version = "1.0.0")]
public interface IDelivery
{
    [KeplerFault(typeof(NoCourierException))]
    Task BookAsync(string id);

    /// <summary>For scene 4.</summary>
    Task HaveCouriersAsync(bool areThere);
}

/// <summary>An answer, and no error: the delivery works as it should.</summary>
[KeplerType("shop.NoCourierException"), KeplerExpected]
public sealed class NoCourierException : Exception
{
    public NoCourierException(string? message)
        : base(message)
    {
    }

    public NoCourierException(string? message, Exception cause)
        : base(message, cause)
    {
    }
}

/// <summary>Lets the demo direct one instance, which <see cref="Kepler.Calls.CallContext.Instance"/> names. Every instance has it.</summary>
[KeplerService("shop.Stage", Version = "1.0.0")]
public interface IStage
{
    /// <summary>From now on, each call for the shop takes at least so long.</summary>
    Task SlowAsync(int millis);

    /// <summary>How many calls for the shop are running now. A trace tells of a call only when it has ended.</summary>
    Task<int> BusyAsync();
}
