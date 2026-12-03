using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TRobot.Domain;
using TRobot.Infrastructure.Persistence;

namespace TRobot.Tests;

public sealed class AccountAuditMigrationTests
{
    private const string PreviousMigration = "20261127142715_AttendanceStayModeAndQuestions";
    private static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task UpgradeKeepsExistingAuditsAndAcceptsTheNewAdministratorAndPasswordActions()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await using var db = new TRobotDbContext(new DbContextOptionsBuilder<TRobotDbContext>().UseSqlite(connection).Options);
        await db.GetService<IMigrator>().MigrateAsync(PreviousMigration);

        var person = new Person("Persona sintetica");
        var actor = new Person("Amministratore sintetico");
        db.AddRange(person, actor, new AccountAudit(person.Id, actor.Id, "OrganizerCreated", Now), new AccountAudit(actor.Id, null, "AdministratorInitialized", Now));
        await db.SaveChangesAsync();
        // Prima della migrazione le nuove azioni sono rifiutate dal vincolo.
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "INSERT INTO \"AccountAudits\" (\"Id\", \"PersonId\", \"Action\", \"OccurredAtUtc\") VALUES ('" + Guid.NewGuid() + "', '" + person.Id.ToString().ToUpperInvariant() + "', 'PasswordReset', '2026-12-03 12:00:00')";
            await Assert.ThrowsAsync<SqliteException>(() => command.ExecuteNonQueryAsync());
        }
        db.ChangeTracker.Clear();

        await db.GetService<IMigrator>().MigrateAsync();
        db.ChangeTracker.Clear();

        Assert.Equal(new[] { "AdministratorInitialized", "OrganizerCreated" }, await db.Set<AccountAudit>().AsNoTracking().Select(x => x.Action).OrderBy(x => x).ToListAsync());
        db.Add(new AccountAudit(person.Id, actor.Id, "AdministratorGranted", Now));
        db.Add(new AccountAudit(person.Id, actor.Id, "AdministratorRevoked", Now));
        db.Add(new AccountAudit(person.Id, actor.Id, "PasswordReset", Now));
        await db.SaveChangesAsync();
        Assert.Equal(5, await ScalarAsync(connection, "SELECT COUNT(*) FROM \"AccountAudits\""));
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "INSERT INTO \"AccountAudits\" (\"Id\", \"PersonId\", \"Action\", \"OccurredAtUtc\") VALUES ('" + Guid.NewGuid() + "', '" + person.Id.ToString().ToUpperInvariant() + "', 'Sconosciuta', '2026-12-03 12:00:00')";
            await Assert.ThrowsAsync<SqliteException>(() => command.ExecuteNonQueryAsync());
        }
        Assert.Equal("ok", await ScalarTextAsync(connection, "PRAGMA integrity_check"));
        Assert.Empty(await db.Database.SqlQueryRaw<string>("SELECT 'x' AS Value FROM pragma_foreign_key_check()").ToListAsync());
    }

    private static async Task<long> ScalarAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<string> ScalarTextAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (string)(await command.ExecuteScalarAsync())!;
    }
}
