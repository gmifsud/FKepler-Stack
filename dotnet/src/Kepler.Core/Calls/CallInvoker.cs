using System.Buffers;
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
public sealed class CallInvoker(InstanceTable table, IPayloadCodec codec, ConnectionSettings connections, CallRulesOfServices rules, NodeTelemetry telemetry) : RuledInvoker(rules)
{
    /// <summary>Java, too, tries an instance again after the delay for connections.</summary>
    private readonly Backoff _suspensions = new(connections.Reconnect.Longest, 12 * connections.Reconnect.Longest);

    /// <summary>How many instances a call could get to now.</summary>
    internal int CountFor(Invocation invocation, CallRules rules)
    {
        var service = invocation.Operation.Service;
        var hasNoLimit = rules.Policy.FailureLimit == int.MaxValue;
        return Router.Count(table.Active(service) ?? [], candidate => candidate.Instance, rules.Policy.TagOf(invocation.Context), rules.Balancer,
            hasNoLimit ? null : candidate => candidate.Breakers.TryGetValue(service, out var breaker) && breaker.IsOpen);
    }

    internal override Task<object?> InvokeAsync(Invocation invocation, CallRules rules, CancellationToken cancellationToken) =>
        telemetry.ObservesCalls ? ObserveAsync(invocation, rules, cancellationToken) : RunAsync(invocation, rules, null, cancellationToken);

    private Task<object?> ObserveAsync(Invocation invocation, CallRules rules, CancellationToken cancellationToken) =>
        telemetry.CallAsync(invocation, ActivityKind.Client, connections.Time, observed => RunAsync(invocation, rules, observed, cancellationToken));

    private Task<object?> RunAsync(Invocation invocation, CallRules rules, ObservedCall? observed, CancellationToken cancellationToken) =>
        CallDeadline.RunAsync(invocation, rules.Policy, connections.Time, (deadline, either) => RepeatAsync(invocation, rules, observed, deadline, either, cancellationToken), rules.Branch, cancellationToken);

    /// <param name="cancellationToken">Ends the call, also when its time is over.</param>
    /// <param name="given">Only what the caller has passed.</param>
    private async Task<object?> RepeatAsync(Invocation invocation, CallRules rules, ObservedCall? observed, Deadline? deadline, CancellationToken cancellationToken, CancellationToken given)
    {
        var policy = rules.Policy;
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
            var candidates = table.Active(service) ?? throw InstanceTable.NotFollowed(service);
            Candidate? chosen;
            Breaker? breaker;
            Breaker.Pass? pass;
            bool isTaken;
            do
            {
                chosen = Choose() ?? Choose(evenTried: true);
                if (chosen is not null && rules.Branch is { Claims: { } claims } branch && !claims.TryTake(chosen.Instance.Id, branch))
                {
                    // Another branch was faster. This one sees that when it chooses again
                    (breaker, pass) = (null, null);
                    isTaken = true;
                    continue;
                }

                isTaken = false;
                breaker = chosen is null ? null : BreakerOf(chosen);
                pass = breaker?.TryEnter();
            }
            // Another call was faster, and tries the instance now. If it must be this one, it is tried twice
            while (isTaken || (breaker is not null && pass is null && rules.Branch?.Target is null));

            KeplerException? failure = null;
            // Another instance can be tried at once, unless the provider is overloaded: its peers will not be better off
            Task? pause = null;
            if (chosen is null)
            {
                // The others are asking already whom there is to ask
                if (rules.Branch is { Claims: { } claims } branch && claims.TryGiveUp(branch))
                {
                    throw mayHaveRun ?? last ?? GiveUp();
                }

                // What another part gives up is no change of the table
                pause = policy.FailureLimit == int.MaxValue && rules.Branch?.Claims is null ? changed : Task.WhenAny(changed, Task.Delay(policy.RetryInterval, connections.Time, cancellationToken));
            }
            else
            {
                var trial = pass is { } entered ? new Trial(breaker!, entered, policy.FailureLimit, deadline, enough, connections.Time.GetTimestamp()) : null;
                try
                {
                    // Without a breaker, a call must cost no more than it did before there were any
                    var attempt = trial is null ? ExchangeAsync(chosen.Link, invocation, Prepare(chosen, last), null, cancellationToken) : TryAsync(chosen, trial, given);
                    return await (rules.Branch?.FollowAsync(attempt) ?? attempt).ConfigureAwait(false);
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
            KeplerException GiveUp() => mayHaveRun ?? failure ?? NoInstance(service, tag, pinned, rules.Branch?.Target, candidates.Count(candidate => BreakerOf(candidate) is { IsOpen: true }));

            Candidate? Choose(bool evenTried = false)
            {
                if (rules.Branch?.Target is { } target)
                {
                    return !evenTried && tried.Contains(target) ? null : candidates.FirstOrDefault(candidate => candidate.Instance.Id == target);
                }

                Func<Candidate, bool>? leavesOut = (evenTried || tried.Count == 0) && policy.FailureLimit == int.MaxValue
                    ? null
                    : candidate => (!evenTried && tried.Contains(candidate.Instance.Id)) || BreakerOf(candidate) is { IsOpen: true };
                return pinned is null
                    // Of the parts of a call, one uses a turn, or their number would decide who gets the calls
                    ? Router.Choose(candidates, candidate => candidate.Instance, tag, rules.Balancer, leavesOut, isRepeated: tried.Count > 0 || rules.Branch?.HasRivals == true, needsTag: rules.Branch is { NeedsTag: true },
                        isTaken: rules.Branch?.TakenByRivals)
                    : candidates.FirstOrDefault(candidate => candidate.Instance.Id.Sid == pinned && leavesOut?.Invoke(candidate) != true);
            }
        }

        // Ends the trial whatever happens, also if the call cannot even be prepared
        async Task<object?> TryAsync(Candidate chosen, Trial trial, CancellationToken given)
        {
            try
            {
                return await ExchangeAsync(chosen.Link, invocation, Prepare(chosen, last), trial, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                // Another part was faster. That can be at the very end of the time, and says nothing about this instance
                var hasLost = rules.Branch?.Claims is not null && given.IsCancellationRequested && failure is OperationCanceledException;
                if (!hasLost)
                {
                    trial.Judge(failure);
                }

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
            : candidate.Breakers.GetOrAdd(service, _ => new Breaker(_suspensions, connections.Time, connections.Random));
    }

    private KeplerException NoInstance(ServiceKey service, string tag, string? pinned, InstanceId? target, int suspended) => new(
        FailureCode.Unavailable,
        target is not null ? $"{PeerText.Shown(target.Host)}:{target.Port}, an instance of {service}, is not connected" :
        $"No instance of {service} is connected{(pinned is not null ? $" with the sid '{pinned}'" : tag.Length > 0 ? $" that serves the tag '{PeerText.Shown(tag)}'" : "")}{(suspended > 0 ? $", apart from {suspended} that did not answer and get no calls for now" : "")}",
        table.FailureOf(service, target));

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

    /// <summary>What one attempt tells the breaker of its instance.</summary>
    /// <param name="limit">So many failures in a row open the breaker.</param>
    /// <param name="ends">When the call must have ended. Null for never.</param>
    /// <param name="enough">The time that an instance should need at most.</param>
    private sealed class Trial(Breaker breaker, Breaker.Pass pass, int limit, Deadline? ends, TimeSpan enough, long started)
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

        public Change End() => breaker.Leave(pass, _verdict, limit);
    }
}
