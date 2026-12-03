using System.Net;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using TRobot.Application.Lodging;
using TRobot.Application.Local;
using TRobot.Domain;
using TRobot.Infrastructure.Persistence;
using LocalWebFactory = TRobot.Tests.WebFlowTests.LocalWebFactory;

namespace TRobot.Tests;

public sealed class AccommodationCostTests
{
    private static readonly DateTime Now = new(2026, 12, 30, 11, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Arrival = new(2026, 12, 30);

    [Theory]
    [InlineData(150, 50, 75)] [InlineData(130, 50, 65)] [InlineData(150, 0, 0)] [InlineData(150, 100, 150)] [InlineData(0.01, 50, 0.01)] [InlineData(100.01, 50, 50.01)]
    public void ChildShareIsAPercentageOfTheAdultRateRoundedToTheCent(decimal adult, int percent, decimal expected) =>
        Assert.Equal(expected, AccommodationCostRules.ChildShare(adult, percent));

    [Fact]
    public void DomainRejectsInvalidNightsAmountsAndPercentages()
    {
        var ev = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => new AccommodationRate(ev, Guid.NewGuid(), 0, 100m));
        Assert.Throws<ArgumentException>(() => new AccommodationRate(ev, Guid.NewGuid(), 31, 100m));
        Assert.Throws<ArgumentException>(() => new AccommodationRate(ev, Guid.NewGuid(), 3, -1m));
        Assert.Throws<ArgumentException>(() => new AccommodationRate(ev, Guid.NewGuid(), 3, 100.001m));
        var rate = new AccommodationRate(ev, Guid.NewGuid(), 3, 150m);
        Assert.False(rate.Update(150m)); Assert.Equal(0, rate.Revision);
        Assert.True(rate.Update(155m)); Assert.Equal(1, rate.Revision);
        var settings = new AccommodationPricingSettings(ev); Assert.Equal(50, settings.ChildPercent);
        Assert.Throws<ArgumentException>(() => settings.Update(101)); Assert.Throws<ArgumentException>(() => settings.Update(-1));
        Assert.True(settings.Update(40)); Assert.False(settings.Update(40));
    }

    [Fact]
    public async Task CostsFollowTheNightsOfEachConfirmedPersonAndHalveForChildren()
    {
        await using var factory = new LocalWebFactory(); using var scope = factory.Services.CreateScope();
        var provider = scope.ServiceProvider; var db = provider.GetRequiredService<TRobotDbContext>();
        var store = provider.GetRequiredService<ILocalStore>();
        var service = new AccommodationCostService(store, new LocalOperations(store, TimeProvider.System));
        var actor = factory.OrganizerPersonId; var eventId = factory.EventId;

        var adult3 = await db.EventParticipants.SingleAsync(x => x.EventId == eventId);
        adult3.ChangeStatus(ParticipationStatus.Confirmed, Now);
        var adult2 = Participant(db, eventId, "Adulto due notti", ParticipationStatus.Confirmed);
        var child3 = Participant(db, eventId, "Bambino tre notti", ParticipationStatus.Confirmed);
        var noStay = Participant(db, eventId, "Senza soggiorno", ParticipationStatus.Confirmed);
        var noRate = Participant(db, eventId, "Una notte", ParticipationStatus.Confirmed);
        var absent = Participant(db, eventId, "Assente", ParticipationStatus.Absent);
        var household = new Household(eventId, "Nucleo sintetico", Guid.NewGuid());
        db.Add(household);
        db.Add(new HouseholdMember(eventId, household.Id, adult3.PersonId, HouseholdMemberKind.Adult, null, Guid.NewGuid()));
        db.Add(new HouseholdMember(eventId, household.Id, child3, HouseholdMemberKind.Child, null, Guid.NewGuid()));
        Stay(db, eventId, adult3.PersonId, 4); Stay(db, eventId, adult2, 3); Stay(db, eventId, child3, 4); Stay(db, eventId, noRate, 2); Stay(db, eventId, absent, 4);
        await db.SaveChangesAsync();

        // Senza tariffe nessun costo, ma l'elenco dei confermati e' completo.
        var page = await service.OverviewAsync(actor, eventId);
        Assert.Equal(5, page.Lines.Count); Assert.All(page.Lines, x => Assert.Null(x.Cost)); Assert.Equal(0m, page.Total);

        await Assert.ThrowsAsync<LocalValidationException>(() => service.SaveRateAsync(actor, eventId, 3, 150m, false));
        Assert.True(await service.SaveRateAsync(actor, eventId, 3, 150m, true));
        Assert.True(await service.SaveRateAsync(actor, eventId, 2, 130m, true));
        Assert.False(await service.SaveRateAsync(actor, eventId, 2, 130m, true));
        Assert.Throws<ArgumentException>(() => AccommodationCostRules.Nights(0));
        await Assert.ThrowsAsync<LocalValidationException>(() => service.SaveRateAsync(actor, eventId, 31, 10m, true));

        page = await service.OverviewAsync(actor, eventId);
        decimal? CostOf(Guid id) => page.Lines.Single(x => x.PersonId == id).Cost;
        Assert.Equal(150m, CostOf(adult3.PersonId)); Assert.Equal(130m, CostOf(adult2)); Assert.Equal(75m, CostOf(child3));
        Assert.Null(CostOf(noStay)); Assert.Equal("Soggiorno da completare", page.Lines.Single(x => x.PersonId == noStay).Note);
        Assert.Null(CostOf(noRate)); Assert.Equal("Manca la tariffa per 1 notti", page.Lines.Single(x => x.PersonId == noRate).Note);
        Assert.DoesNotContain(page.Lines, x => x.PersonId == absent);
        Assert.Equal(355m, page.Total); Assert.Equal(2, page.WithoutCost);
        Assert.True(page.Lines.Single(x => x.PersonId == child3).IsChild);

        // Percentuale dei bambini: concorrenza ottimistica e conferma obbligatoria.
        await Assert.ThrowsAsync<LocalValidationException>(() => service.SetChildPercentAsync(actor, eventId, 40, 0, false));
        Assert.True(await service.SetChildPercentAsync(actor, eventId, 40, 0, true));
        Assert.False(await service.SetChildPercentAsync(actor, eventId, 40, 1, true));
        await Assert.ThrowsAsync<LocalConflictException>(() => service.SetChildPercentAsync(actor, eventId, 30, 0, true));
        page = await service.OverviewAsync(actor, eventId);
        Assert.Equal(60m, page.Lines.Single(x => x.PersonId == child3).Cost); Assert.Equal(40, page.ChildPercent);

        // Solo gli organizzatori dell'evento vedono o cambiano i costi, e le modifiche sono registrate.
        await Assert.ThrowsAsync<LocalAccessException>(() => service.OverviewAsync(Guid.NewGuid(), eventId));
        Assert.Equal(3, await db.Set<LocalAudit>().CountAsync(x => x.Module == "Lodging" && x.Action.StartsWith("Accommodation")));
        Assert.Equal(2, await db.Set<AccommodationRate>().CountAsync());
    }

