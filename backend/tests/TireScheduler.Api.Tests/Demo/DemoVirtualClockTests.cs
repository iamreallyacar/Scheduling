using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TireScheduler.Api.Demo;
using TireScheduler.Api.Errors;
using TireScheduler.Api.Modules.MasterData.Calendars;
using TireScheduler.Api.Modules.Orders;
using TireScheduler.Api.Modules.Scheduling;
using TireScheduler.Api.Queries.Dashboard;
using TireScheduler.Api.Queries.Machines;
using TireScheduler.Api.Queries.Orders;
using TireScheduler.Engine;
using UnavailabilityKind = TireScheduler.Api.Modules.Scheduling.UnavailabilityKind;

namespace TireScheduler.Api.Tests.Demo;

public sealed class DemoVirtualClockTests
{
    private sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }

    private static (DemoSandboxStore Store, ManualTimeProvider Clock) CreateStore(DateTimeOffset? startUtc = null)
    {
        // Default: Monday 05:30 UTC, 30 minutes before the default plant schedule starts at 06:00 UTC.
        ManualTimeProvider clock = new(startUtc ?? new DateTimeOffset(2026, 12, 28, 5, 30, 0, TimeSpan.Zero));
        ServiceCollection services = new();
        IServiceScopeFactory scopeFactory = services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        IOptions<DemoOptions> demoOpts = Options.Create(new DemoOptions
        {
            Enabled = true,
            IdleTimeoutMinutes = 60,
            MaxSessions = 50,
            TimeZone = "UTC",
        });
        IOptions<PlantOptions> plantOpts = Options.Create(new PlantOptions { TimeZone = "UTC" });
        DemoPlantTemplate template = new(scopeFactory, clock, demoOpts, plantOpts);
        return (new DemoSandboxStore(template, clock, demoOpts), clock);
    }

    [Fact]
    public void Clock_speeds_and_interaction_pause_advance_virtual_time_accurately()
    {
        (DemoSandboxStore store, ManualTimeProvider clock) = CreateStore();
        DemoSandbox sandbox = store.GetOrCreate(null, out _);
        DemoState state = sandbox.State;
        DateTimeOffset t0 = clock.GetUtcNow();

        Assert.Equal(DemoClockSpeed.RealTime, state.Clock.Speed);
        Assert.Equal(t0, state.Clock.AnchorVirtualUtc);

        // 1x: 10 real seconds = 10 virtual seconds
        clock.Advance(TimeSpan.FromSeconds(10));
        DateTimeOffset v1 = state.AdvanceClock(clock.GetUtcNow());
        Assert.Equal(t0.AddSeconds(10), v1);

        // Fast (300x): 10 real seconds = 50 virtual minutes
        state.Clock.Update(clock.GetUtcNow(), DemoClockSpeed.Fast, interactionPaused: null);
        clock.Advance(TimeSpan.FromSeconds(10));
        DateTimeOffset v2 = state.AdvanceClock(clock.GetUtcNow());
        Assert.Equal(v1.AddMinutes(50), v2);

        // Interaction pause freezes virtual time even while speed is Fast
        state.Clock.Update(clock.GetUtcNow(), speed: null, interactionPaused: true);
        Assert.False(state.Clock.IsRunning);
        Assert.Equal(0, state.Clock.EffectiveMultiplier);
        clock.Advance(TimeSpan.FromMinutes(2));
        DateTimeOffset v3 = state.AdvanceClock(clock.GetUtcNow());
        Assert.Equal(v2, v3);

        // Clearing interaction pause resumes Fast seamlessly
        state.Clock.Update(clock.GetUtcNow(), speed: null, interactionPaused: false);
        Assert.True(state.Clock.IsRunning);
        Assert.Equal(DemoClock.FastMultiplier, state.Clock.EffectiveMultiplier);
        clock.Advance(TimeSpan.FromSeconds(10));
        DateTimeOffset v4 = state.AdvanceClock(clock.GetUtcNow());
        Assert.Equal(v3.AddMinutes(50), v4);

        // Time-lapse (3600x): 2 real seconds = 2 virtual hours
        state.EventDirector.Enabled = false;
        state.Clock.Update(clock.GetUtcNow(), DemoClockSpeed.TimeLapse, interactionPaused: null);
        clock.Advance(TimeSpan.FromSeconds(2));
        DateTimeOffset v5 = state.AdvanceClock(clock.GetUtcNow());
        Assert.Equal(v4.AddHours(2), v5);

        // Paused: virtual time does not advance
        state.Clock.Update(clock.GetUtcNow(), DemoClockSpeed.Paused, interactionPaused: null);
        clock.Advance(TimeSpan.FromMinutes(5));
        DateTimeOffset v6 = state.AdvanceClock(clock.GetUtcNow());
        Assert.Equal(v5, v6);
    }

    [Fact]
    public void Live_progression_starts_and_completes_lots_and_updates_machine_and_order_statuses()
    {
        (DemoSandboxStore store, ManualTimeProvider clock) = CreateStore(new DateTimeOffset(2026, 12, 28, 5, 30, 0, TimeSpan.Zero));
        DemoSandbox sandbox = store.GetOrCreate(null, out _);
        DemoState state = sandbox.State;

        DemoPlacement firstPlacement = state.Placements
            .Where(p => p.VersionId == DemoState.LiveVersionId)
            .OrderBy(p => p.PlannedStart)
            .First();

        // Before PlannedStart (05:30 < 06:00): unstarted, machine Idle
        Assert.False(state.LotProgress.ContainsKey(firstPlacement.LotId));
        Assert.Equal(ResourceStatus.Idle, DemoSchedulingHandler.ComputeResourceStatus(state, firstPlacement.ResourceId, state.Clock.AnchorVirtualUtc));

        // Advance to 06:15 (inside first lot's span) using Fast (300x: 9 real seconds = 45 virtual minutes)
        state.Clock.Update(clock.GetUtcNow(), DemoClockSpeed.Fast, interactionPaused: null);
        clock.Advance(TimeSpan.FromSeconds(9));
        DateTimeOffset vMid = state.AdvanceClock(clock.GetUtcNow());
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 6, 15, 0, TimeSpan.Zero), vMid);

        Assert.True(state.LotProgress.TryGetValue(firstPlacement.LotId, out DemoLotProgress? prog));
        Assert.Equal(firstPlacement.PlannedStart, prog!.ActualStart);
        Assert.Null(prog.ActualEnd);
        Assert.Equal(ResourceStatus.Running, DemoSchedulingHandler.ComputeResourceStatus(state, firstPlacement.ResourceId, vMid));

        // Started lot is R8-immutable
        ApiProblemException r8 = Assert.Throws<ApiProblemException>(() =>
            DemoSchedulingHandler.PlaceLot(state, "live", firstPlacement.LotId, new LotPlacementRequest
            {
                ResourceId = firstPlacement.ResourceId,
                PlannedStart = firstPlacement.PlannedStart.AddHours(1),
            }));
        Assert.Equal(422, r8.Status);
        Assert.Contains(ViolationsOf(r8), v => v.Rule == "R8");

        // Advance past PlannedEnd of first lot using TimeLapse (1 real second = 1 virtual hour)
        state.EventDirector.Enabled = false;
        state.Clock.Update(clock.GetUtcNow(), DemoClockSpeed.TimeLapse, interactionPaused: null);
        TimeSpan remainingToEnd = firstPlacement.PlannedEnd - vMid;
        clock.Advance(TimeSpan.FromSeconds(Math.Ceiling(remainingToEnd.TotalHours)));
        DateTimeOffset vAfter = state.AdvanceClock(clock.GetUtcNow());
        Assert.True(vAfter >= firstPlacement.PlannedEnd);

        Assert.Equal(firstPlacement.PlannedEnd, state.LotProgress[firstPlacement.LotId].ActualEnd);
    }

    [Fact]
    public void Planned_maintenance_and_breakdowns_activate_and_clear_on_schedule()
    {
        (DemoSandboxStore store, ManualTimeProvider clock) = CreateStore(new DateTimeOffset(2026, 12, 28, 5, 30, 0, TimeSpan.Zero));
        DemoSandbox sandbox = store.GetOrCreate(null, out _);
        DemoState state = sandbox.State;

        // Default plant has planned maintenance on resource 6: 2026-12-29 08:00 -> 12:00 UTC
        DemoUnavailability planned = state.Unavailabilities.First(u => u.Kind == UnavailabilityKind.Planned);
        Assert.Equal(ResourceStatus.Idle, DemoSchedulingHandler.ComputeResourceStatus(state, planned.ResourceId, state.Clock.AnchorVirtualUtc));

        // Add a bounded breakdown on resource 8: 2026-12-28 07:00 -> 08:00 UTC
        DateTimeOffset bdStart = new(2026, 12, 28, 7, 0, 0, TimeSpan.Zero);
        DateTimeOffset bdEnd = new(2026, 12, 28, 8, 0, 0, TimeSpan.Zero);
        state.Unavailabilities.Add(new DemoUnavailability
        {
            Id = state.NextUnavailabilityId++,
            ResourceId = 8,
            Kind = UnavailabilityKind.Breakdown,
            Start = bdStart,
            End = bdEnd,
            Reason = "Sensor fault",
        });

        state.EventDirector.Enabled = false;
        state.Clock.Update(clock.GetUtcNow(), DemoClockSpeed.TimeLapse, interactionPaused: null);

        // Advance 2 hours -> 07:30 UTC: resource 8 is Down and appears in Dashboard.DownMachines
        clock.Advance(TimeSpan.FromSeconds(2));
        DateTimeOffset vDown = state.AdvanceClock(clock.GetUtcNow());
        Assert.Equal(ResourceStatus.Down, DemoSchedulingHandler.ComputeResourceStatus(state, 8, vDown));
        DashboardResponse dashDown = DemoSchedulingHandler.GetDashboard(state, "live", vDown);
        Assert.Contains(dashDown.DownMachines, m => m.Id == 8);

        // Advance 1 more hour -> 08:30 UTC: breakdown cleared, resource 8 no longer Down
        clock.Advance(TimeSpan.FromSeconds(1));
        DateTimeOffset vCleared = state.AdvanceClock(clock.GetUtcNow());
        Assert.NotEqual(ResourceStatus.Down, DemoSchedulingHandler.ComputeResourceStatus(state, 8, vCleared));
        DashboardResponse dashCleared = DemoSchedulingHandler.GetDashboard(state, "live", vCleared);
        Assert.DoesNotContain(dashCleared.DownMachines, m => m.Id == 8);

        // Advance to planned maintenance window (2026-12-29 09:00 UTC)
        double hoursToMaint = (planned.Start.AddHours(1) - vCleared).TotalHours;
        clock.Advance(TimeSpan.FromSeconds(hoursToMaint));
        DateTimeOffset vMaint = state.AdvanceClock(clock.GetUtcNow());
        Assert.Equal(ResourceStatus.Maintenance, DemoSchedulingHandler.ComputeResourceStatus(state, planned.ResourceId, vMaint));

        // Advance past planned maintenance end (2026-12-29 13:00 UTC)
        clock.Advance(TimeSpan.FromSeconds(4));
        DateTimeOffset vAfterMaint = state.AdvanceClock(clock.GetUtcNow());
        Assert.NotEqual(ResourceStatus.Maintenance, DemoSchedulingHandler.ComputeResourceStatus(state, planned.ResourceId, vAfterMaint));
    }

    [Fact]
    public void Conflicted_unstarted_lot_does_not_auto_start()
    {
        (DemoSandboxStore store, ManualTimeProvider clock) = CreateStore(new DateTimeOffset(2026, 12, 28, 5, 30, 0, TimeSpan.Zero));
        DemoSandbox sandbox = store.GetOrCreate(null, out _);
        DemoState state = sandbox.State;

        DemoPlacement first = state.Placements
            .Where(p => p.VersionId == DemoState.LiveVersionId)
            .OrderBy(p => p.PlannedStart)
            .First();

        // Inject a breakdown overlapping the first placement
        state.Unavailabilities.Add(new DemoUnavailability
        {
            Id = state.NextUnavailabilityId++,
            ResourceId = first.ResourceId,
            Kind = UnavailabilityKind.Breakdown,
            Start = first.PlannedStart,
            End = first.PlannedEnd,
            Reason = "Emergency stop",
        });

        state.EventDirector.Enabled = false;
        state.Clock.Update(clock.GetUtcNow(), DemoClockSpeed.TimeLapse, interactionPaused: null);
        clock.Advance(TimeSpan.FromSeconds(2)); // 07:30 UTC (past first.PlannedStart)
        state.AdvanceClock(clock.GetUtcNow());

        // Must stay unstarted so the planner can resolve the R3 conflict
        Assert.False(state.LotProgress.ContainsKey(first.LotId));
    }

    [Theory]
    [InlineData(42)]
    [InlineData(1337)]
    [InlineData(20260409)]
    public void Deterministic_seed_state_machine_preserves_invariants_and_never_produces_future_timestamps(int seed)
    {
        Random rng = new(seed);
        (DemoSandboxStore store, ManualTimeProvider clock) = CreateStore(new DateTimeOffset(2026, 12, 28, 5, 30, 0, TimeSpan.Zero));
        DemoSandbox sandbox = store.GetOrCreate(null, out _);
        DemoState state = sandbox.State;

        DemoClockSpeed[] speeds = [DemoClockSpeed.Paused, DemoClockSpeed.RealTime, DemoClockSpeed.Fast, DemoClockSpeed.TimeLapse];
        DateTimeOffset prevVirtualNow = state.Clock.AnchorVirtualUtc;
        bool injectedUnavailability = false;

        for (int step = 0; step < 220; step++)
        {
            int action = rng.Next(100);
            DateTimeOffset realNow = clock.GetUtcNow();

            if (action < 20)
            {
                // Change clock speed
                DemoClockSpeed nextSpeed = speeds[rng.Next(speeds.Length)];
                DateTimeOffset vNow = state.Clock.Update(realNow, nextSpeed, interactionPaused: null);
                DemoSimulation.AdvanceTo(state, vNow);
            }
            else if (action < 35)
            {
                // Toggle interaction pause
                bool nextPaused = rng.Next(2) == 0;
                DateTimeOffset vNow = state.Clock.Update(realNow, speed: null, interactionPaused: nextPaused);
                DemoSimulation.AdvanceTo(state, vNow);
            }
            else if (action < 70)
            {
                // Advance real time by 1 second to 5 minutes
                bool wasRunning = state.Clock.IsRunning;
                DateTimeOffset beforeAdvance = state.Clock.AnchorVirtualUtc;
                int seconds = rng.Next(1, 300);
                clock.Advance(TimeSpan.FromSeconds(seconds));
                DateTimeOffset afterAdvance = state.AdvanceClock(clock.GetUtcNow());

                if (!wasRunning)
                {
                    Assert.Equal(beforeAdvance, afterAdvance);
                }
                else
                {
                    Assert.True(afterAdvance > beforeAdvance);
                }
            }
            else if (action < 80)
            {
                // Try placing an unscheduled lot via earliest-slot
                DateTimeOffset vNow = state.AdvanceClock(realNow);
                IReadOnlyList<TireScheduler.Api.Queries.Schedule.UnscheduledLotResponse> unscheduled =
                    DemoSchedulingHandler.ListUnscheduledLots(state, "live");
                if (unscheduled.Count > 0)
                {
                    int targetLotId = unscheduled[rng.Next(unscheduled.Count)].Id;
                    try
                    {
                        EarliestSlotResponse slot = DemoSchedulingHandler.FindEarliestSlot(state, "live", targetLotId, null, null, vNow);
                        DemoSchedulingHandler.PlaceLot(state, "live", targetLotId, new LotPlacementRequest
                        {
                            ResourceId = slot.Resource.Id,
                            PlannedStart = slot.PlannedStart,
                        });
                    }
                    catch (ApiProblemException)
                    {
                        // Expected if no slot or R4/R8 rejection
                    }
                }
            }
            else if (action < 88)
            {
                // Verify R8: attempting to move a started lot must always be rejected
                DateTimeOffset vNow = state.AdvanceClock(realNow);
                int? startedLotId = state.LotProgress.Keys.FirstOrDefault();
                if (startedLotId is > 0)
                {
                    DemoPlacement? livePlacement = state.Placements.FirstOrDefault(p => p.VersionId == DemoState.LiveVersionId && p.LotId == startedLotId.Value);
                    if (livePlacement is not null)
                    {
                        ApiProblemException ex = Assert.Throws<ApiProblemException>(() =>
                            DemoSchedulingHandler.PlaceLot(state, "live", startedLotId.Value, new LotPlacementRequest
                            {
                                ResourceId = livePlacement.ResourceId,
                                PlannedStart = DemoSchedulingHandler.CeilToMinute(vNow).AddHours(2),
                            }));
                        Assert.Equal(422, ex.Status);
                        Assert.Contains(ViolationsOf(ex), v => v.Rule == "R8");
                    }
                }
            }
            else if (action < 94)
            {
                // Inject a temporary breakdown or planned maintenance on a random machine
                DateTimeOffset vNow = state.AdvanceClock(realNow);
                DateTimeOffset start = DemoSchedulingHandler.FloorToMinute(vNow).AddHours(rng.Next(1, 12));
                int resourceId = state.Resources[rng.Next(state.Resources.Count)].Id;
                state.Unavailabilities.Add(new DemoUnavailability
                {
                    Id = state.NextUnavailabilityId++,
                    ResourceId = resourceId,
                    Kind = rng.Next(2) == 0 ? UnavailabilityKind.Breakdown : UnavailabilityKind.Planned,
                    Start = start,
                    End = start.AddHours(rng.Next(1, 4)),
                    Reason = $"Chaos event {step}",
                });
                injectedUnavailability = true;
            }
            else
            {
                // Exercise dashboard & timeline queries at virtual time
                DateTimeOffset vNow = state.AdvanceClock(realNow);
                _ = DemoSchedulingHandler.GetDashboard(state, "live", vNow);
                _ = DemoSchedulingHandler.GetTimeline(state, "live", null, 14, vNow);
            }

            // Assert all invariants after every step
            DateTimeOffset currentVirtualNow = state.Clock.AnchorVirtualUtc;
            Assert.True(currentVirtualNow >= prevVirtualNow, $"Virtual clock went backwards at step {step}.");
            prevVirtualNow = currentVirtualNow;

            DateTimeOffset maxAllowedMinute = DemoSchedulingHandler.FloorToMinute(currentVirtualNow);
            foreach (DemoLotProgress prog in state.LotProgress.Values)
            {
                Assert.Equal(TimeSpan.Zero, prog.ActualStart.Offset);
                Assert.Equal(0, prog.ActualStart.Second);
                Assert.Equal(0, prog.ActualStart.Millisecond);
                Assert.True(prog.ActualStart <= maxAllowedMinute, $"ActualStart {prog.ActualStart} is in the future of {maxAllowedMinute} at step {step}.");

                if (prog.ActualEnd is { } actualEnd)
                {
                    Assert.Equal(TimeSpan.Zero, actualEnd.Offset);
                    Assert.Equal(0, actualEnd.Second);
                    Assert.Equal(0, actualEnd.Millisecond);
                    Assert.True(actualEnd > prog.ActualStart, $"ActualEnd {actualEnd} <= ActualStart {prog.ActualStart} at step {step}.");
                    Assert.True(actualEnd <= maxAllowedMinute, $"ActualEnd {actualEnd} is in the future of {maxAllowedMinute} at step {step}.");
                }
            }

            // Live schedule must never violate non-R3 rules (R1, R2, R4, R6, R8); R3 conflicts are
            // only allowed after an unavailability has been injected into the chaos run.
            IReadOnlyList<PlacementConflict> conflicts = PlacementRules.FindConflicts(state.BuildSnapshot(DemoState.LiveVersionId));
            if (!injectedUnavailability)
            {
                Assert.Empty(conflicts);
            }
            else
            {
                Assert.All(conflicts, conflict =>
                    Assert.All(conflict.Violations, violation => Assert.Equal("R3", violation.Rule)));
            }

            // Machine status precedence check: Down > Maintenance > Running > Idle
            foreach (DemoResource resource in state.Resources)
            {
                ResourceStatus status = DemoSchedulingHandler.ComputeResourceStatus(state, resource.Id, currentVirtualNow);
                bool hasBreakdown = state.Unavailabilities.Any(u => u.ResourceId == resource.Id && u.Kind == UnavailabilityKind.Breakdown && u.Start <= currentVirtualNow && (u.End is null || u.End > currentVirtualNow));
                bool hasPlanned = state.Unavailabilities.Any(u => u.ResourceId == resource.Id && u.Kind == UnavailabilityKind.Planned && u.Start <= currentVirtualNow && (u.End is null || u.End > currentVirtualNow));
                bool hasRunning = state.Placements.Any(p =>
                    p.VersionId == DemoState.LiveVersionId
                    && p.ResourceId == resource.Id
                    && state.LotProgress.TryGetValue(p.LotId, out DemoLotProgress? lp)
                    && lp.ActualEnd is null);

                ResourceStatus expected = hasBreakdown ? ResourceStatus.Down
                    : hasPlanned ? ResourceStatus.Maintenance
                    : hasRunning ? ResourceStatus.Running
                    : ResourceStatus.Idle;
                Assert.Equal(expected, status);
            }
        }
    }

    private static IReadOnlyList<RuleViolationResponse> ViolationsOf(ApiProblemException ex)
    {
        Assert.NotNull(ex.Extensions);
        Assert.True(ex.Extensions.TryGetValue("violations", out object? raw));
        return Assert.IsAssignableFrom<IReadOnlyList<RuleViolationResponse>>(raw);
    }
}
