using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Kepler.Configuration;
using Kepler.Contracts;
using Kepler.Messages;
using Kepler.Registry;
using Kepler.Routing;
using Kepler.Telemetry;

namespace Kepler.Calls;

/// <summary>
/// Sends a call to several instances, if its operation says so with <see cref="KeplerForkJoinAttribute"/> or
/// <see cref="KeplerBroadcastAttribute"/>. For everything around this, it stays one call. Below, each branch is one, with its own
/// attempts, breaker and span.
/// </summary>
public sealed class BranchingInvoker(RuledInvoker next, InstanceTable table, ForkJoinStrategies strategies, CallRulesOfServices rules, TimeProvider time, NodeTelemetry telemetry) : RuledInvoker(rules)
{
    internal override Task<object?> InvokeAsync(Invocation invocation, CallRules rules, CancellationToken cancellationToken) =>
        invocation.Operation.ForkJoin is not null ? ForkAsync(invocation, rules, cancellationToken)
        : invocation.Operation.IsBroadcast ? BroadcastAsync(invocation, rules, cancellationToken)
        : next.InvokeAsync(invocation, rules, cancellationToken);

    private async Task<object?> ForkAsync(Invocation invocation, CallRules rules, CancellationToken cancellationToken)
    {
        if (!rules.Branching.ForksAndJoins)
        {
            return await RefuseAsync(invocation, SwitchedOff(invocation.Operation, KeplerKeys.ForkJoinEnabled)).ConfigureAwait(false);
        }

        var ends = CallDeadline.Of(invocation, rules.Policy, time);
        // Whoever wants one certain instance wants no others
        var isSingle = rules.Branching.Tags.Count == 0 || invocation.Context.Instance is not null;
        IReadOnlyList<string> tags = isSingle ? [rules.Policy.TagOf(invocation.Context)] : rules.Branching.Tags;
        // All of them first, because it is code of the application that can fail
        var parts = tags.Select((tag, index) => (
            Invocation: invocation with { Arguments = strategies.Split(invocation.Operation, invocation.Arguments, tag, index), Context = invocation.Context with { Tag = tag } },
            Branch: new Branch(ends) { NeedsTag = !isSingle })).ToList();
        using var givingUp = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var calls = parts.ConvertAll(part => next.InvokeAsync(part.Invocation, rules with { Branch = part.Branch }, givingUp.Token));
        Exception? failure = null;
        // Until the last has ended, also after a failure: only then is it clear what may have run
        await foreach (var ended in Task.WhenEach(calls).ConfigureAwait(false))
        {
            // Looks at each one, or .NET would report the others as unobserved
            if (!ended.IsCompletedSuccessfully && FailureOf(ended) is var each && failure is null)
            {
                failure = each;
                await givingUp.CancelAsync().ConfigureAwait(false);
            }
        }

        switch (failure)
        {
            case null:
                return Join(invocation.Operation, calls);
            case OperationCanceledException:
                cancellationToken.ThrowIfCancellationRequested();
                break;
            case KeplerException refusal when refusal.Code.ProvesNothingRan() && parts.Exists(part => part.Branch.MayHaveRun):
                throw new KeplerException(FailureCode.Internal, $"{invocation.Operation} may have run for some of the tags only: {refusal.Message}", refusal);
        }

        ExceptionDispatchInfo.Throw(failure);
        return null;
    }

    private object? Join(Operation operation, List<Task<object?>> calls)
    {
        try
        {
            return strategies.Join(operation, calls.Select(call => call.Result));
        }
        catch (Exception failure)
        {
            // Whatever it is, it must not say that nothing has run
            throw new KeplerException(FailureCode.Internal, $"The results of {operation} cannot be joined", failure);
        }
    }

