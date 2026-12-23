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
    private readonly ConcurrentDictionary<ServiceKey, CallPolicy> _policies = new();

    public Task<object?> InvokeAsync(Invocation invocation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        var policy = _policies.GetOrAdd(invocation.Operation.Service, service => CallPolicy.From(settings, profileOf(service)));
        return telemetry.ObservesCalls ? ObserveAsync(invocation, policy, cancellationToken) : RunAsync(invocation, policy, null, cancellationToken);
    }

    private Task<object?> ObserveAsync(Invocation invocation, CallPolicy policy, CancellationToken cancellationToken) =>
        telemetry.CallAsync(invocation, ActivityKind.Client, connections.Time, observed => RunAsync(invocation, policy, observed, cancellationToken));

    private Task<object?> RunAsync(Invocation invocation, CallPolicy policy, ObservedCall? observed, CancellationToken cancellationToken) =>
        CallDeadline.RunAsync(invocation, policy, connections.Time, either => RepeatAsync(invocation, policy, observed, either), cancellationToken);

    private async Task<object?> RepeatAsync(Invocation invocation, CallPolicy policy, ObservedCall? observed, CancellationToken cancellationToken)
    {
        var service = invocation.Operation.Service;
        // An attempt that may have reached the operation is repeated once at most: the request may be what broke the provider
        var mayRunAgain = invocation.Operation.IsIdempotent;
        var started = connections.Time.GetTimestamp();
        var tag = policy.TagOf(invocation.Context);
        var headers = policy.HeadersOf(invocation.Context, connections.Time);
        var tried = new HashSet<InstanceId>();
        KeplerException? mayHaveRun = null;
        KeplerException? last = null;
        while (true)
        {
            var changed = table.Changed;
            var candidates = table.Active(service) ?? throw new InvalidOperationException($"This node does not follow {service}: it has no client for it, has not started, or '{KeplerKeys.Import.Name}' is off");
            var chosen = Choose(candidates, tag, tried) ?? Choose(candidates, tag);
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
                        policy.SendsConnectToken && chosen.Instance.Token.Length > 0 ? headers.SetItem(KeplerKeys.HostToken.Name, chosen.Instance.Token) : headers,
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
                    if (again.Code == FailureCode.ResourceExhausted || Choose(candidates, tag, tried) is null)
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
            KeplerException GiveUp() => mayHaveRun ?? failure ?? NoInstance(service, tag);
        }
    }

    private KeplerException NoInstance(ServiceKey service, string tag) => new(
        FailureCode.Unavailable, $"No instance of {service} is connected{(tag.Length > 0 ? $" that serves the tag '{tag}'" : "")}", table.FailureOf(service));

    private Candidate? Choose(IReadOnlyList<Candidate> candidates, string tag, HashSet<InstanceId>? except = null) =>
        Router.Choose(candidates, candidate => candidate.Instance, tag, connections.Random, except);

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
}
