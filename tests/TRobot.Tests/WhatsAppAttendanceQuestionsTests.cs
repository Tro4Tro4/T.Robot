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
