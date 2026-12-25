using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TireScheduler.Api.Demo;
using TireScheduler.Api.Errors;
using TireScheduler.Api.Modules.MasterData.Calendars;
using TireScheduler.Api.Modules.Scheduling;
using TireScheduler.Api.Queries.Dashboard;

namespace TireScheduler.Api.Tests.Demo;

public sealed class DemoSandboxTests
{
    private sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }

    private static (DemoSandboxStore Store, ManualTimeProvider Clock) CreateStore(int idleMinutes = 20, int maxSessions = 50)
    {
        ManualTimeProvider clock = new(new DateTimeOffset(2026, 12, 28, 8, 0, 0, TimeSpan.Zero));
        ServiceCollection services = new();
        IServiceScopeFactory scopeFactory = services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        IOptions<DemoOptions> demoOpts = Options.Create(new DemoOptions
        {
            Enabled = true,
            IdleTimeoutMinutes = idleMinutes,
            MaxSessions = maxSessions,
            TimeZone = "UTC",
        });
        IOptions<PlantOptions> plantOpts = Options.Create(new PlantOptions { TimeZone = "UTC" });
        DemoPlantTemplate template = new(scopeFactory, clock, demoOpts, plantOpts);
        return (new DemoSandboxStore(template, clock, demoOpts), clock);
    }

    [Fact]
    public void Idle_sandboxes_expire_after_configured_timeout()
    {
        (DemoSandboxStore store, ManualTimeProvider clock) = CreateStore(idleMinutes: 20);
        DemoSandbox sandbox = store.GetOrCreate(null, out bool created);
        Assert.True(created);
        Assert.Equal(1, store.ActiveCount);

        clock.Advance(TimeSpan.FromMinutes(19));
        Assert.NotNull(store.TryGet(sandbox.Id));

        clock.Advance(TimeSpan.FromMinutes(21));
        Assert.Null(store.TryGet(sandbox.Id));
        Assert.Equal(0, store.ActiveCount);
    }

    [Fact]
    public void Full_store_evicts_least_recently_used_sandbox()
    {
        (DemoSandboxStore store, ManualTimeProvider clock) = CreateStore(idleMinutes: 60, maxSessions: 2);
        DemoSandbox first = store.GetOrCreate(null, out _);
        clock.Advance(TimeSpan.FromMinutes(1));
        DemoSandbox second = store.GetOrCreate(null, out _);

        // Touch the first sandbox so the second becomes least recently used.
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.NotNull(store.TryGet(first.Id));

        clock.Advance(TimeSpan.FromMinutes(1));
        DemoSandbox third = store.GetOrCreate(null, out _);

        Assert.Equal(2, store.ActiveCount);
        Assert.NotNull(store.TryGet(first.Id));
        Assert.Null(store.TryGet(second.Id));
        Assert.NotNull(store.TryGet(third.Id));
    }

    [Fact]
    public void Reset_restores_fresh_state_without_affecting_other_sandboxes()
    {
        (DemoSandboxStore store, _) = CreateStore();
        DemoSandbox alice = store.GetOrCreate(null, out _);
        DemoSandbox bob = store.GetOrCreate(null, out _);

        DemoSchedulingHandler.CreateVersion(alice.State, new CreateScheduleVersionRequest { Name = "Alice Draft" });
        DemoSchedulingHandler.CreateVersion(bob.State, new CreateScheduleVersionRequest { Name = "Bob Draft" });

        Assert.Contains(alice.State.Versions, v => v.Name == "Alice Draft");
        Assert.Contains(bob.State.Versions, v => v.Name == "Bob Draft");

        store.Reset(alice.Id, out _);
        Assert.DoesNotContain(alice.State.Versions, v => v.Name == "Alice Draft");
        Assert.Contains(bob.State.Versions, v => v.Name == "Bob Draft");
    }

    [Fact]
    public void Scenario_lifecycle_diff_and_publish_work_purely_in_memory()
    {
        (DemoSandboxStore store, ManualTimeProvider clock) = CreateStore();
        DemoSandbox sandbox = store.GetOrCreate(null, out _);
        DateTimeOffset now = clock.GetUtcNow();

        ScheduleVersionResponse draft = DemoSchedulingHandler.CreateVersion(sandbox.State, new CreateScheduleVersionRequest { Name = "What-If" });
        Assert.False(draft.IsLive);
        Assert.True(draft.Actions.CanRename);
        Assert.True(draft.Actions.CanDelete);

        ApiProblemException protectedDelete = Assert.Throws<ApiProblemException>(() => DemoSchedulingHandler.DeleteVersion(sandbox.State, DemoState.LiveVersionId));
        Assert.Equal(ProblemCodes.LiveVersionProtected, protectedDelete.Code);

        ScenarioDiffResponse diff = DemoSchedulingHandler.GetDiff(sandbox.State, draft.Id, now);
        Assert.True(diff.CanPublish);
        Assert.Empty(diff.Deltas);

        PublishScheduleVersionResponse published = DemoSchedulingHandler.Publish(
            sandbox.State,
            draft.Id,
            new PublishScheduleVersionRequest { LiveFingerprint = diff.LiveFingerprint, DeleteScenarioAfterPublish = true },
            now);
        Assert.True(published.ScenarioDeleted);

        DashboardResponse dashboard = DemoSchedulingHandler.GetDashboard(sandbox.State, "live", now);
        Assert.True(dashboard.UnscheduledLotCount > 0);
    }
}
