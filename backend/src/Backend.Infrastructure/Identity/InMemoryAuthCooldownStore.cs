using System.Collections.Concurrent;
using Backend.Application.Auth;
using Backend.Domain.Exceptions;

namespace Backend.Infrastructure.Identity;

public sealed class InMemoryAuthCooldownStore : IAuthCooldownStore
{
    private sealed class CooldownEntry
    {
        public DateTimeOffset? LastSentAt { get; set; }
        public DateTimeOffset WindowStart { get; set; }
        public int CountInWindow { get; set; }
        public DateTimeOffset? LockedUntil { get; set; }
    }

    private readonly ConcurrentDictionary<string, CooldownEntry> _entries = new(StringComparer.Ordinal);

    public void EnsureNotLocked(string scopeKey, DateTimeOffset now)
    {
        if (!_entries.TryGetValue(scopeKey, out var entry))
        {
            return;
        }

        lock (entry)
        {
            if (entry.LockedUntil.HasValue && entry.LockedUntil.Value > now)
            {
                var remaining = (int)Math.Ceiling((entry.LockedUntil.Value - now).TotalSeconds);
                throw new RateLimitExceededException(
                    $"Too many failed attempts. Please wait {remaining} seconds before trying again.",
                    remaining);
            }
        }
    }

    public void RecordFailure(string scopeKey, DateTimeOffset now, int failureThreshold, int lockoutSeconds)
    {
        var entry = _entries.GetOrAdd(scopeKey, _ => new CooldownEntry { WindowStart = now });

        lock (entry)
        {
            if (now - entry.WindowStart >= TimeSpan.FromMinutes(15))
            {
                entry.WindowStart = now;
                entry.CountInWindow = 0;
                entry.LockedUntil = null;
            }

            entry.CountInWindow += 1;
            if (entry.CountInWindow >= failureThreshold)
            {
                entry.LockedUntil = now.AddSeconds(lockoutSeconds);
                entry.CountInWindow = 0;
            }
        }
    }

    public void EnsureAllowedAndRecord(string scopeKey, DateTimeOffset now, int cooldownSeconds, int maxPerHour)
    {
        var entry = _entries.GetOrAdd(scopeKey, _ => new CooldownEntry { WindowStart = now });

        lock (entry)
        {
            if (entry.LastSentAt.HasValue)
            {
                var nextAllowed = entry.LastSentAt.Value.AddSeconds(cooldownSeconds);
                if (nextAllowed > now)
                {
                    var remaining = (int)Math.Ceiling((nextAllowed - now).TotalSeconds);
                    throw new RateLimitExceededException(
                        $"Please wait {remaining} seconds before trying again.",
                        remaining);
                }
            }

            if (now - entry.WindowStart >= TimeSpan.FromHours(1))
            {
                entry.WindowStart = now;
                entry.CountInWindow = 0;
            }

            if (entry.CountInWindow >= maxPerHour)
            {
                var remainingWindow = Math.Max(1, (int)Math.Ceiling((entry.WindowStart.AddHours(1) - now).TotalSeconds));
                throw new RateLimitExceededException(
                    "Maximum requests per hour exceeded. Please try again later.",
                    remainingWindow);
            }

            entry.LastSentAt = now;
            entry.CountInWindow += 1;
        }
    }

    public void ResetCooldown(string scopeKey)
    {
        if (!_entries.TryGetValue(scopeKey, out var entry))
        {
            return;
        }

        lock (entry)
        {
            entry.LastSentAt = null;
            entry.LockedUntil = null;
            if (entry.CountInWindow > 0)
            {
                entry.CountInWindow -= 1;
            }
        }
    }
}
