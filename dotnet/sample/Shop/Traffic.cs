using Kepler.Calls;
using Kepler.Compensation;
using Kepler.Hosting;

namespace Kepler.Shop;

/// <summary>What is needed to undo an order. Kepler writes it to a file before the step begins.</summary>
public sealed record Order(int Number, decimal Amount);

/// <param name="Taken">What the customer has paid at first, whatever came of it.</param>
/// <param name="Text">What the customer hears.</param>
internal sealed record OrderResult(int Number, bool Succeeded, decimal Taken, string Text);

/// <summary>Gives the money back if the step of an order did not succeed.</summary>
internal sealed class ReturnPayment(IPayments payments, Journal journal) : ICompensation<Order>
{
    public async Task CompensateAsync(Order arguments, CompensationContext context, CancellationToken cancellationToken)
    {
        await payments.RefundAsync(context.Id).WaitAsync(cancellationToken);
        journal.Taken = await payments.TakenAsync().WaitAsync(cancellationToken) ?? 0;
        journal.Undone(arguments.Number);
        journal.Say(FormattableString.Invariant($"Order {arguments.Number} was undone. If its {arguments.Amount:0.00} had been taken, the customer has them back."));
    }
}

/// <summary>The customers: five a second look at an article, and some order one.</summary>
internal sealed partial class Traffic(IStock stock, IPrices prices, IPayments payments, IDelivery delivery, Undoable<Order, ReturnPayment> undoable, Journal journal, TimeProvider time, ILogger<Traffic> logger)
{
    private const string Ordered = "cups";

    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(200);
    private static readonly string[] Articles = ["tea", "coffee", "cups", "spoons", "sugar"];

    private int _orders;

    /// <summary>Ask two instances for each price, and take the first answer.</summary>
    public bool AsksTwo { get; set; }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(Pause, time);
        for (var number = 0; await timer.WaitForNextTickAsync(cancellationToken); number++)
        {
            var article = Articles[number % Articles.Length];
            // Nobody waits for the customer before. Each call is over within the timeout that Kepler has
            _ = ServeAsync(Roles.Stock, () => stock.LevelAsync(article));
            _ = ServeAsync(Roles.Prices, () => AsksTwo ? prices.QuoteFastestAsync(article) : prices.QuoteAsync(article));
        }
    }

    /// <summary>Payment and delivery are one step: Kepler undoes a step that has failed, and never one that has succeeded.</summary>
    public async Task<OrderResult> OrderAsync()
    {
        var number = Interlocked.Increment(ref _orders);
        var began = time.GetTimestamp();
        var taken = 0m;
        try
        {
            var amount = await prices.QuoteAsync(Ordered) ?? 0;
            await undoable.RunAsync(new Order(number, amount), async (id, _) =>
            {
                await payments.PayAsync(id, amount);
                taken = amount;
                journal.Taken = await payments.TakenAsync() ?? 0;
                journal.Say(FormattableString.Invariant($"Order {number}: {amount:0.00} taken."));
                await delivery.BookAsync(id);
            });
            return Told(true, "The courier is on the way.");
        }
        catch (NoCourierException)
        {
            return Told(false, "There is no courier, so the customer was told that the order failed.");
        }
        catch (KeplerException failure)
        {
            LogFailure(failure, Roles.Payments);
            journal.Served(Roles.Payments, began, isAnswered: false);
            return Told(false, $"It failed: {failure.Message}");
        }

        OrderResult Told(bool hasSucceeded, string text)
        {
            text = $"Order {number}: {text}";
            journal.Say(text);
            return new OrderResult(number, hasSucceeded, taken, text);
        }
    }

    private async Task ServeAsync<T>(string service, Func<Task<T>> call)
    {
        var began = time.GetTimestamp();
        var isAnswered = false;
        try
        {
            await call();
            isAnswered = true;
        }
        catch (KeplerException failure)
        {
            LogFailure(failure, service);
        }

        journal.Served(service, began, isAnswered);
    }

    [LoggerMessage(1, LogLevel.Warning, "A customer has got no answer from {Service}")]
    private partial void LogFailure(Exception failure, string service);
}
