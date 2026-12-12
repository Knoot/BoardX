using System;
using System.Threading;
using System.Threading.Tasks;

namespace BoardX.Core;

// TEMPORARY RESEARCH ONLY
// PROFILE-RES-05
// Remove after profile update latency measurements are completed.
// Not part of the production profile refresh policy.
public sealed class ProfileUpdateLatencyProbe(PlayerProfileService profiles, DiagnosticJournal journal,
    Func<DateTimeOffset>? clock = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private static readonly double[] Slots = { 0, 5, 15, 30, 60, 119.5 };
    private static readonly TimeSpan SessionLimit = TimeSpan.FromSeconds(120);
    private DateTimeOffset Now => clock?.Invoke() ?? DateTimeOffset.UtcNow;

    public async Task RunAsync(string owner, DateTimeOffset origin, PlayerProfileSnapshot?[] baseline,
        Func<bool> canSample, CancellationToken token, Action<CancellationTokenSource?>? activeSample = null)
    {
        var session = Guid.NewGuid().ToString("N");
        var seen = new int[3];
        var usedProduction = new PlayerProfileSnapshot?[3];
        var end = "budget";
        var originKind = "gameplayCompleted";
        var targets = new int[3];
        for (var i = 0; i < 3; i++)
            if (baseline[i] is { State: PlayerProfileState.Available or PlayerProfileState.Stale } value)
                targets[i] = (value.GlobalRank.HasValue ? 1 : 0) | (value.CountryRank.HasValue ? 2 : 0) | (value.Total.HasValue ? 4 : 0);

        object? Metrics(PlayerProfileSnapshot? value) => value == null ? null :
            new { value.GlobalRank, value.CountryRank, value.Total, value.UpdatedAt };

        for (var i = 0; i < baseline.Length; i++)
            if (targets[i] != 0 && baseline[i] is { } value)
                journal.Record(BoardRunMode.Normal, "profileLatencyProbe", "baseline", (RatingProvider)i,
                    data: new { session, originKind, originAt = origin, value.RetrievedAt, metrics = Metrics(value) });
        try
        {
            if (Array.TrueForAll(targets, target => target == 0)) { end = "noBaseline"; return; }
            for (var slot = 0; slot < Slots.Length; slot++)
            {
                var scheduled = origin.AddSeconds(Slots[slot]);
                var remaining = scheduled - Now;
                if (remaining > TimeSpan.Zero) await (delay ?? Task.Delay)(remaining, token);
                token.ThrowIfCancellationRequested();
                var sampledAt = Now;
                if (sampledAt - origin >= SessionLimit) break;
                // Missed samples are not replayed as a burst after returning to the menu.
                if (slot == 0 ? sampledAt >= origin.AddSeconds(5) : sampledAt > scheduled.AddSeconds(1)) continue;
                if (!canSample()) continue;
                using var measurement = CancellationTokenSource.CreateLinkedTokenSource(token);
                activeSample?.Invoke(measurement);
                try { await Task.WhenAll(Sample(0), Sample(1), Sample(2)); }
                finally { activeSample?.Invoke(null); }
                if (seen[0] == targets[0] && seen[1] == targets[1] && seen[2] == targets[2])
                { end = "allMetricsChanged"; break; }

                async Task Sample(int index)
                {
                    if (seen[index] == targets[index] || baseline[index] is not { } before) return;
                    var provider = (RatingProvider)index;
                    var correlation = session + ":" + slot;
                    var production = profiles.Peek(provider, owner);
                    var reuse = production?.State == PlayerProfileState.Available
                        && production.RetrievedAt >= origin && Now - production.RetrievedAt <= TimeSpan.FromSeconds(2)
                        && !ReferenceEquals(usedProduction[index], production);
                    PlayerProfileSnapshot sample;
                    if (reuse)
                    {
                        sample = production!;
                        usedProduction[index] = sample;
                    }
                    else
                    {
                        journal.Record(BoardRunMode.Normal, "profileLatencyProbe", "sampleStart", provider,
                            data: new { session, correlation, originAt = origin, scheduledAt = scheduled, slotSeconds = Slots[slot] });
                        try
                        {
                            var expires = slot == 0 ? origin.AddSeconds(5) : scheduled.AddSeconds(1);
                            if (expires - origin > SessionLimit) expires = origin + SessionLimit;
                            sample = await profiles.DownloadAsync(provider, owner, "profileLatencyProbe", measurement.Token, correlation,
                                () => !measurement.IsCancellationRequested && Now < expires, queueBudget: expires - Now);
                        }
                        catch (OperationCanceledException) when (!token.IsCancellationRequested)
                        {
                            journal.Record(BoardRunMode.Normal, "profileLatencyProbe", "sampleSkipped", provider,
                                data: new { session, correlation, scheduledAt = scheduled,
                                    reason = measurement.IsCancellationRequested ? "tablePriority" : "dispatchWindow" });
                            return;
                        }
                    }
                    var changed = 0;
                    if (sample.State == PlayerProfileState.Available)
                    {
                        if (sample.GlobalRank.HasValue && before.GlobalRank.HasValue && sample.GlobalRank != before.GlobalRank) changed |= 1;
                        if (sample.CountryRank.HasValue && before.CountryRank.HasValue && sample.CountryRank != before.CountryRank) changed |= 2;
                        if (sample.Total.HasValue && before.Total.HasValue && sample.Total != before.Total) changed |= 4;
                    }
                    var first = changed & ~seen[index];
                    seen[index] |= changed;
                    journal.Record(BoardRunMode.Normal, "profileLatencyProbe", "sample", provider,
                        data: new { session, correlation, originKind, originAt = origin, scheduledAt = scheduled,
                            observedAt = sample.RetrievedAt, source = reuse ? "production" : "research", state = sample.State.ToString(),
                            metrics = Metrics(sample), changed, first });
                }
            }
        }
        catch (OperationCanceledException) { end = "cancelled"; }
        finally
        {
            journal.Record(BoardRunMode.Normal, "profileLatencyProbe", "finished", data: new { session, reason = end });
            journal.Flush();
        }
    }
}
