using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using Kepler.Configuration;
using Kepler.Contracts;
using Kepler.Messages;
using Kepler.Registry;
using Kepler.Routing;
using Kepler.Telemetry;
using Kepler.Transport;

namespace Kepler.Calls;

/// <summary>Calls the instances in an <see cref="InstanceTable"/>. One deadline covers everything, further attempts included.</summary>
/// <param name="codec">The format of requests. Replies say which format they have.</param>
/// <param name="profileOf">The configuration profile of a service.</param>
public sealed class CallInvoker(InstanceTable table, IPayloadCodec codec, ConnectionSettings connections, Settings settings, Func<ServiceKey, string?> profileOf, NodeTelemetry telemetry) : ICallInvoker
{
    private readonly ConcurrentDictionary<ServiceKey, Callee> _callees = new();

    public Task<object?> InvokeAsync(Invocation invocation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        var callee = _callees.GetOrAdd(invocation.Operation.Service, service => new Callee(CallPolicy.From(settings, profileOf(service)), Balancer.From(settings, profileOf(service), connections.Random)));
        return telemetry.ObservesCalls ? ObserveAsync(invocation, callee, cancellationToken) : RunAsync(invocation, callee, null, cancellationToken);
    }

    private Task<object?> ObserveAsync(Invocation invocation, Callee callee, CancellationToken cancellationToken) =>
        telemetry.CallAsync(invocation, ActivityKind.Client, connections.Time, observed => RunAsync(invocation, callee, observed, cancellationToken));

    private Task<object?> RunAsync(Invocation invocation, Callee callee, ObservedCall? observed, CancellationToken cancellationToken) =>
        CallDeadline.RunAsync(invocation, callee.Policy, connections.Time, (deadline, either) => RepeatAsync(invocation, callee, observed, deadline, either), cancellationToken);

