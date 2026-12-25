using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TRobot.Application.Local;
using TRobot.Application.WhatsApp;
using TRobot.Domain;
using TRobot.Infrastructure.Persistence;
using LocalWebFactory = TRobot.Tests.WebFlowTests.LocalWebFactory;

namespace TRobot.Tests;

public sealed partial class WhatsAppIntegrationTests
{
    private static Task<Guid> AddHikeQuestion(WhatsAppService service, LocalWebFactory f) =>
        service.AddAttendanceQuestionAsync(f.OrganizerPersonId, f.EventId, "Come sali alla baita?", "A piedi\nCon il gatto delle nevi", true);

    [Fact]
    public async Task DayVisitHasClearTextsAndNoLodgingCost()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var service = Service(p, new FakeGateway(), new Clock()); var person = await Activate(p, f, service);
        await p.GetRequiredService<TRobot.Application.Lodging.AccommodationCostService>().SaveRateAsync(f.OrganizerPersonId, f.EventId, 2, 130m, true);
        await service.IncomingAsync(Incoming("!presenza si", "day-1"));
        Assert.Contains("scrivi 1", (await service.IncomingAsync(Incoming("31/12", "day-2"))).ReplyText);
        var summary = (await service.IncomingAsync(Incoming("1", "day-3"))).ReplyText!;
        Assert.Contains("in giornata, senza dormire", summary); Assert.Contains("Confermi la visita in giornata?", summary);
        Assert.DoesNotContain("notti", summary); Assert.DoesNotContain("1 giorni", summary);
        Assert.Contains("Presenza in giornata salvata", (await service.IncomingAsync(Incoming("si", "day-4"))).ReplyText);
        Assert.Contains("in giornata, senza dormire", (await service.IncomingAsync(Incoming("!presenza modifica", "day-5"))).ReplyText);
        var cost = await service.IncomingAsync(Incoming("!costo", "day-6"));
        Assert.True(cost.ReplyPrivately); Assert.Contains("Alloggio: 0 €", cost.ReplyText); Assert.Contains("Totale per te: 0 €", cost.ReplyText);
        Assert.DoesNotContain("da definire", cost.ReplyText); Assert.DoesNotContain("provvisorio", cost.ReplyText);
        var line = (await p.GetRequiredService<TRobot.Application.Lodging.AccommodationCostService>().OverviewAsync(f.OrganizerPersonId, f.EventId)).Lines.Single(x => x.PersonId == person);
        Assert.Equal(0m, line.Total); Assert.Equal(0, line.Nights);
    }

    [Fact]
    public async Task TwoDaysAreOneNightInTheSummary()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var service = Service(p, new FakeGateway(), new Clock()); await Activate(p, f, service);
        await service.IncomingAsync(Incoming("!presenza si", "two-1")); await service.IncomingAsync(Incoming("31/12", "two-2"));
        Assert.Contains("2 giorni e 1 notte.", (await service.IncomingAsync(Incoming("2", "two-3"))).ReplyText);
    }

    [Fact]
    public async Task OrganizerRecordsAStayWithHistoryAuditAndValidation()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var service = Service(p, new FakeGateway(), new Clock()); var person = await Activate(p, f, service);
        var db = p.GetRequiredService<TRobotDbContext>();
        var start = await db.Events.Where(x => x.Id == f.EventId).Select(x => x.StartsAtUtc).SingleAsync();
        var day = DateOnly.FromDateTime(start);
        Task<bool> Save(DateOnly arrival, int days, bool confirmed = true, Guid? actor = null) =>
            service.SaveStayAsync(actor ?? f.OrganizerPersonId, f.EventId, person, arrival, days, confirmed);
        await Assert.ThrowsAsync<LocalValidationException>(() => Save(day, 1)); // presenza non ancora confermata
        await service.IncomingAsync(Incoming("!presenza si", "portal-1")); // lascia aperta la domanda sull'arrivo
        await Assert.ThrowsAsync<LocalValidationException>(() => Save(day, 1, confirmed: false));
        await Assert.ThrowsAsync<LocalValidationException>(() => Save(day, 0));
        await Assert.ThrowsAsync<LocalValidationException>(() => Save(day, 32));
        await Assert.ThrowsAsync<LocalValidationException>(() => Save(day.AddDays(40), 1));
        await Assert.ThrowsAsync<LocalAccessException>(() => Save(day, 1, actor: Guid.NewGuid()));
        Assert.Empty(await db.Set<AttendanceStay>().AsNoTracking().ToListAsync());

        Assert.True(await Save(day, 1)); Assert.False(await Save(day, 1)); Assert.True(await Save(day, 3));
        var stay = await db.Set<AttendanceStay>().AsNoTracking().SingleAsync(); Assert.Equal((day, 3), (stay.Arrival, stay.Days));
        var changes = await db.Set<AttendanceStayChange>().AsNoTracking().ToListAsync();
        Assert.Equal(2, changes.Count); Assert.All(changes, x => Assert.Equal(f.OrganizerPersonId, x.ActorId));
        Assert.Single(changes, x => x.PreviousDays == 1 && x.Days == 3);
        Assert.Equal(2, await db.Set<LocalAudit>().CountAsync(x => x.Action == "StaySavedFromPortal"));
        // Il dialogo rimasto aperto e' chiuso: una vecchia risposta non cambia piu' le date.
        Assert.False((await service.IncomingAsync(Incoming("30/12", "portal-2"))).Handled);
        // Vale anche quando l'organizzatore conferma date identiche.
        await service.IncomingAsync(Incoming("!presenza modifica", "portal-3")); Assert.False(await Save(day, 3));
        Assert.False((await service.IncomingAsync(Incoming("1", "portal-4"))).Handled);
        // Con date fisse dell'evento non esistono soggiorni individuali.
        await service.SetAttendanceStayModeAsync(f.OrganizerPersonId, f.EventId, false, 1, 0, true);
        await Assert.ThrowsAsync<LocalValidationException>(() => Save(day, 2));
    }

    [Fact]
    public async Task OneDayEventWithOnlyFeesShowsNoLodgingSection()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var service = Service(p, new FakeGateway(), new Clock()); await Activate(p, f, service);
        await service.SetAttendanceStayModeAsync(f.OrganizerPersonId, f.EventId, false, 1, 0, true);
        await p.GetRequiredService<TRobot.Application.Attendance.ParticipationFeeService>().SetFeesAsync(f.OrganizerPersonId, f.EventId, 40m, 20m, 0, true);
        await service.IncomingAsync(Incoming("!presenza si", "fees-1"));
        Assert.Equal(1, await p.GetRequiredService<TRobotDbContext>().Set<AttendanceStay>().CountAsync());
        var text = (await service.IncomingAsync(Incoming("!costo", "fees-2"))).ReplyText!;
        Assert.Contains("Totale per te: 40 €", text); Assert.DoesNotContain("Alloggio", text); Assert.DoesNotContain("Affitto", text);
    }

    [Fact]
    public async Task DayVisitorInAFamilyDoesNotMakeTheTotalProvisional()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var service = Service(p, new FakeGateway(), new Clock()); var sender = await Activate(p, f, service);
        var db = p.GetRequiredService<TRobotDbContext>();
        (await db.EventParticipants.SingleAsync()).ChangeStatus(ParticipationStatus.Confirmed, Now);
        var household = new Household(f.EventId, "Famiglia Sintetica", Guid.NewGuid()); db.Add(household);
        db.Add(new HouseholdMember(f.EventId, household.Id, sender, HouseholdMemberKind.Adult, null, Guid.NewGuid()));
        var other = SummaryPerson(db, f.EventId, ParticipationStatus.Confirmed, household);
        foreach (var (id, days) in new[] { (sender, 1), (other, 3) }) { var stay = new AttendanceStay(f.EventId, id); stay.Set(new DateOnly(2030, 12, 31), days); db.Add(stay); }
        await db.SaveChangesAsync();
        await CostService(p).SaveRateAsync(f.OrganizerPersonId, f.EventId, 2, 130m, true);
        var text = (await service.IncomingAsync(Incoming("!costo", "mixed"))).ReplyText!;
        Assert.Contains("Alloggio: 0 €", text); Assert.Contains("Nucleo Famiglia Sintetica: 130 €", text); Assert.DoesNotContain("provvisorio", text);
    }

    [Fact]
    public async Task StayFormRequiresLoginAndAntiforgeryAndSavesTheIsoDate()
    {
        await using var f = new LocalWebFactory();
        using var client = f.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        Guid person; DateOnly day;
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TRobotDbContext>();
            var participant = await db.EventParticipants.FirstAsync(x => x.EventId == f.EventId); person = participant.PersonId;
            participant.ChangeStatus(ParticipationStatus.Confirmed, Now); await db.SaveChangesAsync();
            day = DateOnly.FromDateTime(await db.Events.Where(x => x.Id == f.EventId).Select(x => x.StartsAtUtc).SingleAsync());
        }
        var token = Token(await client.GetStringAsync("/Access/Login"));
        await client.PostAsync("/Access/Login", Form(("UserName", LocalWebFactory.UserName), ("Password", LocalWebFactory.Password), ("__RequestVerificationToken", token)));
        var page = await client.GetStringAsync("/Stays?eventId=" + f.EventId); token = Token(page);
        Assert.Contains("Registra o correggi un soggiorno", page);
        var fields = new[] { ("EventId", f.EventId.ToString()), ("PersonId", person.ToString()), ("Arrival", day.ToString("yyyy-MM-dd")), ("Days", "1"), ("Confirmed", "true") };
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await client.PostAsync("/Stays/Stay", Form(fields))).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Redirect, (await client.PostAsync("/Stays/Stay", Form([.. fields, ("__RequestVerificationToken", token)]))).StatusCode);
        Assert.Contains("In giornata", await client.GetStringAsync("/Stays?eventId=" + f.EventId));
        using var check = f.Services.CreateScope();
        var stay = await check.ServiceProvider.GetRequiredService<TRobotDbContext>().Set<AttendanceStay>().SingleAsync(x => x.Id == person);
        Assert.Equal((day, 1), (stay.Arrival, stay.Days));
    }

    [Fact]
    public async Task FixedDateEventConfirmsPresenceWithoutAskingDatesOrNights()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var service = Service(p, new FakeGateway(), new Clock()); var sender = await Activate(p, f, service); await SetStayEvent(p, f);
        await service.SetAttendanceStayModeAsync(f.OrganizerPersonId, f.EventId, false, 2, 0, true);
        var reply = await service.IncomingAsync(Incoming("!presenza si", "fixed-start"));
        Assert.Contains("ci sei", reply.ReplyText); Assert.DoesNotContain("Quando arrivi", reply.ReplyText); Assert.DoesNotContain("giorni resti", reply.ReplyText);
        var db = p.GetRequiredService<TRobotDbContext>();
        var stay = await db.Set<AttendanceStay>().SingleAsync();
        Assert.Equal(sender, stay.Id); Assert.Equal(new DateOnly(2030, 12, 30), stay.Arrival); Assert.Equal(2, stay.Days);
        Assert.Equal(ParticipationStatus.Confirmed, (await db.EventParticipants.SingleAsync()).Status);
        Assert.Equal(AttendanceDialogueStep.Closed, (await db.Set<AttendanceDialogue>().SingleAsync()).Step);
        Assert.Single(await db.Set<AttendanceStayChange>().ToListAsync());
    }

    [Fact]
    public async Task FixedDateEventAsksOnlyTheConfiguredQuestionsAndStoresTheAnswer()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var service = Service(p, new FakeGateway(), new Clock()); var sender = await Activate(p, f, service); await SetStayEvent(p, f);
        await service.SetAttendanceStayModeAsync(f.OrganizerPersonId, f.EventId, false, 1, 0, true);
        var question = await AddHikeQuestion(service, f);
        var asked = await service.IncomingAsync(Incoming("!presenza si", "q-start"));
        Assert.Contains("Come sali alla baita?", asked.ReplyText); Assert.Contains("1 = A piedi", asked.ReplyText);
        Assert.Contains("2 = Con il gatto delle nevi", asked.ReplyText); Assert.DoesNotContain("Quando arrivi", asked.ReplyText);
        var db = p.GetRequiredService<TRobotDbContext>();
        Assert.Equal(AttendanceDialogueStep.Question, (await db.Set<AttendanceDialogue>().SingleAsync()).Step);
        Assert.Contains("da 1 a 2", (await service.IncomingAsync(Incoming("7", "q-bad"))).ReplyText);
        Assert.Empty(await db.Set<AttendanceAnswer>().ToListAsync());
        var saved = await service.IncomingAsync(Incoming("2", "q-answer"));
        Assert.Contains("Risposta salvata", saved.ReplyText);
        var answer = await db.Set<AttendanceAnswer>().SingleAsync();
        Assert.Equal(sender, answer.PersonId); Assert.Equal(question, answer.QuestionId);
        var option = await db.Set<AttendanceQuestionOption>().SingleAsync(x => x.Id == answer.OptionId);
        Assert.Equal("Con il gatto delle nevi", option.Text);
        Assert.Equal(AttendanceDialogueStep.Closed, (await db.Set<AttendanceDialogue>().SingleAsync()).Step);
    }

    [Fact]
    public async Task FreeDateEventAsksQuestionsAfterTheStayIsConfirmed()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var service = Service(p, new FakeGateway(), new Clock()); await Activate(p, f, service); await SetStayEvent(p, f);
        await AddHikeQuestion(service, f);
        await service.IncomingAsync(Incoming("!presenza si", "free-start")); await service.IncomingAsync(Incoming("30/12", "free-date"));
        await service.IncomingAsync(Incoming("4", "free-days"));
        var db = p.GetRequiredService<TRobotDbContext>();
        Assert.Empty(await db.Set<AttendanceAnswer>().ToListAsync());
        var asked = await service.IncomingAsync(Incoming("si", "free-confirm"));
        Assert.Contains("Soggiorno salvato", asked.ReplyText); Assert.Contains("Come sali alla baita?", asked.ReplyText);
        Assert.Equal(4, (await db.Set<AttendanceStay>().SingleAsync()).Days);
        await service.IncomingAsync(Incoming("1", "free-answer"));
        Assert.Single(await db.Set<AttendanceAnswer>().ToListAsync());
        Assert.Equal(AttendanceDialogueStep.Closed, (await db.Set<AttendanceDialogue>().SingleAsync()).Step);
    }

    [Fact]
    public async Task ExpiredQuestionDialoguePointsToEditAndKeepsThePresence()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var clock = new Clock(); var service = Service(p, new FakeGateway(), clock); await Activate(p, f, service); await SetStayEvent(p, f);
        await service.SetAttendanceStayModeAsync(f.OrganizerPersonId, f.EventId, false, 1, 0, true);
        await AddHikeQuestion(service, f);
        await service.IncomingAsync(Incoming("!presenza si", "x-start"));
        clock.Utc = Now.AddMinutes(15);
        var late = await service.IncomingAsync(Incoming("1", "x-late") with { TimestampUnixSeconds = new DateTimeOffset(clock.Utc).ToUnixTimeSeconds() });
        Assert.Contains("!presenza modifica", late.ReplyText);
        var db = p.GetRequiredService<TRobotDbContext>();
        Assert.Empty(await db.Set<AttendanceAnswer>().ToListAsync());
        Assert.Single(await db.Set<AttendanceStay>().ToListAsync());
        Assert.Equal(ParticipationStatus.Confirmed, (await db.EventParticipants.SingleAsync()).Status);
    }

    [Fact]
    public async Task EditInFixedModeRevisitsOnlyQuestionsAndKeepsASingleAnswerRow()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var service = Service(p, new FakeGateway(), new Clock()); await Activate(p, f, service); await SetStayEvent(p, f);
        await service.SetAttendanceStayModeAsync(f.OrganizerPersonId, f.EventId, false, 1, 0, true);
        await service.IncomingAsync(Incoming("!presenza si", "e-start"));
        Assert.Contains("non ci sono altri dettagli", (await service.IncomingAsync(Incoming("!presenza modifica", "e-none"))).ReplyText);
        await AddHikeQuestion(service, f);
        Assert.Contains("Come sali alla baita?", (await service.IncomingAsync(Incoming("!presenza modifica", "e-edit"))).ReplyText);
        await service.IncomingAsync(Incoming("1", "e-first"));
        await service.IncomingAsync(Incoming("!presenza modifica", "e-edit2")); await service.IncomingAsync(Incoming("2", "e-second"));
        var db = p.GetRequiredService<TRobotDbContext>();
        var answer = await db.Set<AttendanceAnswer>().SingleAsync();
        Assert.Equal("Con il gatto delle nevi", (await db.Set<AttendanceQuestionOption>().SingleAsync(x => x.Id == answer.OptionId)).Text);
        Assert.Equal(1, answer.Revision);
    }

    [Fact]
    public async Task DeactivatedQuestionIsNotAskedAndInvalidDefinitionsAreRejected()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var service = Service(p, new FakeGateway(), new Clock()); await Activate(p, f, service); await SetStayEvent(p, f);
        await service.SetAttendanceStayModeAsync(f.OrganizerPersonId, f.EventId, false, 1, 0, true);
        await Assert.ThrowsAsync<LocalValidationException>(() => service.AddAttendanceQuestionAsync(f.OrganizerPersonId, f.EventId, "Una sola?", "solo una", true));
        await Assert.ThrowsAsync<LocalValidationException>(() => service.AddAttendanceQuestionAsync(f.OrganizerPersonId, f.EventId, "Doppie?", "Si\nsi", true));
        await Assert.ThrowsAsync<LocalValidationException>(() => service.AddAttendanceQuestionAsync(f.OrganizerPersonId, f.EventId, "Senza conferma?", "a\nb", false));
        var db = p.GetRequiredService<TRobotDbContext>();
        Assert.Empty(await db.Set<AttendanceQuestion>().ToListAsync());
        var question = await AddHikeQuestion(service, f);
        await service.SetAttendanceQuestionActiveAsync(f.OrganizerPersonId, f.EventId, question, false, 0, true);
        var reply = await service.IncomingAsync(Incoming("!presenza si", "off-start"));
        Assert.DoesNotContain("Come sali alla baita?", reply.ReplyText);
        Assert.Equal(AttendanceDialogueStep.Closed, (await db.Set<AttendanceDialogue>().SingleAsync()).Step);
    }

    [Fact]
    public async Task QuestionsAreChangedOnlyByAnAuthorizedOrganizerAndAppearInTheOverview()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var service = Service(p, new FakeGateway(), new Clock()); await Activate(p, f, service); await SetStayEvent(p, f);
        await Assert.ThrowsAnyAsync<Exception>(() => service.AddAttendanceQuestionAsync(Guid.NewGuid(), f.EventId, "Intrusa?", "a\nb", true));
        await service.SetAttendanceStayModeAsync(f.OrganizerPersonId, f.EventId, false, 1, 0, true);
        await Assert.ThrowsAsync<LocalConflictException>(() => service.SetAttendanceStayModeAsync(f.OrganizerPersonId, f.EventId, true, 1, 0, true));
        await AddHikeQuestion(service, f);
        await service.IncomingAsync(Incoming("!presenza si", "ov-start")); await service.IncomingAsync(Incoming("1", "ov-answer"));
        var overview = await service.AttendanceOverviewAsync(f.OrganizerPersonId, f.EventId);
        Assert.False(overview.Collection.AskStayDates);
        var question = Assert.Single(overview.Questions!);
        Assert.Single(question.Options[0].People); Assert.Empty(question.Options[1].People);
    }

    [Fact]
    public async Task SummaryShowsTotalsPerAnswerWithoutNamesOnTheFirstPageOnly()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var service = Service(p, new FakeGateway(), new Clock()); await Activate(p, f, service); await SetStayEvent(p, f);
        await service.SetAttendanceStayModeAsync(f.OrganizerPersonId, f.EventId, false, 1, 0, true);
        await AddHikeQuestion(service, f);
        var before = await service.IncomingAsync(Incoming("!riepilogo", "sum-before"));
        Assert.Contains("Come sali alla baita?", before.ReplyText); Assert.Contains("• A piedi: 0", before.ReplyText);
        await service.IncomingAsync(Incoming("!presenza si", "sum-start")); await service.IncomingAsync(Incoming("2", "sum-answer"));
        var after = await service.IncomingAsync(Incoming("!riepilogo", "sum-after"));
        Assert.Contains("• Con il gatto delle nevi: 1", after.ReplyText); Assert.Contains("• A piedi: 0", after.ReplyText);
        Assert.DoesNotContain("• Senza risposta", after.ReplyText);
    }

    [Fact]
    public async Task SummaryWithoutActiveQuestionsHasNoQuestionBlock()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var service = Service(p, new FakeGateway(), new Clock()); await Activate(p, f, service); await SetStayEvent(p, f);
        await service.SetAttendanceStayModeAsync(f.OrganizerPersonId, f.EventId, false, 1, 0, true);
        var question = await AddHikeQuestion(service, f);
        await service.SetAttendanceQuestionActiveAsync(f.OrganizerPersonId, f.EventId, question, false, 0, true);
        Assert.DoesNotContain("Come sali alla baita?", (await service.IncomingAsync(Incoming("!riepilogo", "sum-off"))).ReplyText);
    }

    [Fact]
    public async Task EditInFixedModeCompletesAMissingStayWithTheEventDates()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var service = Service(p, new FakeGateway(), new Clock()); var sender = await Activate(p, f, service); await SetStayEvent(p, f);
        await service.SetAttendanceStayModeAsync(f.OrganizerPersonId, f.EventId, false, 2, 0, true);
        var db = p.GetRequiredService<TRobotDbContext>();
        var participant = await db.EventParticipants.SingleAsync(); participant.ChangeStatus(ParticipationStatus.Confirmed, Now); await db.SaveChangesAsync();
        Assert.Empty(await db.Set<AttendanceStay>().ToListAsync());
        var reply = await service.IncomingAsync(Incoming("!presenza modifica", "fix-edit"));
        Assert.Contains("ci sei", reply.ReplyText);
        var stay = await db.Set<AttendanceStay>().SingleAsync();
        Assert.Equal(sender, stay.Id); Assert.Equal(2, stay.Days); Assert.Equal(new DateOnly(2030, 12, 30), stay.Arrival);
    }

    [Fact]
    public async Task OrganizerRecordsAndCorrectsAnAnswerFromThePortal()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var service = Service(p, new FakeGateway(), new Clock()); var sender = await Activate(p, f, service); await SetStayEvent(p, f);
        await service.SetAttendanceStayModeAsync(f.OrganizerPersonId, f.EventId, false, 1, 0, true);
        var question = await AddHikeQuestion(service, f);
        var db = p.GetRequiredService<TRobotDbContext>();
        var options = await db.Set<AttendanceQuestionOption>().Where(x => x.QuestionId == question).OrderBy(x => x.Position).ToListAsync();
        await Assert.ThrowsAsync<LocalValidationException>(() =>
            service.SaveAttendanceAnswerAsync(f.OrganizerPersonId, f.EventId, sender, question, options[0].Id, true));
        var participant = await db.EventParticipants.SingleAsync();
        participant.ChangeStatus(ParticipationStatus.Confirmed, Now); await db.SaveChangesAsync();
        Assert.True(await service.SaveAttendanceAnswerAsync(f.OrganizerPersonId, f.EventId, sender, question, options[1].Id, true));
        var overview = await service.AttendanceOverviewAsync(f.OrganizerPersonId, f.EventId);
        var saved = Assert.Single(Assert.Single(overview.Questions!).Answers);
        Assert.Equal(sender, saved.PersonId); Assert.Equal(options[1].Id, saved.OptionId);
        Assert.True(await service.SaveAttendanceAnswerAsync(f.OrganizerPersonId, f.EventId, sender, question, options[0].Id, true));
        var answer = await db.Set<AttendanceAnswer>().SingleAsync();
        Assert.Equal(options[0].Id, answer.OptionId); Assert.Equal(1, answer.Revision); Assert.Equal(f.OrganizerPersonId, answer.SenderId);
        Assert.False(await service.SaveAttendanceAnswerAsync(f.OrganizerPersonId, f.EventId, sender, question, options[0].Id, true));
        await Assert.ThrowsAsync<LocalValidationException>(() =>
            service.SaveAttendanceAnswerAsync(f.OrganizerPersonId, f.EventId, sender, question, options[0].Id, false));
        await Assert.ThrowsAsync<LocalAccessException>(() =>
            service.SaveAttendanceAnswerAsync(Guid.NewGuid(), f.EventId, sender, question, options[0].Id, true));
        await service.SetAttendanceQuestionActiveAsync(f.OrganizerPersonId, f.EventId, question, false, 0, true);
        await Assert.ThrowsAsync<LocalValidationException>(() =>
            service.SaveAttendanceAnswerAsync(f.OrganizerPersonId, f.EventId, sender, question, options[0].Id, true));
    }

    [Fact]
    public async Task OrganizerCompletesMissingStaysOnlyInFixedModeAndKeepsExistingOnes()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var service = Service(p, new FakeGateway(), new Clock()); var sender = await Activate(p, f, service); await SetStayEvent(p, f);
        var db = p.GetRequiredService<TRobotDbContext>();
        var participant = await db.EventParticipants.SingleAsync(); participant.ChangeStatus(ParticipationStatus.Confirmed, Now); await db.SaveChangesAsync();
        await Assert.ThrowsAsync<LocalValidationException>(() => service.CompleteFixedStaysAsync(f.OrganizerPersonId, f.EventId, true));
        await service.SetAttendanceStayModeAsync(f.OrganizerPersonId, f.EventId, false, 3, 0, true);
        await Assert.ThrowsAsync<LocalValidationException>(() => service.CompleteFixedStaysAsync(f.OrganizerPersonId, f.EventId, false));
        await Assert.ThrowsAsync<LocalAccessException>(() => service.CompleteFixedStaysAsync(Guid.NewGuid(), f.EventId, true));
        Assert.Equal(1, await service.CompleteFixedStaysAsync(f.OrganizerPersonId, f.EventId, true));
        var stay = await db.Set<AttendanceStay>().SingleAsync();
        Assert.Equal(sender, stay.Id); Assert.Equal(3, stay.Days); Assert.Equal(new DateOnly(2030, 12, 30), stay.Arrival);
        var change = await db.Set<AttendanceStayChange>().SingleAsync();
        Assert.Equal(f.OrganizerPersonId, change.ActorId); Assert.Equal(f.OrganizerPersonId, change.SenderId); Assert.Equal(sender, change.PersonId);
        Assert.Null(change.PreviousArrival); Assert.Equal(ParticipationStatus.Confirmed, change.PreviousStatus);
        Assert.Equal(0, await service.CompleteFixedStaysAsync(f.OrganizerPersonId, f.EventId, true));
        Assert.Single(await db.Set<AttendanceStay>().ToListAsync()); Assert.Single(await db.Set<AttendanceStayChange>().ToListAsync());
    }
}
