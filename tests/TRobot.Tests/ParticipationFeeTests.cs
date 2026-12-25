using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using TRobot.Application.Attendance;
using TRobot.Application.Local;
using TRobot.Application.WhatsApp;
using TRobot.Domain;
using TRobot.Infrastructure.Persistence;
using LocalWebFactory = TRobot.Tests.WebFlowTests.LocalWebFactory;

namespace TRobot.Tests;

public sealed class ParticipationFeeTests
{
    private static readonly DateTime Now = new(2026, 12, 19, 10, 0, 0, DateTimeKind.Utc);

    private static ParticipationFeeService Service(IServiceProvider p)
    { var store = p.GetRequiredService<ILocalStore>(); return new(store, new LocalOperations(store, TimeProvider.System)); }

    [Fact]
    public void DomainValidatesAmountsAndKeepsRevisionOnUnchangedValues()
    {
        Assert.Equal(40m, ParticipationFeeRules.Amount(40m));
        Assert.Throws<ArgumentException>(() => ParticipationFeeRules.Amount(-1m));
        Assert.Throws<ArgumentException>(() => ParticipationFeeRules.Amount(10.005m));
        Assert.Throws<ArgumentException>(() => ParticipationFeeRules.Amount(100001m));
        Assert.Equal(50m, ParticipationFeeRules.Total(40m, 20m, false, 10m));
        Assert.Equal(30m, ParticipationFeeRules.Total(40m, 20m, true, 10m));
        Assert.Equal(20m, ParticipationFeeRules.Total(40m, 20m, true, 0m));

        var settings = new ParticipationFeeSettings(Guid.NewGuid());
        Assert.Equal(0m, settings.AdultAmount); Assert.Equal(0, settings.Revision);
        Assert.True(settings.Update(40m, 20m)); Assert.Equal(1, settings.Revision);
        Assert.False(settings.Update(40m, 20m)); Assert.Equal(1, settings.Revision);
        Assert.Throws<ArgumentException>(() => settings.Update(40m, -1m));

        // Il costo vive sulla risposta: nessuna parola chiave, vale per qualunque domanda.
        var option = new AttendanceQuestionOption(Guid.NewGuid(), Guid.NewGuid(), "Qualsiasi risposta", 0);
        Assert.Equal(0m, option.Surcharge);
        Assert.True(option.SetSurcharge(12.5m)); Assert.Equal(1, option.Revision);
        Assert.False(option.SetSurcharge(12.5m)); Assert.Equal(12.5m, option.Surcharge);
        Assert.Throws<ArgumentException>(() => option.SetSurcharge(1.234m));
    }

    [Fact]
    public async Task FeesAddTheCostOfChosenAnswersAndFlagMissingReplies()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var db = p.GetRequiredService<TRobotDbContext>(); var fees = Service(p);
        var actor = f.OrganizerPersonId; var eventId = f.EventId;
        var sender = (await db.EventParticipants.SingleAsync(x => x.EventId == eventId)).PersonId;

        var household = new Household(eventId, "Nucleo quote", Guid.NewGuid()); db.Add(household);
        var adultCat = Person(db, eventId, "Adulto con costo", ParticipationStatus.Confirmed, household, HouseholdMemberKind.Adult);
        var adultWalk = Person(db, eventId, "Adulto senza costo", ParticipationStatus.Confirmed, household, HouseholdMemberKind.Adult);
        var childCat = Person(db, eventId, "Bimbo con costo", ParticipationStatus.Confirmed, household, HouseholdMemberKind.Child);
        var childWalk = Person(db, eventId, "Bimbo senza costo", ParticipationStatus.Confirmed, household, HouseholdMemberKind.Child);
        var unclassified = Person(db, eventId, "Senza nucleo", ParticipationStatus.Confirmed);
        var undecided = Person(db, eventId, "Forse", ParticipationStatus.Undecided);
        var absent = Person(db, eventId, "Assente", ParticipationStatus.Absent);
        var senderRow = await db.EventParticipants.SingleAsync(x => x.EventId == eventId);
        senderRow.ChangeStatus(ParticipationStatus.Confirmed, Now);
        await db.SaveChangesAsync();

        var question = new AttendanceQuestion(eventId, "Come sali?", 0);
        var walkOption = new AttendanceQuestionOption(eventId, question.Id, "A piedi", 0);
        var catOption = new AttendanceQuestionOption(eventId, question.Id, "Con il gatto", 1);
        db.AddRange(question, walkOption, catOption);
        await db.SaveChangesAsync();
        // La semantica della risposta si marca dal portale: nessun confronto sul testo dell'opzione.
        Assert.False(await fees.SetOptionCostAsync(actor, eventId, walkOption.Id, 0m, 0, true));
        Assert.True(await fees.SetOptionCostAsync(actor, eventId, catOption.Id, 10m, 0, true));
        Assert.False(await fees.SetOptionCostAsync(actor, eventId, catOption.Id, 10m, 1, true));
        await Assert.ThrowsAsync<LocalValidationException>(() => fees.SetOptionCostAsync(actor, eventId, catOption.Id, 5m, 1, false));