    private async Task<object?> RepeatAsync(Invocation invocation, Callee callee, ObservedCall? observed, Deadline? deadline, CancellationToken cancellationToken)
    {
        var (policy, balancer) = callee;
        var service = invocation.Operation.Service;
        // An attempt that may have reached the operation is repeated once at most: the request may be what broke the provider
        var mayRunAgain = invocation.Operation.IsIdempotent;
        var started = connections.Time.GetTimestamp();
        var tag = policy.TagOf(invocation.Context);
        var pinned = invocation.Context.Instance;
        var headers = policy.HeadersOf(invocation.Context, connections.Time);
        var tried = new HashSet<InstanceId>();
        KeplerException? mayHaveRun = null;
        KeplerException? last = null;
        while (true)
        {
            var changed = table.Changed;
            var candidates = table.Active(service) ?? throw new InvalidOperationException($"This node does not follow {service}: it has no client for it, has not started, or '{KeplerKeys.Import.Name}' is off");
            var chosen = Choose(tried) ?? Choose();
            KeplerException? failure = null;
            // Another instance can be tried at once, unless the provider is overloaded: its peers will not be better off
            Task? pause = null;
            if (chosen is null)
            {
                pause = changed;
            }
            else
            {
                if (last is not null)
                {
                    telemetry.Retried(invocation.Operation.FullName, last.Code);
                    observed?.Repeats(last.Code);
                }

                observed?.GoesTo(chosen.Instance.Id);
                try
                {
                    return await AttemptAsync(
                        chosen.Link,
                        invocation,
                        policy.HeadersFor(chosen.Instance, headers, invocation.Operation.IsOneWay ? null : deadline),
                        cancellationToken).ConfigureAwait(false);
                }
                catch (KeplerException again) when (!again.IsFinal && (again.Code.ProvesNothingRan() || (mayRunAgain && again.Code.LeavesItOpen())))
                {
                    failure = last = again;
                    if (again.Code.LeavesItOpen())
                    {
                        mayRunAgain = false;
                        mayHaveRun = again;
                        started = connections.Time.GetTimestamp();
                    }

                    tried.Add(chosen.Instance.Id);
                    if (again.Code == FailureCode.ResourceExhausted || Choose(tried) is null)
                    {
                        pause = Task.Delay(policy.RetryInterval, connections.Time, cancellationToken);
                    }
                }
            }

            var left = policy.RetryTime - connections.Time.GetElapsedTime(started);
            if (left <= TimeSpan.Zero)
            {
                throw GiveUp();
            }

            try
            {
                await (pause ?? Task.CompletedTask).WaitAsync(left, connections.Time, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                throw GiveUp();
            }

            // What the first attempt left open outlasts whatever the second says about itself
            KeplerException GiveUp() => mayHaveRun ?? failure ?? NoInstance(service, tag, pinned);

            Candidate? Choose(HashSet<InstanceId>? except = null) => pinned is null
                ? Router.Choose(candidates, candidate => candidate.Instance, tag, balancer, except, isRepeated: tried.Count > 0)
                : candidates.FirstOrDefault(candidate => candidate.Instance.Id.Sid == pinned && except?.Contains(candidate.Instance.Id) != true);
        }
    }

    private KeplerException NoInstance(ServiceKey service, string tag, string? pinned) => new(
        FailureCode.Unavailable, $"No instance of {service} is connected{(pinned is not null ? $" with the sid '{pinned}'" : tag.Length > 0 ? $" that serves the tag '{tag}'" : "")}", table.FailureOf(service));

    private async Task<object?> AttemptAsync(Link link, Invocation invocation, IReadOnlyDictionary<string, string?> headers, CancellationToken cancellationToken)
    {
        var operation = invocation.Operation;
        PendingCalls.Waiter waiter;
        try
        {
            waiter = link.Pending.Register();
        }
        catch (ConnectionClosedException closed)
        {
            throw new KeplerException(FailureCode.Unavailable, $"The connection to {link.Channel.Peer} has ended", closed);
        }

        using (waiter)
        {
            var payload = Encode(invocation, new RequestHead(operation.Service, operation.Name, waiter.Correlation, headers), link.Channel.MaxPayload);
            try
            {
                await link.Channel.SendAsync(new Frame(codec.SerialId, payload), cancellationToken).ConfigureAwait(false);
            }
            catch (ConnectionClosedException closed)
            {
                throw new KeplerException(FailureCode.Unavailable, $"The connection to {link.Channel.Peer} has ended", closed);
            }

            return operation.IsOneWay ? null : Decode(await waiter.Reply.WaitAsync(cancellationToken).ConfigureAwait(false), operation);
        }
    }

    private ReadOnlyMemory<byte> Encode(Invocation invocation, RequestHead head, int maxPayload)
    {
        var output = new ArrayBufferWriter<byte>();
        try
        {
            codec.WriteRequest(output, head, invocation.Operation.Parameters, invocation.Arguments);
        }
        catch (PayloadException refused)
        {
            throw new KeplerException(FailureCode.InvalidArgument, $"The arguments of {invocation.Operation} cannot be sent: {refused.Message}", refused);
        }

        return output.WrittenCount <= maxPayload
            ? output.WrittenMemory
            : throw new KeplerException(FailureCode.ResourceExhausted, $"The request to {invocation.Operation} has {output.WrittenCount} bytes, and {maxPayload} are allowed") { IsFinal = true };
    }

    private object? Decode(Frame reply, Operation operation)
    {
        RemoteFailure failure;
        try
        {
            var format = connections.Codec(reply.Serial);
            if (format.ScanReply(reply.Payload).Succeeded)
            {
                return format.ReadResult(reply.Payload, operation.Result);
            }

            failure = format.ReadFailure(reply.Payload, operation.Faults);
        }
        catch (PayloadException refused)
        {
            throw new KeplerException(FailureCode.Internal, $"The reply of {operation} cannot be read: {refused.Message}", refused);
        }

        throw failure.Fault ?? new KeplerException(FailureCodes.FromWire(failure.Code), failure.Message) { RemoteType = failure.JavaType };
    }

    /// <summary>A service that is called: what the settings say about it, and what is known from earlier calls.</summary>
    private sealed record Callee(CallPolicy Policy, Balancer Balancer);
}
