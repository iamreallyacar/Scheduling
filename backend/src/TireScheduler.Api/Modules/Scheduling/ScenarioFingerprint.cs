using System.Security.Cryptography;
using System.Text;

namespace TireScheduler.Api.Modules.Scheduling;

// Deterministic fingerprint of the live schedule state (placements + started-lot progress states)
// so publish can reject stale diffs with 409 Conflict.
internal static class ScenarioFingerprint
{
    public static string Compute(
        IReadOnlyCollection<Placement> livePlacements,
        IReadOnlyDictionary<int, StartedLotState> startedLots)
    {
        StringBuilder builder = new();
        foreach (Placement placement in livePlacements.OrderBy(p => p.LotId))
        {
            builder.Append("P:")
                .Append(placement.LotId).Append(':')
                .Append(placement.ResourceId).Append(':')
                .Append(placement.PlannedStart.UtcTicks).Append(':')
                .Append(placement.PlannedEnd.UtcTicks).Append('\n');
        }

        foreach (KeyValuePair<int, StartedLotState> started in startedLots.OrderBy(kv => kv.Key))
        {
            builder.Append("S:")
                .Append(started.Key).Append(':')
                .Append((int)started.Value).Append('\n');
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexStringLower(hash);
    }
}
