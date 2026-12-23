namespace Kepler.Contracts;

/// <summary>Works on a collection whose item type is known only at run time.</summary>
public abstract class CollectionOperations
{
    /// <summary>Creates a collection. An array needs its exact size here.</summary>
    public abstract object Create(int capacity);

    /// <summary>Adds an item. <paramref name="key"/> is the index of an array and the key of a map, and unused otherwise.</summary>
    public abstract void Add(object collection, object? key, object? value);

    /// <summary>The items and their number. The keys are null except for a map.</summary>
    public abstract IReadOnlyCollection<KeyValuePair<object?, object?>> Items(object collection);

    internal static CollectionOperations For(Type definition, params Type[] items) =>
        (CollectionOperations)Activator.CreateInstance(definition.MakeGenericType(items))!;

    private protected static IReadOnlyCollection<KeyValuePair<object?, object?>> Snapshot<T>(object collection)
    {
        var source = (IEnumerable<T>)collection;
        var items = new List<KeyValuePair<object?, object?>>(source.TryGetNonEnumeratedCount(out var count) ? count : 4);
        foreach (var item in source)
        {
            items.Add(new(null, item));
        }

        return items;
    }
}

internal sealed class ArrayOperations<T> : CollectionOperations
{
    public override object Create(int capacity) => new T[capacity];

    public override void Add(object collection, object? key, object? value) => ((T[])collection)[(int)key!] = (T)value!;

    public override IReadOnlyCollection<KeyValuePair<object?, object?>> Items(object collection) => Snapshot<T>(collection);
}

internal sealed class ListOperations<T> : CollectionOperations
{
    public override object Create(int capacity) => new List<T>(capacity);

    public override void Add(object collection, object? key, object? value) => ((List<T>)collection).Add((T)value!);

    public override IReadOnlyCollection<KeyValuePair<object?, object?>> Items(object collection) => Snapshot<T>(collection);
}

internal sealed class SetOperations<T> : CollectionOperations
{
    public override object Create(int capacity) => new HashSet<T>(capacity, KeyComparer<T>.Instance);

    public override void Add(object collection, object? key, object? value) => ((HashSet<T>)collection).Add((T)value!);

    public override IReadOnlyCollection<KeyValuePair<object?, object?>> Items(object collection) => Snapshot<T>(collection);
}

internal sealed class MapOperations<TKey, TValue> : CollectionOperations where TKey : notnull
{
    public override object Create(int capacity) => new Dictionary<TKey, TValue>(capacity, KeyComparer<TKey>.Instance);

    public override void Add(object collection, object? key, object? value) =>
        ((Dictionary<TKey, TValue>)collection)[(TKey)(key ?? throw new ArgumentNullException(nameof(key)))] = (TValue)value!;

    public override IReadOnlyCollection<KeyValuePair<object?, object?>> Items(object collection) =>
        [.. ((IEnumerable<KeyValuePair<TKey, TValue>>)collection).Select(entry => new KeyValuePair<object?, object?>(entry.Key, entry.Value))];
}
