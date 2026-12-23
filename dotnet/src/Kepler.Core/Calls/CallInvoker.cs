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
    /// <summary>Java, too, tries an instance again after the delay for connections.</summary>
    private readonly Backoff _suspensions = new(connections.Reconnect.Longest, 12 * connections.Reconnect.Longest);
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
        CallDeadline.RunAsync(invocation, callee.Policy, connections.Time, (deadline, either) => RepeatAsync(invocation, callee, observed, deadline, either, cancellationToken), cancellationToken);

    /// <param name="cancellationToken">Ends the call, also when its time is over.</param>
    /// <param name="given">Only what the caller has passed.</param>
    private async Task<object?> RepeatAsync(Invocation invocation, Callee callee, ObservedCall? observed, Deadline? deadline, CancellationToken cancellationToken, CancellationToken given)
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
        // What an instance must have had before a timeout says anything about it. Earlier attempts take some of the time, and a caller
        // can be in more of a hurry than the settings of the service
        var enough = policy.Timeout > TimeSpan.Zero ? policy.Timeout / 2 : TimeSpan.MaxValue;
        KeplerException? mayHaveRun = null;
        KeplerException? last = null;
        while (true)
        {
            var changed = table.Changed;
            var candidates = table.Active(service) ?? throw new InvalidOperationException($"This node does not follow {service}: it has no client for it, has not started, or '{KeplerKeys.Import.Name}' is off");
            Candidate? chosen;
            Breaker? breaker;
            Breaker.Pass? pass;
            do
            {
                chosen = Choose() ?? Choose(evenTried: true);
                breaker = chosen is null ? null : BreakerOf(chosen);
                pass = breaker?.TryEnter();
            }
            // Another call was faster, and tries the instance now
            while (breaker is not null && pass is null);

            KeplerException? failure = null;
            // Another instance can be tried at once, unless the provider is overloaded: its peers will not be better off
            Task? pause = null;
            if (chosen is null)
            {
                pause = policy.FailureLimit == int.MaxValue ? changed : Task.WhenAny(changed, Task.Delay(policy.RetryInterval, connections.Time, cancellationToken));
            }
            else
            {
                try
                {
                    return await AttemptAsync(
                        chosen,
                        invocation,
                        () => Prepare(chosen, last),
                        new Trial(breaker, pass, deadline, enough, connections.Time.GetTimestamp()),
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
                    if (again.Code == FailureCode.ResourceExhausted || Choose() is null)
                    {
                        pause = Task.Delay(policy.RetryInterval, connections.Time, cancellationToken);
                    }
                }
            }

            try
            {
                // A pause that has ended by itself would not notice
                cancellationToken.ThrowIfCancellationRequested();
                var left = policy.RetryTime - connections.Time.GetElapsedTime(started);
                if (left <= TimeSpan.Zero)
                {
                    throw GiveUp();
                }

                await (pause ?? Task.CompletedTask).WaitAsync(left, connections.Time, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                throw GiveUp();
            }
            // Its own time is over, and nothing has run: that is worth more to the caller than how long it took to find out
            catch (OperationCanceledException) when (mayHaveRun is null && !given.IsCancellationRequested && deadline != invocation.Context.Deadline)
            {
                throw GiveUp();
            }

            // What the first attempt left open outlasts whatever the second says about itself
            KeplerException GiveUp() => mayHaveRun ?? failure ?? NoInstance(service, tag, pinned, candidates.Count(candidate => BreakerOf(candidate) is { IsOpen: true }));

            Candidate? Choose(bool evenTried = false)
            {
                Func<Candidate, bool>? leavesOut = (evenTried || tried.Count == 0) && policy.FailureLimit == int.MaxValue
                    ? null
                    : candidate => (!evenTried && tried.Contains(candidate.Instance.Id)) || BreakerOf(candidate) is { IsOpen: true };
                return pinned is null
                    ? Router.Choose(candidates, candidate => candidate.Instance, tag, balancer, leavesOut, isRepeated: tried.Count > 0)
                    : candidates.FirstOrDefault(candidate => candidate.Instance.Id.Sid == pinned && leavesOut?.Invoke(candidate) != true);
            }
        }

        IReadOnlyDictionary<string, string?> Prepare(Candidate chosen, KeplerException? last)
        {
            if (last is not null)
            {
                telemetry.Retried(invocation.Operation.FullName, last.Code);
                observed?.Repeats(last.Code);
            }

            observed?.GoesTo(chosen.Instance.Id);
            return policy.HeadersFor(chosen.Instance, headers, invocation.Operation.IsOneWay ? null : deadline);
        }

        Breaker? BreakerOf(Candidate candidate) => policy.FailureLimit == int.MaxValue
            ? null
            : candidate.Breakers.GetOrAdd(service, _ => new Breaker(policy.FailureLimit, _suspensions, connections.Time, connections.Random));
    }

    private KeplerException NoInstance(ServiceKey service, string tag, string? pinned, int suspended) => new(
        FailureCode.Unavailable,
        $"No instance of {service} is connected{(pinned is not null ? $" with the sid '{pinned}'" : tag.Length > 0 ? $" that serves the tag '{tag}'" : "")}{(suspended > 0 ? $", apart from {suspended} that did not answer and get no calls for now" : "")}",
        table.FailureOf(service));

    /// <param name="prepare">Makes the headers. Called here, because the trial must end even if that fails.</param>
    /// <param name="trial">Learns whether the instance answers.</param>
    private async Task<object?> AttemptAsync(Candidate to, Invocation invocation, Func<IReadOnlyDictionary<string, string?>> prepare, Trial trial, CancellationToken cancellationToken)
    {
        var verdict = Verdict.None;
        try
        {
            if (await ExchangeAsync(to.Link, invocation, prepare(), cancellationToken).ConfigureAwait(false) is not { } reply)
            {
                return null;
            }

            verdict = Verdict.Good;
            return Decode(reply, invocation.Operation);
        }
        catch (Exception failure)
        {
            verdict = trial.Judge(failure, verdict);
            throw;
        }
        finally
        {
            switch (trial.End(verdict))
            {
                case Change.Opened:
                    connections.Tell(observer => observer.Suspended(invocation.Operation.Service, to.Instance.Id));
                    telemetry.Suspended(invocation.Operation.Service);
                    break;
                case Change.Closed:
                    connections.Tell(observer => observer.Resumed(invocation.Operation.Service, to.Instance.Id));
                    break;
            }
        }
    }

    /// <returns>Null for a one-way call.</returns>
    private async Task<Frame?> ExchangeAsync(Link link, Invocation invocation, IReadOnlyDictionary<string, string?> headers, CancellationToken cancellationToken)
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

            return operation.IsOneWay ? null : await waiter.Reply.WaitAsync(cancellationToken).ConfigureAwait(false);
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

    /// <summary>What one attempt tells the breaker of its instance.</summary>
    /// <param name="Breaker">Null if there is none.</param>
    /// <param name="Ends">When the call must have ended. Null for never.</param>
    /// <param name="Enough">The time that an instance should need at most.</param>
    private readonly record struct Trial(Breaker? Breaker, Breaker.Pass? Pass, Deadline? Ends, TimeSpan Enough, long Started)
    {
        public Verdict Judge(Exception failure, Verdict sofar) => failure switch
        {
            KeplerException { Code: FailureCode.ConnectionLost } => Verdict.Bad,
            // Of the reply, or of the wait for it. If not even the time is over, the caller has given up
            OperationCanceledException or KeplerException { Code: FailureCode.DeadlineExceeded } =>
                Ends is { IsDue: true } ends && ends.Time.GetElapsedTime(Started) >= Enough ? Verdict.Bad : Verdict.None,
            // Alive, but busy or about to stop
            KeplerException { Code: FailureCode.ResourceExhausted or FailureCode.Unavailable } => Verdict.None,
            _ => sofar,
        };

        public Change End(Verdict verdict) => Pass is { } pass ? Breaker!.Leave(pass, verdict) : Change.None;
    }
}
