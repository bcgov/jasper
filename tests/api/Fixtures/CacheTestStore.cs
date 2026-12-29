using System;
using System.Collections.Generic;
using LazyCache;
using LazyCache.Providers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Internal;
using Xunit;

namespace tests.api.Fixtures;

// Record the actual entries written by LazyCache and let MemoryCache enforce their policies.
internal sealed class CacheTestStore : TimeProvider, ISystemClock, IMemoryCache
{
    private readonly MemoryCache _memory;

    public CacheTestStore() => _memory = new MemoryCache(new MemoryCacheOptions { Clock = this });

    public DateTimeOffset UtcNow { get; set; } = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => UtcNow;

    public List<ICacheEntry> Writes { get; } = [];

    public CachingService CreateCache(int defaultSeconds) => new(new MemoryCacheProvider(this))
    {
        DefaultCachePolicy = new CacheDefaults { DefaultCacheDurationSeconds = defaultSeconds }
    };

    public ICacheEntry CreateEntry(object key)
    {
        var entry = _memory.CreateEntry(key);
        Writes.Add(entry);
        return entry;
    }

    public bool TryGetValue(object key, out object value) => _memory.TryGetValue(key, out value);
    public void Remove(object key) => _memory.Remove(key);
    public void Dispose() => _memory.Dispose();

    public void AssertAbsoluteLifetime(ICacheEntry entry, TimeSpan duration, DateTimeOffset beforeWrite)
    {
        Assert.Null(entry.SlidingExpiration);
        Assert.NotNull(entry.AbsoluteExpiration);
        if (entry.AbsoluteExpirationRelativeToNow is { } relative)
        {
            Assert.Equal(duration, relative);
            Assert.Equal(UtcNow + duration, entry.AbsoluteExpiration.Value);
        }
        else
        {
            // LazyCache's default policy calculates its deadline from the system clock.
            Assert.InRange(entry.AbsoluteExpiration.Value, beforeWrite + duration, DateTimeOffset.UtcNow + duration);
        }
    }
}
