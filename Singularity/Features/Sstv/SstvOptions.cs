namespace Singularity.Features.Sstv;

/// <summary>Bound from the "Sstv" configuration section.</summary>
public sealed class SstvOptions
{
    public TimeSpan Cooldown { get; init; } = TimeSpan.FromSeconds(30);
    // A Martin M1 job peaks at about 1 GiB, so one at a time unless the host has room.
    public int MaxConcurrent { get; init; } = 1;
    public long MaxImageBytes { get; init; } = 25 * 1024 * 1024;
    public TimeSpan JobTimeout { get; init; } = TimeSpan.FromSeconds(60);
}
