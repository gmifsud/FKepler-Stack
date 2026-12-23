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
                var trial = pass is { } entered ? new Trial(breaker!, entered, deadline, enough, connections.Time.GetTimestamp()) : null;
                try
                {
                    // Without a breaker, a call must cost no more than it did before there were any
                    return trial is null
                        ? await ExchangeAsync(chosen.Link, invocation, Prepare(chosen, last), null, cancellationToken).ConfigureAwait(false)
                        : await TryAsync(chosen, trial).ConfigureAwait(false);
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

        // Ends the trial whatever happens, also if the call cannot even be prepared
        async Task<object?> TryAsync(Candidate chosen, Trial trial)
        {
            try
            {
                return await ExchangeAsync(chosen.Link, invocation, Prepare(chosen, last), trial, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                trial.Judge(failure);
                throw;
            }
            finally
            {
                Report(trial.End(), service, chosen.Instance.Id);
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
        $"No instance of {service} is connected{(pinned is not null ? $" with the sid '{pinned}'" : tag.Length > 0 ? $" that serves the tag '{PeerText.Shown(tag)}'" : "")}{(suspended > 0 ? $", apart from {suspended} that did not answer and get no calls for now" : "")}",
        table.FailureOf(service));

    private void Report(Change change, ServiceKey service, InstanceId instance)
    {
        switch (change)
        {
            case Change.Opened:
                connections.Tell(observer => observer.Suspended(service, instance));
                telemetry.Suspended(service);
                break;
            case Change.Closed:
                connections.Tell(observer => observer.Resumed(service, instance));
                break;
        }
    }

    /// <param name="trial">Learns of the reply. Null if nobody wants to know.</param>
    /// <returns>Null for a one-way call.</returns>
    private async Task<object?> ExchangeAsync(Link link, Invocation invocation, IReadOnlyDictionary<string, string?> headers, Trial? trial, CancellationToken cancellationToken)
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

            if (operation.IsOneWay)
            {
                return null;
            }

            var reply = await waiter.Reply.WaitAsync(cancellationToken).ConfigureAwait(false);
            trial?.Answered();
            return Decode(reply, operation);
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
    /// <param name="ends">When the call must have ended. Null for never.</param>
    /// <param name="enough">The time that an instance should need at most.</param>
    private sealed class Trial(Breaker breaker, Breaker.Pass pass, Deadline? ends, TimeSpan enough, long started)
    {
        private Verdict _verdict = Verdict.None;

        public void Answered() => _verdict = Verdict.Good;

        public void Judge(Exception failure) => _verdict = failure switch
        {
            KeplerException { Code: FailureCode.ConnectionLost } => Verdict.Bad,
            // Of the reply, or of the wait for it. If not even the time is over, the caller has given up
            OperationCanceledException or KeplerException { Code: FailureCode.DeadlineExceeded } =>
                ends is { IsDue: true } end && end.Time.GetElapsedTime(started) >= enough ? Verdict.Bad : Verdict.None,
            // Alive, but busy or about to stop
            KeplerException { Code: FailureCode.ResourceExhausted or FailureCode.Unavailable } => Verdict.None,
            _ => _verdict,
        };

        public Change End() => breaker.Leave(pass, _verdict);
    }
}