        foreach (var (person, option) in new[] { (sender, catOption.Id), (adultCat, catOption.Id), (adultWalk, walkOption.Id),
            (childCat, catOption.Id), (childWalk, walkOption.Id) })
            db.Add(new AttendanceAnswer(eventId, person, question.Id, option, sender, Now));
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<LocalValidationException>(() => fees.SetFeesAsync(actor, eventId, 40m, 20m, 0, false));
        Assert.True(await fees.SetFeesAsync(actor, eventId, 40m, 20m, 0, true));
        Assert.False(await fees.SetFeesAsync(actor, eventId, 40m, 20m, 1, true));
        await Assert.ThrowsAsync<LocalConflictException>(() => fees.SetFeesAsync(actor, eventId, 30m, 20m, 0, true));

        var page = await fees.OverviewAsync(actor, eventId);
        Assert.True(page.Configured); Assert.Equal(40m, page.AdultAmount); Assert.Equal(20m, page.ChildAmount);
        Assert.Equal(6, page.Lines.Count);
        Assert.Equal(4, page.Adults); Assert.Equal(2, page.Children); Assert.Equal(3, page.WithSurcharge); Assert.Equal(1, page.Pending);
        Assert.Equal(230m, page.Total);
        Assert.Equal(1, page.Undecided); Assert.Equal(1, page.Absent);
        Assert.DoesNotContain(page.Lines, x => x.PersonId == undecided || x.PersonId == absent);
        ParticipationFeeLine Line(Guid id) => page.Lines.Single(x => x.PersonId == id);
        Assert.Equal(50m, Line(sender).Amount); Assert.True(Line(sender).HasSurcharge); Assert.Equal(10m, Line(sender).Surcharge);
        Assert.Equal(50m, Line(adultCat).Amount);
        Assert.Equal(40m, Line(adultWalk).Amount);
        Assert.Equal(30m, Line(childCat).Amount); Assert.True(Line(childCat).IsChild);
        Assert.Equal(20m, Line(childWalk).Amount);
        // Risposta mancante a una domanda con costi: nessun supplemento, persona da definire e totale provvisorio.
        Assert.Equal(40m, Line(unclassified).Amount); Assert.True(Line(unclassified).SurchargePending);
        Assert.Contains("da definire", Line(unclassified).Note);

