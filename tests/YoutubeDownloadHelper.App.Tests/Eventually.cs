using Microsoft.Extensions.Time.Testing;

namespace YoutubeDownloadHelper.App.Tests;

internal static class Eventually
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    /// <summary>Waits (in real time) until <paramref name="condition"/> holds.</summary>
    public static async Task True(Func<bool> condition, string? because = null)
    {
        var deadline = DateTime.UtcNow + Limit;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, because ?? "The condition did not become true in time.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>
    /// Advances <paramref name="time"/> by <paramref name="step"/> at a time, letting the code under test run in between,
    /// until <paramref name="condition"/> holds.
    /// </summary>
    public static async Task Advance(FakeTimeProvider time, Func<bool> condition, TimeSpan? step = null, string? because = null)
    {
        var deadline = DateTime.UtcNow + Limit;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, because ?? "The condition did not become true in time.");
            await Task.Delay(2, TestContext.Current.CancellationToken);
            if (!condition())
            {
                time.Advance(step ?? TimeSpan.FromMilliseconds(250));
            }
        }
    }
}
