using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TRobot.Domain;
using TRobot.Infrastructure.Persistence;

namespace TRobot.Tests;

public sealed class MealPlanAssignmentMigrationTests
{
    [Fact]
    public async Task AssignmentsUpgradeOnlyAddsAnEmptyTableAndKeepsEveryExistingRow()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True"); await connection.OpenAsync();
        await using var db = new TRobotDbContext(new DbContextOptionsBuilder<TRobotDbContext>().UseSqlite(connection).Options);
        await db.GetService<IMigrator>().MigrateAsync("20261226085346_MealPlan");
        var ev = new Event("Evento sintetico upgrade menu", DateTime.UtcNow); var person = new Person("Partecipante sintetico");
        db.AddRange(ev, person, new EventParticipant(ev.Id, person.Id),
            new MealProposal(ev.Id, person.Id, new(2030, 12, 31), MealKind.Dinner, "Piatto conservato", true, DateTime.UtcNow),
            new MealPlanItem(ev.Id, Guid.NewGuid(), null, new(2030, 12, 31), MealKind.Dinner, "Piatto già nel menu"));
        await db.SaveChangesAsync(); var before = await MealProposalMigrationTests.Rows(connection);
        await db.GetService<IMigrator>().MigrateAsync("20261229142638_MealPlanAssignments"); db.ChangeTracker.Clear();
        var after = await MealProposalMigrationTests.Rows(connection);
        Assert.Equal(before.Count + 1, after.Count); Assert.Empty(after["MealPlanAssignments"]);
        foreach (var table in before) Assert.Equal(table.Value, after[table.Key]);
        await using var command = connection.CreateCommand(); command.CommandText = "PRAGMA integrity_check";
        Assert.Equal("ok", await command.ExecuteScalarAsync()); command.CommandText = "PRAGMA foreign_key_check";
        await using var reader = await command.ExecuteReaderAsync(); Assert.False(await reader.ReadAsync());
    }
}
