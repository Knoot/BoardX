using System;
using System.Net.Http;

namespace BoardX.Core;

internal sealed class ProviderCooldown
{
    private readonly object _gate = new();
    private readonly DateTimeOffset[] _retryAt = new DateTimeOffset[3];

    internal void ThrowIfCooling(RatingProvider provider)
    {
        lock (_gate)
        {
            var remaining = _retryAt[(int)provider] - DateTimeOffset.UtcNow;
            if (remaining > TimeSpan.Zero) throw new ProviderException(provider + " rate limit: retry later.", 429, remaining);
        }
    }

    internal TimeSpan? Observe(RatingProvider provider, HttpResponseMessage response)
    {
        if ((int)response.StatusCode != 429) return null;
        var now = DateTimeOffset.UtcNow;
        var delay = response.Headers.RetryAfter?.Delta ?? response.Headers.RetryAfter?.Date - now ?? TimeSpan.FromSeconds(30);
        if (delay < TimeSpan.Zero) delay = TimeSpan.Zero;
        lock (_gate)
        {
            var until = now + delay;
            if (until > _retryAt[(int)provider]) _retryAt[(int)provider] = until;
        }
        return delay;
    }
}
