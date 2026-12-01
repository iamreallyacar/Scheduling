using System.Diagnostics;
using TireScheduler.PlantGenerator;

namespace TireScheduler.Engine.Tests;

// F-NFR-5 (AC-242): engine operations on the stress preset (25 machines x 2 weeks, overloaded).
public sealed class StressPerformanceTests(ITestOutputHelper output)
{
    private const string Berlin = GeneratedPlants.Berlin;
    private const double EngineTargetMs = 100.0;

    private static readonly DateOnly StartMonday = new(2026, 11, 16);
    private static readonly TimeSpan Horizon = TimeSpan.FromDays(90);

    [Fact]
    public void AC_242_engine_operations_stay_under_100ms_on_stress_preset()
    {
        GeneratedPlant plant = SyntheticPlant.Generate(PlantPresets.Stress, seed: 1, StartMonday);
        ScheduleSnapshot schedule = PlantSnapshot.From(plant, Berlin);
        DateTimeOffset horizonStart = PlantTime.StartOfDay(StartMonday, Berlin);
        DateTimeOffset twoWeeksEnd = PlantTime.StartOfDay(StartMonday.AddDays(14), Berlin);

        int[][] orderLotGroups = [.. GeneratedPlants.LotIdsByOrder(plant, schedule)];
        int placementId = 1;
        // Schedule all orders except the last one so the snapshot is loaded and one order remains unplaced.
        foreach (int[] orderLotIds in orderLotGroups.SkipLast(1))
        {
            OrderProposal proposal = ScheduleOrderAsap.Propose(schedule, new OrderProposalRequest(orderLotIds, horizonStart, Horizon));
            if (proposal.LotWithoutSlot is null)
            {
                foreach (ProposedPlacement placement in proposal.Placements)
                {
                    schedule = schedule.WithPlacement(placementId++, placement.LotId, placement.ResourceId, placement.PlannedStart, placement.PlannedEnd);
                }
            }
        }

        int[] unplacedOrderLots = orderLotGroups[^1];
        int unplacedLotId = unplacedOrderLots[0];
        SnapshotCalendar calendar = schedule.Calendars[0];

        // Warm up JIT before timing.
        _ = WorkingPeriods.Between(calendar, schedule.Holidays, Berlin, horizonStart, twoWeeksEnd);
        _ = PlacementRules.FindConflicts(schedule);
        _ = EarliestSlot.Find(schedule, new EarliestSlotRequest(unplacedLotId, null, horizonStart, Horizon));
        _ = ScheduleOrderAsap.Propose(schedule, new OrderProposalRequest(unplacedOrderLots, horizonStart, Horizon));

        double workingPeriodsMs = MeasureMs(() => WorkingPeriods.Between(calendar, schedule.Holidays, Berlin, horizonStart, twoWeeksEnd));
        double findConflictsMs = MeasureMs(() => PlacementRules.FindConflicts(schedule));
        double earliestSlotMs = MeasureMs(() => EarliestSlot.Find(schedule, new EarliestSlotRequest(unplacedLotId, null, horizonStart, Horizon)));
        double scheduleAsapMs = MeasureMs(() => ScheduleOrderAsap.Propose(schedule, new OrderProposalRequest(unplacedOrderLots, horizonStart, Horizon)));

        output.WriteLine($"Stress engine timings (placements={schedule.Placements.Count}, resources={schedule.Resources.Count}):");
        output.WriteLine($"  WorkingPeriods.Between (2w): {workingPeriodsMs:F2} ms");
        output.WriteLine($"  PlacementRules.FindConflicts: {findConflictsMs:F2} ms");
        output.WriteLine($"  EarliestSlot.Find: {earliestSlotMs:F2} ms");
        output.WriteLine($"  ScheduleOrderAsap.Propose: {scheduleAsapMs:F2} ms");

        Assert.True(workingPeriodsMs < EngineTargetMs, $"WorkingPeriods.Between took {workingPeriodsMs:F2} ms (target < {EngineTargetMs} ms).");
        Assert.True(findConflictsMs < EngineTargetMs, $"PlacementRules.FindConflicts took {findConflictsMs:F2} ms (target < {EngineTargetMs} ms).");
        Assert.True(earliestSlotMs < EngineTargetMs, $"EarliestSlot.Find took {earliestSlotMs:F2} ms (target < {EngineTargetMs} ms).");
        Assert.True(scheduleAsapMs < EngineTargetMs, $"ScheduleOrderAsap.Propose took {scheduleAsapMs:F2} ms (target < {EngineTargetMs} ms).");
    }

    private static double MeasureMs(Action action)
    {
        Stopwatch sw = Stopwatch.StartNew();
        action();
        sw.Stop();
        return sw.Elapsed.TotalMilliseconds;
    }
}