        await Assert.ThrowsAsync<LocalAccessException>(() => fees.OverviewAsync(Guid.NewGuid(), eventId));
        Assert.Equal(2, await db.Set<LocalAudit>().CountAsync(x => x.Module == "Attendance" &&
            (x.Action == "ParticipationFeesChanged" || x.Action == "QuestionOptionCostChanged")));
    }

    [Fact]
    public async Task PageShowsCalculatedTotalsAndRejectsPostsWithoutAntiForgery()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var db = p.GetRequiredService<TRobotDbContext>(); var fees = Service(p);
        (await db.EventParticipants.SingleAsync(x => x.EventId == f.EventId)).ChangeStatus(ParticipationStatus.Confirmed, Now);
        var question = new AttendanceQuestion(f.EventId, "Come sali?", 0);
        db.AddRange(question, new AttendanceQuestionOption(f.EventId, question.Id, "Con il gatto", 0));
        await db.SaveChangesAsync();
        await fees.SetFeesAsync(f.OrganizerPersonId, f.EventId, 40m, 20m, 0, true);

        using var anonymous = f.CreateClient(new() { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.Redirect, (await anonymous.GetAsync("/Stays?eventId=" + f.EventId)).StatusCode);
        var post = await anonymous.PostAsync("/Stays/Fees", new FormUrlEncodedContent(new Dictionary<string, string>
        { ["EventId"] = f.EventId.ToString(), ["Adult"] = "40", ["Child"] = "20", ["Revision"] = "1", ["Confirmed"] = "true" }));
        Assert.NotEqual(HttpStatusCode.OK, post.StatusCode);

        using var client = f.CreateClient();
        var token = Token(await client.GetStringAsync("/Access/Login"));
        await client.PostAsync("/Access/Login", Form(("UserName", LocalWebFactory.UserName), ("Password", LocalWebFactory.Password),
            ("__RequestVerificationToken", token)));
        var html = await client.GetStringAsync("/Stays?eventId=" + f.EventId);
        Assert.Contains("Quote di partecipazione", html);
        Assert.Contains("id=\"participation-total\">40.00<", html);
        Assert.Contains("Salva costo", html);
        Assert.Contains("Domande aggiuntive", html);
    }

    [Fact]
    public async Task UpgradeAddsTheTableAndTheSurchargeFlagWithoutTouchingAnswers()
    {
        const string previous = "20261203221404_AccommodationExtraCharges";
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await using var db = new TRobotDbContext(new DbContextOptionsBuilder<TRobotDbContext>().UseSqlite(connection).Options);
        await db.GetService<IMigrator>().MigrateAsync(previous);
        Assert.Equal(0, await Scalar(connection, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'ParticipationFeeSettings'"));
        var ev = new Event("Evento sintetico", new(2026, 12, 19, 0, 0, 0, DateTimeKind.Utc), "Europe/Rome");
        var question = new AttendanceQuestion(ev.Id, "Come sali?", 0);
        await MigrationUpgradeTests.InsertLegacyEvent(db, ev); db.Add(question);
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        // Risposta precedente alla migrazione: la colonna del supplemento non esiste ancora.
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "INSERT INTO \"AttendanceQuestionOptions\" (\"Id\", \"EventId\", \"QuestionId\", \"Text\", \"Position\", \"Revision\") VALUES ('"
                + Guid.NewGuid().ToString().ToUpperInvariant() + "', '" + ev.Id.ToString().ToUpperInvariant() + "', '"
                + question.Id.ToString().ToUpperInvariant() + "', 'Con il gatto', 1, 0)";
            await command.ExecuteNonQueryAsync();
        }

        await db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(1, await db.Set<Event>().CountAsync());
        var migrated = await db.Set<AttendanceQuestionOption>().AsNoTracking().SingleAsync();
        Assert.Equal("Con il gatto", migrated.Text); Assert.Equal(0m, migrated.Surcharge);
        db.Add(new ParticipationFeeSettings(ev.Id));
        await db.SaveChangesAsync();
        Assert.Equal(1, await db.Set<ParticipationFeeSettings>().CountAsync());
        await using (var command = connection.CreateCommand())
        { command.CommandText = "PRAGMA integrity_check"; Assert.Equal("ok", (string)(await command.ExecuteScalarAsync())!); }
        Assert.Empty(await db.Database.SqlQueryRaw<string>("SELECT 'x' AS Value FROM pragma_foreign_key_check()").ToListAsync());
    }

    private static Guid Person(TRobotDbContext db, Guid eventId, string name, ParticipationStatus status,
        Household? household = null, HouseholdMemberKind kind = HouseholdMemberKind.Adult)
    {
        var person = new Person(name); var participation = new EventParticipant(eventId, person.Id);
        participation.ChangeStatus(status, Now); db.AddRange(person, participation);
        if (household is not null) db.Add(new HouseholdMember(eventId, household.Id, person.Id, kind, null, Guid.NewGuid()));
        return person.Id;
    }

    private static string Token(string html) => WebUtility.HtmlDecode(
        Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);

    private static FormUrlEncodedContent Form(params (string Key, string Value)[] fields) =>
        new(fields.Select(x => new KeyValuePair<string, string>(x.Key, x.Value)));

    private static async Task<long> Scalar(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand(); command.CommandText = sql;
        return (long)(await command.ExecuteScalarAsync())!;
    }
}

public sealed partial class WhatsAppIntegrationTests
{
    [Fact]
    public async Task SummaryAndPrivateCostIncludeTheParticipationFeeAndTheAnswerCosts()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var service = Service(p, new FakeGateway(), new Clock()); var sender = await Activate(p, f, service);
        var db = p.GetRequiredService<TRobotDbContext>(); var fees = ParticipationFeeTestsService(p);
        var question = await service.AddAttendanceQuestionAsync(f.OrganizerPersonId, f.EventId, "Come sali?", "A piedi\nCon il gatto", true);
        var option = await db.Set<AttendanceQuestionOption>().SingleAsync(x => x.QuestionId == question && x.Text == "Con il gatto");
        Assert.True(await fees.SetOptionCostAsync(f.OrganizerPersonId, f.EventId, option.Id, 10m, 0, true));
        (await db.EventParticipants.SingleAsync()).ChangeStatus(ParticipationStatus.Confirmed, Now);
        db.Add(new AttendanceAnswer(f.EventId, sender, question, option.Id, sender, Now));
        await db.SaveChangesAsync();
        await fees.SetFeesAsync(f.OrganizerPersonId, f.EventId, 40m, 20m, 0, true);

        var summary = (await service.IncomingAsync(Incoming("!riepilogo", "fees-summary"))).ReplyText!;
        Assert.Contains("Quote di partecipazione", summary); Assert.Contains("Con supplemento: 1", summary);
        Assert.Contains("Totale: 50 €", summary); Assert.DoesNotContain("NOME INDIVIDUALE PRIVATO", summary);
        Assert.True(summary.Length < 2000);

        var cost = (await service.IncomingAsync(Incoming("!costo", "fees-cost"))).ReplyText!;
        Assert.Contains("Quota di partecipazione: 50 €", cost); Assert.Contains("Adulto: 40 €", cost);
        Assert.Contains("Supplemento risposte: 10 €", cost); Assert.Contains("Totale per te: 50 €", cost);
    }

    private static TRobot.Application.Attendance.ParticipationFeeService ParticipationFeeTestsService(IServiceProvider p)
    { var store = p.GetRequiredService<ILocalStore>(); return new(store, new LocalOperations(store, TimeProvider.System)); }
}
