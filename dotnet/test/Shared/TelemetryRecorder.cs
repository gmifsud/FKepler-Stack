using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Kepler.Telemetry;

namespace Kepler.Testing;

public sealed record Measured(string Instrument, double Value, IReadOnlyDictionary<string, object?> Tags);

/// <summary>
/// Hears what nodes report, as OpenTelemetry does. Traces come from the whole process, and measurements from the nodes that have
/// this as their meter factory.
/// </summary>
public sealed class TelemetryRecorder : IMeterFactory
{
    private readonly ActivityListener _activities;
    private readonly MeterListener _meters = new();
    private readonly ConcurrentBag<Meter> _created = [];

    /// <param name="sampling">Null to leave traces alone.</param>
    public TelemetryRecorder(ActivitySamplingResult? sampling = ActivitySamplingResult.AllDataAndRecorded)
    {
        _activities = new ActivityListener
        {
            ShouldListenTo = source => source.Name == NodeTelemetry.Name && sampling is not null,
            Sample = (ref _) => sampling!.Value,
            ActivityStopped = Spans.Enqueue,
        };
        ActivitySource.AddActivityListener(_activities);
        _meters.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Scope == this)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _meters.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Add(instrument, value, tags));
        _meters.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Add(instrument, value, tags));
        _meters.Start();
    }

    /// <summary>Those that have ended.</summary>
    public ConcurrentQueue<Activity> Spans { get; } = new();

    public ConcurrentQueue<Measured> Measurements { get; } = new();

    public IEnumerable<Measured> Of(string instrument) => Measurements.Where(measured => measured.Instrument == instrument);

    /// <summary>What an instrument that reports a state says now.</summary>
    public IReadOnlyList<Measured> Now(string instrument)
    {
        var before = Of(instrument).Count();
        _meters.RecordObservableInstruments();
        return [.. Of(instrument).Skip(before)];
    }

    public Meter Create(MeterOptions options)
    {
        options.Scope = this;
        var meter = new Meter(options);
        _created.Add(meter);
        return meter;
    }

    public void Dispose()
    {
        _activities.Dispose();
        _meters.Dispose();
        foreach (var meter in _created)
        {
            meter.Dispose();
        }
    }

    private void Add(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags) =>
        Measurements.Enqueue(new Measured(instrument.Name, value, tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value)));
}