    private async Task<object?> BroadcastAsync(Invocation invocation, CallRules rules, CancellationToken cancellationToken)
    {
        if (!rules.Branching.Broadcasts)
        {
            return await RefuseAsync(invocation, SwitchedOff(invocation.Operation, KeplerKeys.BroadcastEnabled)).ConfigureAwait(false);
        }

        if (invocation.Context.Instance is not null)
        {
            return await next.InvokeAsync(invocation, rules, cancellationToken).ConfigureAwait(false);
        }

        var ends = CallDeadline.Of(invocation, rules.Policy, time);
        var targets = await FindAsync(invocation, rules.Policy, ends, cancellationToken).ConfigureAwait(false);
        if (targets.Count == 0)
        {
            return await RefuseAsync(invocation, invocation.Context.Deadline?.Left == TimeSpan.Zero
                ? CallDeadline.TooLate(invocation)
                : new KeplerException(FailureCode.Unavailable, $"There is no instance of {invocation.Operation.Service} for a broadcast")).ConfigureAwait(false);
        }

        var branches = targets.ConvertAll(target => new Branch(ends) { Target = target });
        var calls = branches.ConvertAll(branch => next.InvokeAsync(invocation, rules with { Branch = branch }, cancellationToken));
        await ((Task)Task.WhenAll(calls)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (calls.Exists(call => call.IsCanceled))
        {
            cancellationToken.ThrowIfCancellationRequested();
        }

        var failed = targets.Zip(calls).Where(each => !each.Second.IsCompletedSuccessfully).Select(each => (Target: each.First, Failure: FailureOf(each.Second))).ToList();
        if (failed.Count == 0)
        {
            return null;
        }

        // Nothing to add to it
        if (failed is [var (_, only)] && (targets.Count == 1 || invocation.Operation.Faults.Any(fault => fault.Type.IsInstanceOfType(only))))
        {
            ExceptionDispatchInfo.Throw(only);
        }

        throw new KeplerException(
            CodeOf(failed.ConvertAll(each => CodeOf(each.Failure)), branches.Exists(branch => branch.MayHaveRun)),
            $"{invocation.Operation} failed for {failed.Count} of {targets.Count} instances: {string.Join(", ", failed.Select(each => $"{PeerText.Shown(each.Target.Host)}:{each.Target.Port} ({CodeOf(each.Failure).ToWire() ?? "UNKNOWN"})"))}",
            new AggregateException(failed.Select(each => each.Failure)));
    }

    /// <summary>The instances that a broadcast is for: all that ordinary calls with the same tag could get to, connected or not. Waits for the first.</summary>
    private async Task<List<InstanceId>> FindAsync(Invocation invocation, CallPolicy policy, Deadline? ends, CancellationToken cancellationToken)
    {
        var enough = new Deadline(policy.RetryTime > TimeSpan.Zero ? policy.RetryTime : TimeSpan.Zero, time);
        while (true)
        {
            var changed = table.Changed;
            var instances = table.Registered(invocation.Operation.Service) ?? throw InstanceTable.NotFollowed(invocation.Operation.Service);
            // A node that was killed and is back is listed twice for a while, and both entries lead to it. The later one has its token
            var targets = Router.FirstGroup(instances, policy.TagOf(invocation.Context)).Select(instance => instance.Id).GroupBy(id => (id.Host, id.Port)).Select(same => same.Last()).ToList();
            var left = Deadline.Earlier(enough, ends)!.Value.Left;
            if (targets.Count > 0 || left == TimeSpan.Zero)
            {
                return targets;
            }

            await changed.WaitAsync(left, time, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private static Exception FailureOf(Task call) => call.Exception?.InnerException ?? new OperationCanceledException();

    private static FailureCode CodeOf(Exception failure) => (failure as KeplerException)?.Code ?? FailureCode.Internal;

    /// <summary>What the failures have in common, unless it says that nothing has run and something may have.</summary>
    private static FailureCode CodeOf(List<FailureCode> codes, bool mayHaveRun) =>
        codes.TrueForAll(FailureCodes.ProvesNothingRan)
            ? mayHaveRun ? FailureCode.Internal : codes.Contains(FailureCode.Unavailable) ? FailureCode.Unavailable : FailureCode.ResourceExhausted
            : codes.TrueForAll(code => code == codes[0]) ? codes[0] : FailureCode.Internal;

    /// <summary>One instance instead of several would look like a success.</summary>
    private static InvalidOperationException SwitchedOff(Operation operation, SettingKey<bool> key) => new($"{operation} is meant for several instances, but '{key.Name}' is off");

    /// <summary>Measured like any other call, or nobody would see why the application fails.</summary>
    private Task<object?> RefuseAsync(Invocation invocation, Exception reason)
    {
        var refused = Task.FromException<object?>(reason);
        return telemetry.ObservesCalls ? telemetry.CallAsync(invocation, ActivityKind.Client, time, _ => refused) : refused;
    }
}
