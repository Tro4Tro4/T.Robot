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
        Assert.Null(CostOf(noRate)); Assert.Equal("Manca la tariffa per 1 notte", page.Lines.Single(x => x.PersonId == noRate).Note);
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
        await MigrationUpgradeTests.InsertLegacyEvent(db, ev); db.Add(person); await db.SaveChangesAsync(); db.ChangeTracker.Clear();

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

    [Fact]
    public async Task ChargesAddTouristTaxAndEnergyOfOccupiedApartmentsSharedByTheAdultsOfEachNight()
    {
        await using var factory = new LocalWebFactory(); using var scope = factory.Services.CreateScope();
        var provider = scope.ServiceProvider; var db = provider.GetRequiredService<TRobotDbContext>();
        var store = provider.GetRequiredService<ILocalStore>();
        var service = new AccommodationCostService(store, new LocalOperations(store, TimeProvider.System));
        var actor = factory.OrganizerPersonId; var eventId = factory.EventId;
        var first = await db.EventParticipants.SingleAsync(x => x.EventId == eventId); first.ChangeStatus(ParticipationStatus.Confirmed, Now);
        var second = Participant(db, eventId, "Secondo", ParticipationStatus.Confirmed);
        var late = Participant(db, eventId, "Arriva dopo", ParticipationStatus.Confirmed);
        var alone = Participant(db, eventId, "Altro appartamento", ParticipationStatus.Confirmed);
        var unassigned = Participant(db, eventId, "Senza appartamento", ParticipationStatus.Confirmed);
        var child = Participant(db, eventId, "Bambino", ParticipationStatus.Confirmed); var family = new Household(eventId, "Famiglia", Guid.NewGuid());
        db.AddRange(family, new HouseholdMember(eventId, family.Id, child, HouseholdMemberKind.Child, null, Guid.NewGuid())); Stay(db, eventId, child, 4);
        Stay(db, eventId, first.PersonId, 4); Stay(db, eventId, second, 4); Stay(db, eventId, unassigned, 4); Stay(db, eventId, alone, 4);
        var lateStay = new AttendanceStay(eventId, late); lateStay.Set(Arrival.AddDays(1), 3); db.Add(lateStay);
        var one = new LodgingApartment(Guid.NewGuid(), eventId, "Uno", null); var two = new LodgingApartment(Guid.NewGuid(), eventId, "Due", null);
        var roomOne = new LodgingRoom(Guid.NewGuid(), eventId, one.Id, "Camera", 4, null); var roomTwo = new LodgingRoom(Guid.NewGuid(), eventId, two.Id, "Camera", 4, null);
        db.AddRange(one, two, roomOne, roomTwo, new LodgingApartment(Guid.NewGuid(), eventId, "Vuoto", null));
        foreach (var id in new[] { first.PersonId, second, late, child }) db.Add(new LodgingAssignment(eventId, id, roomOne.Id));
        db.Add(new LodgingAssignment(eventId, alone, roomTwo.Id));
        await db.SaveChangesAsync();
        await service.SaveRateAsync(actor, eventId, 3, 150m, true); await service.SaveRateAsync(actor, eventId, 2, 100m, true);

        await Assert.ThrowsAsync<LocalValidationException>(() => service.SetChargesAsync(actor, eventId, 1m, 15m, 0, false));
        await Assert.ThrowsAsync<LocalValidationException>(() => service.SetChargesAsync(actor, eventId, -1m, 15m, 0, true));
        Assert.True(await service.SetChargesAsync(actor, eventId, 1m, 15m, 0, true));
        Assert.False(await service.SetChargesAsync(actor, eventId, 1m, 15m, 1, true));
        await Assert.ThrowsAsync<LocalConflictException>(() => service.SetChargesAsync(actor, eventId, 2m, 15m, 0, true));

        var page = await service.OverviewAsync(actor, eventId);
        AccommodationCostLine Line(Guid id) => page.Lines.Single(x => x.PersonId == id);
        // Notti 30/12, 31/12, 1/1: Uno e Due occupati = 30 a notte, adulti con camera 3, 4, 4: 10 + 7,5 + 7,5 = 25 per chi c'e' sempre.
        Assert.Equal(3m, Line(first.PersonId).TouristTax); Assert.Equal(25m, Line(first.PersonId).Energy); Assert.Equal(178m, Line(first.PersonId).Total);
        // Chi arriva il 31 ha 2 notti (31/12 e 1/1): 7,5 + 7,5 = 15; tassa 2; tariffa a 2 notti.
        Assert.Equal(15m, Line(late).Energy); Assert.Equal(2m, Line(late).TouristTax); Assert.Equal(117m, Line(late).Total);
        // Chi e' solo nel suo appartamento paga la stessa quota degli altri.
        Assert.Equal(25m, Line(alone).Energy);
        // Senza camera: energia da definire e totale provvisorio.
        Assert.Null(Line(unassigned).Energy); Assert.True(Line(unassigned).EnergyPending); Assert.Equal(153m, Line(unassigned).Total);
        // Il bambino non paga l'energia e non riduce la quota degli adulti; il terzo appartamento, vuoto, non si paga: 30 x 3 notti.
        Assert.Equal(0m, Line(child).Energy); Assert.Equal(78m, Line(child).Total); Assert.Equal(90m, page.Lines.Sum(x => x.Energy));
        Assert.Equal(1, page.EnergyPending); Assert.Equal(1m, page.TouristTaxPerNight); Assert.Equal(15m, page.EnergyPerApartmentNight);

        // Energia a zero: la voce non si applica e nessuno risulta in attesa.
        await service.SetChargesAsync(actor, eventId, 1m, 0m, 1, true);
        page = await service.OverviewAsync(actor, eventId);
        Assert.All(page.Lines, x => Assert.False(x.EnergyPending)); Assert.Equal(153m, Line(first.PersonId).Total);
    }

    [Fact]
    public async Task EnergySharesFollowEveryConfirmationAndStayChange()
    {
        await using var factory = new LocalWebFactory(); using var scope = factory.Services.CreateScope();
        var provider = scope.ServiceProvider; var db = provider.GetRequiredService<TRobotDbContext>();
        var store = provider.GetRequiredService<ILocalStore>();
        var service = new AccommodationCostService(store, new LocalOperations(store, TimeProvider.System));
        var actor = factory.OrganizerPersonId; var eventId = factory.EventId;
        var first = (await db.EventParticipants.SingleAsync(x => x.EventId == eventId)).PersonId;
        var absent = Participant(db, eventId, "Assente", ParticipationStatus.Absent); var undecided = Participant(db, eventId, "Indeciso", ParticipationStatus.Undecided);
        foreach (var id in new[] { first, absent, undecided }) Stay(db, eventId, id, 4);
        foreach (var id in new[] { first, absent, undecided })
        {
            var apartment = new LodgingApartment(Guid.NewGuid(), eventId, "Appartamento", null); var room = new LodgingRoom(Guid.NewGuid(), eventId, apartment.Id, "Camera", 2, null);
            db.AddRange(apartment, room, new LodgingAssignment(eventId, id, room.Id));
        }
        await db.SaveChangesAsync();
        await service.SaveRateAsync(actor, eventId, 3, 150m, true); await service.SetChargesAsync(actor, eventId, 0m, 15m, 0, true);
        async Task SetStatus(Guid id, ParticipationStatus status)
        { (await db.EventParticipants.SingleAsync(x => x.EventId == eventId && x.PersonId == id)).ChangeStatus(status, Now); await db.SaveChangesAsync(); }
        async Task Expect(params (Guid Id, decimal Energy)[] shares)
        {
            var lines = (await service.OverviewAsync(actor, eventId)).Lines; Assert.Equal(shares.Length, lines.Count);
            foreach (var (id, energy) in shares) Assert.Equal(energy, lines.Single(x => x.PersonId == id).Energy);
        }
        // Ognuno ha il suo appartamento, che si paga solo nelle notti in cui e' occupato da un confermato.
        await SetStatus(first, ParticipationStatus.Confirmed); await Expect((first, 45m));
        await SetStatus(absent, ParticipationStatus.Confirmed); await Expect((first, 45m), (absent, 45m));
        await SetStatus(undecided, ParticipationStatus.Confirmed); await Expect((first, 45m), (absent, 45m), (undecided, 45m));
        // Chi arriva un giorno dopo: la prima notte due appartamenti in due, poi tre in tre.
        (await db.Set<AttendanceStay>().SingleAsync(x => x.Id == undecided)).Set(Arrival.AddDays(1), 3); await db.SaveChangesAsync();
        await service.SaveRateAsync(actor, eventId, 2, 100m, true); await Expect((first, 45m), (absent, 45m), (undecided, 30m));
        // Due nello stesso appartamento: prima notte 15 in due, poi 30 in tre.
        var shared = (await db.Set<LodgingAssignment>().SingleAsync(x => x.PersonId == first)).RoomId;
        (await db.Set<LodgingAssignment>().SingleAsync(x => x.PersonId == absent)).SetRoom(shared); await db.SaveChangesAsync();
        await Expect((first, 27.5m), (absent, 27.5m), (undecided, 20m));
        // Una visita in giornata non dorme e non partecipa; chi rinuncia esce dal conteggio e libera l'appartamento.
        (await db.Set<AttendanceStay>().SingleAsync(x => x.Id == absent)).Set(Arrival, 1); await db.SaveChangesAsync();
        await Expect((first, 45m), (absent, 0m), (undecided, 30m));
        await SetStatus(undecided, ParticipationStatus.Absent); await Expect((first, 45m), (absent, 0m));
    }

    [Fact]
    public async Task ExtraChargesUpgradeKeepsExistingSettingsWithZeroCharges()
    {
        const string previous = "20261203213127_AccommodationCosts";
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await using var db = new TRobotDbContext(new DbContextOptionsBuilder<TRobotDbContext>().UseSqlite(connection).Options);
        await db.GetService<IMigrator>().MigrateAsync(previous);
        var ev = new Event("Evento sintetico", new(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc), "Europe/Rome"); await MigrationUpgradeTests.InsertLegacyEvent(db, ev); await db.SaveChangesAsync();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "INSERT INTO \"AccommodationPricingSettings\" (\"Id\", \"EventId\", \"Revision\", \"ChildPercent\") VALUES ('" + ev.Id.ToString().ToUpperInvariant() + "', '" + ev.Id.ToString().ToUpperInvariant() + "', 2, 40)";
            await command.ExecuteNonQueryAsync();
        }
        db.ChangeTracker.Clear();

        await db.GetService<IMigrator>().MigrateAsync();
        var settings = await db.Set<AccommodationPricingSettings>().AsNoTracking().SingleAsync();
        Assert.Equal(40, settings.ChildPercent); Assert.Equal(2, settings.Revision);
        Assert.Equal(0m, settings.TouristTaxPerNight); Assert.Equal(0m, settings.EnergyPerApartmentNight);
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
