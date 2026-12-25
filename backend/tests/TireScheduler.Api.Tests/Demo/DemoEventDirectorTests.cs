using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TireScheduler.Api.Demo;
using TireScheduler.Api.Modules.MasterData.Calendars;
using TireScheduler.Engine;

namespace TireScheduler.Api.Tests.Demo;

public sealed class DemoEventDirectorTests
{
    private sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }

    private static (DemoSandboxStore Store, ManualTimeProvider Clock) CreateStore(DateTimeOffset? startUtc = null)
    {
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
    public void Event_director_injects_rush_order_with_preview_and_commits_it()
    {
        (DemoSandboxStore store, ManualTimeProvider clock) = CreateStore();
        DemoSandbox sandbox = store.GetOrCreate(null, out _);
        DemoState state = sandbox.State;
        state.Clock.Update(clock.GetUtcNow(), DemoClockSpeed.Fast, interactionPaused: null);

        // Advance past the initial 20 virtual minute delay (4 real seconds at 300x).
        clock.Advance(TimeSpan.FromSeconds(5));
        state.AdvanceClock(clock.GetUtcNow());

        Assert.NotNull(state.EventDirector.PendingRushOrder);
        Assert.Contains(state.EventDirector.Events, e => e.Type == DemoFactoryEventType.RushOrderInjected);
        Assert.NotEmpty(state.EventDirector.PendingRushOrder.ProposedLots);

        int rushOrderId = state.EventDirector.PendingRushOrder.OrderId;

        // Advance past the rush preview window so it commits onto the live schedule.
        clock.Advance(TimeSpan.FromSeconds(5));
        state.AdvanceClock(clock.GetUtcNow());

        Assert.Null(state.EventDirector.PendingRushOrder);
        Assert.Contains(state.EventDirector.Events, e => e.Type == DemoFactoryEventType.RushOrderCommitted && e.OrderId == rushOrderId);

        // Every live lot of the rush order should now be placed without violating R1-R8.
        ScheduleSnapshot snapshot = state.BuildSnapshot(DemoState.LiveVersionId);
        Assert.Empty(PlacementRules.FindConflicts(snapshot));
    }

    [Fact]
    public void Breakdown_in_interactive_mode_pauses_clock_and_auto_reschedule_clears_r3_conflicts()
    {
        (DemoSandboxStore store, ManualTimeProvider clock) = CreateStore();
        DemoSandbox sandbox = store.GetOrCreate(null, out _);
        DemoState state = sandbox.State;
        state.EventDirector.AutoPilot = false;
        state.Clock.Update(clock.GetUtcNow(), DemoClockSpeed.Fast, interactionPaused: null);

        // Step forward deterministically until a breakdown with R3 conflicts fires.
        for (int i = 0; i < 40 && state.EventDirector.PendingConflict is null; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(5));
            state.AdvanceClock(clock.GetUtcNow());
        }

        DemoPendingConflict? pending = state.EventDirector.PendingConflict;
        Assert.NotNull(pending);
        Assert.False(pending.AutoPilotResolving);
        Assert.True(state.Clock.EventPaused);
        Assert.False(state.Clock.IsRunning);
        Assert.Contains(state.EventDirector.Events, e => e.Type == DemoFactoryEventType.MachineBreakdown && e.ConflictCount > 0);

        // Auto-reschedule runs bounded greedy EarliestSlotSearch and resumes playback.
        int moved = state.EventDirector.AutoReschedule(state, state.Clock.AnchorVirtualUtc, resumeClock: true);
        Assert.True(moved > 0);
        Assert.Null(state.EventDirector.PendingConflict);
        Assert.False(state.Clock.EventPaused);
        Assert.True(state.Clock.IsRunning);
        Assert.Contains(state.EventDirector.Events, e => e.Type == DemoFactoryEventType.AutoRescheduled);

        // No R3 conflicts remain on the moved lots.
        ScheduleSnapshot afterSnapshot = state.BuildSnapshot(DemoState.LiveVersionId);
        Assert.DoesNotContain(
            PlacementRules.FindConflicts(afterSnapshot),
            c => c.Violations.Any(v => v.Rule == "R3"));
    }

    [Fact]
    public void Breakdown_in_autopilot_mode_highlights_then_auto_reschedules_and_continues()
    {
        (DemoSandboxStore store, ManualTimeProvider clock) = CreateStore();
        DemoSandbox sandbox = store.GetOrCreate(null, out _);
        DemoState state = sandbox.State;
        state.EventDirector.AutoPilot = true;
        state.Clock.Update(clock.GetUtcNow(), DemoClockSpeed.Fast, interactionPaused: null);

        bool sawAutoPilotHighlight = false;
        bool sawAutoRescheduled = false;
        for (int i = 0; i < 60; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(2));
            state.AdvanceClock(clock.GetUtcNow());

            if (state.EventDirector.PendingConflict?.AutoPilotResolving == true)
            {
                sawAutoPilotHighlight = true;
            }

            if (state.EventDirector.Events.Any(e => e.Type == DemoFactoryEventType.AutoRescheduled))
            {
                sawAutoRescheduled = true;
                break;
            }
        }

        Assert.True(sawAutoPilotHighlight);
        Assert.True(sawAutoRescheduled);
        Assert.False(state.Clock.EventPaused);
        Assert.True(state.Clock.IsRunning);
    }

    [Fact]
    public void Same_seed_produces_identical_event_sequence()
    {
        DemoState RunWithSeed(int seed)
        {
            (DemoSandboxStore store, ManualTimeProvider clock) = CreateStore();
            DemoSandbox sandbox = store.GetOrCreate(null, out _);
            DemoState state = sandbox.State;
            state.EventDirector = DemoEventDirector.Create(seed);
            state.EventDirector.AutoPilot = true;
            state.Clock.Update(clock.GetUtcNow(), DemoClockSpeed.Fast, interactionPaused: null);

            for (int i = 0; i < 40; i++)
            {
                clock.Advance(TimeSpan.FromSeconds(4));
                state.AdvanceClock(clock.GetUtcNow());
            }

            return state;
        }

        DemoState a = RunWithSeed(42);
        DemoState b = RunWithSeed(42);

        Assert.Equal(
            a.EventDirector.Events.Select(e => (e.Type, e.Title, e.ConflictCount)),
            b.EventDirector.Events.Select(e => (e.Type, e.Title, e.ConflictCount)));
    }
}
