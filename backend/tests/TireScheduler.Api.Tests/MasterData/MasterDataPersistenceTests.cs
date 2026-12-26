using System.Text.Json;
using TireScheduler.Api.Security;
using static TireScheduler.Api.Tests.TestData.MasterDataTestData;

namespace TireScheduler.Api.Tests.MasterData;

public sealed class MasterDataPersistenceTests(PostgresFixture postgres)
{
    [Fact]
    public async Task AC_40_new_database_has_one_plant_default_calendar_with_three_shifts_monday_to_friday()
    {
        await using SchedulerApiFactory factory = new(postgres.NewDatabaseConnectionString());
        using ApiSession admin = await factory.SignInAsRoleAsync(UserRole.Admin);

        JsonElement calendar = Assert.Single((await admin.GetJsonAsync(CalendarsPath)).EnumerateArray());

        Assert.True(calendar.GetProperty("isPlantDefault").GetBoolean());
        string[] workingDays = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday"];
        (string Start, string End)[] threeShifts = [("00:00", "08:00"), ("08:00", "16:00"), ("16:00", "24:00")];
        Assert.Equal(
            workingDays.SelectMany(day => threeShifts.Select(shift => (day, shift.Start, shift.End))),
            calendar.GetProperty("shifts").EnumerateArray().Select(s => (s.GetProperty("weekday").GetString()!, s.GetProperty("start").GetString()!, s.GetProperty("end").GetString()!)));
    }

    [Fact]
    public async Task AC_16_master_data_is_unchanged_after_a_restart()
    {
        string connectionString = postgres.NewDatabaseConnectionString();
        string machinesBeforeRestart;
        string productsBeforeRestart;
        await using (SchedulerApiFactory firstRun = new(connectionString))
        {
            using ApiSession admin = await firstRun.SignInAsRoleAsync(UserRole.Admin);
            int typeId = await CreateResourceTypeAsync(admin, "Curing press");
            await CreateResourceAsync(admin, "Press 1", typeId);
            await admin.PostAsync("/api/v1/products", new { code = "PS-205", name = "Passenger 205/55 R16", spec = "205/55 R16 91V" });
            machinesBeforeRestart = (await admin.GetJsonAsync("/api/v1/resources")).GetRawText();
            productsBeforeRestart = (await admin.GetJsonAsync("/api/v1/products")).GetRawText();
        }

        await using SchedulerApiFactory secondRun = new(connectionString);
        using ApiSession adminAfterRestart = await secondRun.SignInAsRoleAsync(UserRole.Admin);

        JsonElement machinesAfterRestart = await adminAfterRestart.GetJsonAsync("/api/v1/resources");
        Assert.Equal(1, machinesAfterRestart.GetArrayLength());
        Assert.Equal(machinesBeforeRestart, machinesAfterRestart.GetRawText());
        Assert.Equal(productsBeforeRestart, (await adminAfterRestart.GetJsonAsync("/api/v1/products")).GetRawText());
    }
}
