namespace Subtitall.Core.Reencode;

public sealed record DiskBudgetInput(string? Volume, long? OriginalBytes);

public sealed record DiskBudgetEstimate(string Volume, long RequiredBytes, long? AvailableBytes, bool HasUnknownFileSizes)
{
    public bool IsInsufficient => AvailableBytes is { } available && available < RequiredBytes;
    public bool IsEnough => AvailableBytes is { } available && !HasUnknownFileSizes && available >= RequiredBytes;
}

/// <summary>Groups original file sizes by destination volume and compares them with available space.</summary>
public static class DiskBudgetPlanner
{
    private const string UnknownVolume = "Unknown destination";

    public static IReadOnlyList<DiskBudgetEstimate> Estimate(
        IEnumerable<DiskBudgetInput> files, Func<string, long?> availableBytes)
    {
        var volumes = new Dictionary<string, (long RequiredBytes, bool HasUnknownFileSizes)>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var volume = string.IsNullOrWhiteSpace(file.Volume) ? UnknownVolume : file.Volume;
            volumes.TryGetValue(volume, out var current);
            if (file.OriginalBytes is > 0)
            {
                var size = file.OriginalBytes.Value;
                var required = size > long.MaxValue - current.RequiredBytes ? long.MaxValue : current.RequiredBytes + size;
                volumes[volume] = (required, current.HasUnknownFileSizes);
            }
            else
            {
                volumes[volume] = (current.RequiredBytes, true);
            }
        }

        return volumes.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new DiskBudgetEstimate(
                pair.Key,
                pair.Value.RequiredBytes,
                pair.Key == UnknownVolume ? null : availableBytes(pair.Key),
                pair.Value.HasUnknownFileSizes))
            .ToList();
    }
}