    [Fact]
    public async Task PageRequiresLoginAndRejectsPostsWithoutAntiForgery()
    {
        await using var factory = new LocalWebFactory(); using var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        var anonymous = await client.GetAsync("/AccommodationCosts?eventId=" + factory.EventId);
        Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
        var post = await client.PostAsync("/AccommodationCosts/SaveRate", new FormUrlEncodedContent(new Dictionary<string, string>
        { ["EventId"] = factory.EventId.ToString(), ["Nights"] = "3", ["Amount"] = "150", ["Confirmed"] = "true" }));
        Assert.NotEqual(HttpStatusCode.OK, post.StatusCode);
    }

    [Fact]
    public async Task UpgradeAddsTheTablesAndKeepsExistingData()
    {
        const string previous = "20261203140243_AccountAuditAdminActions";
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await using var db = new TRobotDbContext(new DbContextOptionsBuilder<TRobotDbContext>().UseSqlite(connection).Options);
        await db.GetService<IMigrator>().MigrateAsync(previous);
        Assert.Equal(0, await Scalar(connection, "SELECT COUNT(*) FROM sqlite_master WHERE name IN ('AccommodationRates','AccommodationPricingSettings')"));
        var person = new Person("Persona sintetica"); var ev = new Event("Evento sintetico", new(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc), "Europe/Rome");
        db.AddRange(person, ev); await db.SaveChangesAsync(); db.ChangeTracker.Clear();

        await db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(1, await db.Set<Event>().CountAsync()); Assert.Equal(1, await db.Set<Person>().CountAsync());
        db.AddRange(new AccommodationRate(ev.Id, Guid.NewGuid(), 3, 150m), new AccommodationPricingSettings(ev.Id));
        await db.SaveChangesAsync();
        db.Add(new AccommodationRate(ev.Id, Guid.NewGuid(), 3, 99m));
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE \"AccommodationPricingSettings\" SET \"ChildPercent\" = 101";
            await Assert.ThrowsAsync<SqliteException>(() => command.ExecuteNonQueryAsync());
        }
        await using (var command = connection.CreateCommand())
        { command.CommandText = "PRAGMA integrity_check"; Assert.Equal("ok", (string)(await command.ExecuteScalarAsync())!); }
        Assert.Empty(await db.Database.SqlQueryRaw<string>("SELECT 'x' AS Value FROM pragma_foreign_key_check()").ToListAsync());
    }

    private static Guid Participant(TRobotDbContext db, Guid eventId, string name, ParticipationStatus status)
    {
        var person = new Person(name); var participation = new EventParticipant(eventId, person.Id);
        participation.ChangeStatus(status, Now); db.AddRange(person, participation); return person.Id;
    }

    private static void Stay(TRobotDbContext db, Guid eventId, Guid personId, int days)
    { var stay = new AttendanceStay(eventId, personId); stay.Set(Arrival, days); db.Add(stay); }

    private static async Task<long> Scalar(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand(); command.CommandText = sql; return (long)(await command.ExecuteScalarAsync())!;
    }
}
