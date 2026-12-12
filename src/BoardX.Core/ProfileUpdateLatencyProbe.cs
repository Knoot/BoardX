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
        Func<bool> canSample, CancellationToken token)
    {
        var session = Guid.NewGuid().ToString("N");
        var seen = new int[3];
        var usedProduction = new PlayerProfileSnapshot?[3];
        var end = "budget";
        var originKind = "gameplayCompleted";

        object? Metrics(PlayerProfileSnapshot? value) => value == null ? null :
            new { value.GlobalRank, value.CountryRank, value.Total, value.UpdatedAt };

        for (var i = 0; i < baseline.Length; i++)
            if (baseline[i] is { } value)
                journal.Record(BoardRunMode.Normal, "profileLatencyProbe", "baseline", (RatingProvider)i,
                    data: new { session, originKind, origin, value.RetrievedAt, metrics = Metrics(value) });
        try
        {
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
                await Task.WhenAll(Sample(0), Sample(1), Sample(2));
                if (Array.TrueForAll(seen, mask => mask == 7)) { end = "allMetricsChanged"; break; }

                async Task Sample(int index)
                {
                    if (seen[index] == 7 || baseline[index] is not { } before || before.State is not
                        (PlayerProfileState.Available or PlayerProfileState.Stale)) return;
                    var provider = (RatingProvider)index;
                    var sentAt = Now;
                    var correlation = session + ":" + slot;
                    var production = profiles.Peek(provider, owner);
                    var reuse = production?.State == PlayerProfileState.Available
                        && production.RetrievedAt >= origin && sentAt - production.RetrievedAt <= TimeSpan.FromSeconds(2)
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
                            data: new { session, correlation, scheduled, sentAt, slotSeconds = Slots[slot] });
                        sample = await profiles.DownloadAsync(provider, owner, "profileLatencyProbe", token, correlation,
                            () => Now - origin < SessionLimit);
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
                        data: new { session, correlation, originKind, origin, scheduled, sentAt = reuse ? (DateTimeOffset?)null : sentAt,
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
