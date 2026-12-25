using System.Numerics;

namespace Kepler.Testing;

/// <summary>Does what OracleImpl.java does.</summary>
public class OracleService : IOracleService
{
    public virtual Task<string?> TextAsync(string? value, CancellationToken cancellationToken = default) => Task.FromResult(value);

    public Task<int> AddAsync(int a, int b) => Task.FromResult(unchecked(a + b));

    public Task<long> LongAsync(long value) => Task.FromResult(value);

    public Task<double> DoubleAsync(double value) => Task.FromResult(value);

    public Task<bool> BooleanAsync(bool value) => Task.FromResult(value);

    public Task<sbyte> ByteAsync(sbyte value) => Task.FromResult(value);

    public Task<short> ShortAsync(short value) => Task.FromResult(value);

    public Task<float> FloatAsync(float value) => Task.FromResult(value);

    public Task<char> CharAsync(char value) => Task.FromResult(value);

    public Task<sbyte?> BoxedByteAsync(sbyte? value) => Task.FromResult(value);

    public Task<short?> BoxedShortAsync(short? value) => Task.FromResult(value);

    public Task<float?> BoxedFloatAsync(float? value) => Task.FromResult(value);

    public Task<char?> BoxedCharAsync(char? value) => Task.FromResult(value);

    public Task<byte[]> BytesAsync(byte[] value) => Task.FromResult(value);

    public Task<decimal> BigDecimalAsync(decimal value) => Task.FromResult(value);

    public Task<BigInteger> BigIntegerAsync(BigInteger value) => Task.FromResult(value);

    public Task<DateTimeOffset> DateAsync(DateTimeOffset value) => Task.FromResult(value);

    public Task<DateTime> LocalDateTimeAsync(DateTime value) => Task.FromResult(value);

    public Task<OrderState> StateAsync(OrderState value) => Task.FromResult(value);

    public Task<string?[]> ArrayAsync(string?[] value) => Task.FromResult(value);

    public Task<IReadOnlyList<string>> ListAsync(IReadOnlyList<string> value) => Task.FromResult(value);

    public Task<IReadOnlySet<string>> SetAsync(IReadOnlySet<string> value) => Task.FromResult(value);

    public Task<IReadOnlyDictionary<string, int>> MapAsync(IReadOnlyDictionary<string, int> value) => Task.FromResult(value);

    public Task<Order> SharedAsync(Order first, Order second)
    {
        first.Lines = [ReferenceEquals(first, second) ? "same" : "different"];
        return Task.FromResult(first);
    }

    public Task<Order> OrderAsync(Order value, IReadOnlyList<string> tags)
    {
        value.Lines = [.. tags];
        return Task.FromResult(value);
    }

    public Task<string> OverAsync(string value) => Task.FromResult($"string:{value}");

    public Task<string> OverAsync(int? value) => Task.FromResult($"integer:{value}");

    public Task NothingAsync() => Task.CompletedTask;

    public Task<string?> NullResultAsync() => Task.FromResult<string?>(null);

    public Task<string> UndeclaredJdkAsync(string message) => throw new InvalidOperationException(message);

    public Task<string> UndeclaredCustomAsync(string message) => throw new CustomException(message);

    public Task<string> DeclaredAsync(string message) => throw new OrderException(message);

    public Task<string> DeclaredWithCauseAsync(string message) => throw new OrderException(message, new IOException("db"));

    public async Task<string> SlowAsync(int milliseconds, CancellationToken cancellationToken = default)
    {
        await Task.Delay(milliseconds, cancellationToken);
        return "slept";
    }

    public Task<string> GenericAsync(string a, int b) => Task.FromResult($"{a}{b}");

    public Task<Order> GenericSampleAsync() => Task.FromResult(Order.Sample());

    private sealed class CustomException(string message) : Exception(message);
}
