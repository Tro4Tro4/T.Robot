using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TRobot.Application.Local;
using TRobot.Application.Menu;
using TRobot.Application.WhatsApp;
using TRobot.Domain;
using TRobot.Infrastructure.Persistence;
using LocalWebFactory = TRobot.Tests.WebFlowTests.LocalWebFactory;

namespace TRobot.Tests;

/// <summary>What the bot lets participants enter must also be possible from the portal, with the same rules.</summary>
public sealed class PortalEntryTests
{
    [Fact]
    public async Task ProposalOnBehalfFollowsTheBotRulesAndNamesTheOrganizer()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var s = await Seed(f, scope);
        var service = scope.ServiceProvider.GetRequiredService<MealProposalService>(); var (actor, ev) = (f.OrganizerPersonId, f.EventId);
        var input = new MealProposalInput(Guid.NewGuid(), s.Parent, s.Day, MealKind.Dinner, "Lasagne", true);
        Task Rejected(MealProposalInput bad) => Assert.ThrowsAsync<LocalValidationException>(() => service.AddAsync(actor, ev, bad with { Id = Guid.NewGuid() }));
        await Rejected(input); // not confirmed yet
        await Confirm(scope, s.Parent, null); await Rejected(input); // no dates
        await Confirm(scope, s.Parent, s.Day);
        await Rejected(input with { Day = s.Day.AddDays(1) }); await Rejected(input with { DishName = " " }); await Rejected(input with { PersonId = Guid.NewGuid() });
        await service.AddAsync(actor, ev, input); await service.AddAsync(actor, ev, input);
        await Assert.ThrowsAsync<LocalConflictException>(() => service.AddAsync(actor, ev, input with { DishName = "Altro" }));
        var page = await service.ReadAsync(actor, ev); var saved = Assert.Single(page.Proposals);
        Assert.Equal((s.Parent, "Lasagne", true), (saved.PersonId, saved.DishName, saved.OffersToCook)); Assert.NotNull(saved.EnteredBy);
        Assert.Equal(s.Parent, Assert.Single(page.Proposers).PersonId); Assert.True(page.CollectionOpen);
        await Assert.ThrowsAsync<LocalAccessException>(() => service.AddAsync(s.Parent, ev, input with { Id = Guid.NewGuid() }));
        var voting = scope.ServiceProvider.GetRequiredService<MealVotingService>(); var cycle = Guid.NewGuid();
        await voting.StartCycleAsync(actor, ev, cycle); await service.AddAsync(actor, ev, input with { Id = Guid.NewGuid(), DishName = "Risotto" });
        await voting.CloseCollectionAsync(actor, ev, cycle, 0); await Rejected(input);
        Assert.False((await service.ReadAsync(actor, ev)).CollectionOpen);
    }

    [Fact]
    public async Task PreferencesOnBehalfDeriveTheVoterAndStayDistinctForChildren()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var s = await Seed(f, scope);
        var voting = scope.ServiceProvider.GetRequiredService<MealVotingService>(); var (actor, ev) = (f.OrganizerPersonId, f.EventId);
        foreach (var id in new[] { s.Parent, s.Child, s.Loose }) await Confirm(scope, id, s.Day);
        await Assert.ThrowsAsync<LocalValidationException>(() => voting.ReadPersonBallotsAsync(actor, ev, s.Parent));
        await OpenVoting(scope, f, s);
        Assert.Equal(new[] { s.Parent, s.Child }.Order(), (await voting.ReadPortalPeopleAsync(actor, ev)).Select(x => x.PersonId).Order());
        await Assert.ThrowsAsync<LocalValidationException>(() => voting.ReadPersonBallotsAsync(actor, ev, s.Loose)); // child without parent
        var child = await voting.ReadPersonBallotsAsync(actor, ev, s.Child); Assert.NotNull(child.RegisteredFor);
        var ballot = Assert.Single(child.Ballots); Assert.True(ballot.CanVote);
        // The voter sent by the page is ignored.
        var input = new MealPreferenceInput(Guid.NewGuid(), ballot.Cycle.Id, ballot.Cycle.Revision, s.Loose, s.Child, ballot.Day, ballot.Meal,
            [ballot.Entries[0].Id], ballot.BallotRevision, ballot.EligibilityFingerprint);
        await voting.SaveFromPortalAsync(actor, ev, input); await voting.SaveFromPortalAsync(actor, ev, input);
        await Assert.ThrowsAsync<LocalConflictException>(() => voting.SaveFromPortalAsync(actor, ev, input with { OperationId = Guid.NewGuid() }));
        Assert.Single(Assert.Single((await voting.ReadPersonBallotsAsync(actor, ev, s.Child)).Ballots).SelectedEntryIds);
        Assert.Empty(Assert.Single((await voting.ReadPersonBallotsAsync(actor, ev, s.Parent)).Ballots).SelectedEntryIds);
        var history = await voting.ReadHistoryAsync(actor, ev); var change = Assert.Single(history.Changes);
        Assert.Equal((s.Parent, s.Child, actor), (change.VoterId, change.PersonId, change.ActorId)); Assert.True(history.PortalAuthors.ContainsKey(change.Id));
        await Confirm(scope, s.Child, s.Day.AddDays(5));
        Assert.False(Assert.Single((await voting.ReadPersonBallotsAsync(actor, ev, s.Child)).Ballots).CanVote);
        await Assert.ThrowsAsync<LocalAccessException>(() => voting.SaveFromPortalAsync(s.Parent, ev, input with { OperationId = Guid.NewGuid() }));
    }

    [Fact]
    public async Task FamilyAnswerUpdatesOnlySelectedPeopleWithHistoryAndStaleProtection()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var s = await Seed(f, scope);
        var service = scope.ServiceProvider.GetRequiredService<WhatsAppService>(); var db = scope.ServiceProvider.GetRequiredService<TRobotDbContext>();
        var (actor, ev) = (f.OrganizerPersonId, f.EventId); Assert.Equal(s.Household, Assert.Single(await service.FamiliesAsync(actor, ev)).HouseholdId);
        var page = await service.FamilyAttendanceAsync(actor, ev, s.Household); Assert.Equal(3, page.Members.Count);
        var input = new FamilyAttendanceInput(s.Household, [s.Parent, s.Child], ParticipationStatus.Confirmed, s.Day, 3, page.Snapshot, true);
        foreach (var bad in new[] { input with { Confirmed = false }, input with { PersonIds = [] }, input with { PersonIds = [s.Outsider] }, input with { Arrival = null },
            input with { Days = 32 }, input with { Arrival = s.Day.AddDays(32) }, input with { Status = ParticipationStatus.NoResponse } })
            await Assert.ThrowsAsync<LocalValidationException>(() => service.SaveFamilyAttendanceAsync(actor, ev, bad));
        var dialogue = new AttendanceDialogue(ev, s.Parent); dialogue.Start(actor, "sintetico@g.us", 0, DateTime.UtcNow); db.Add(dialogue); await db.SaveChangesAsync();

        Assert.Equal(2, await service.SaveFamilyAttendanceAsync(actor, ev, input));
        page = await service.FamilyAttendanceAsync(actor, ev, s.Household); FamilyMemberRow Row(Guid id) => page.Members.Single(x => x.PersonId == id);
        foreach (var id in new[] { s.Parent, s.Child }) { Assert.Equal(ParticipationStatus.Confirmed, Row(id).Status); Assert.Equal((s.Day, 3), (Row(id).Stay!.Arrival, Row(id).Stay!.Days)); }
        Assert.Equal(ParticipationStatus.NoResponse, Row(s.Loose).Status); Assert.Null(Row(s.Loose).Stay);
        db.ChangeTracker.Clear(); Assert.Equal(AttendanceDialogueStep.Closed, (await db.Set<AttendanceDialogue>().SingleAsync()).Step);
        await Assert.ThrowsAsync<LocalConflictException>(() => service.SaveFamilyAttendanceAsync(actor, ev, input));
        Assert.Equal(0, await service.SaveFamilyAttendanceAsync(actor, ev, input with { Snapshot = page.Snapshot }));

        Assert.Equal(3, await service.SaveFamilyAttendanceAsync(actor, ev, input with { PersonIds = [s.Parent, s.Child, s.Loose], Status = ParticipationStatus.Absent, Arrival = null, Days = null, Snapshot = page.Snapshot }));
        page = await service.FamilyAttendanceAsync(actor, ev, s.Household);
        Assert.All(page.Members, x => Assert.Equal(ParticipationStatus.Absent, x.Status)); Assert.Equal(3, Row(s.Parent).Stay!.Days);
        Assert.Equal(5, await db.ParticipationReceipts.CountAsync(x => x.Origin == AttendanceOrigin.Organizer)); Assert.Equal(2, await db.Set<AttendanceStayChange>().CountAsync());
        await Assert.ThrowsAsync<LocalAccessException>(() => service.FamilyAttendanceAsync(s.Parent, ev, s.Household));
        await Assert.ThrowsAsync<LocalAccessException>(() => service.FamilyAttendanceAsync(actor, ev, Guid.NewGuid()));
    }

    [Fact]
    public async Task RegisteringAChildClosesTheLinkedParentDialogue()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var s = await Seed(f, scope);
        var service = scope.ServiceProvider.GetRequiredService<WhatsAppService>(); var db = scope.ServiceProvider.GetRequiredService<TRobotDbContext>();
        var dialogue = new AttendanceDialogue(f.EventId, s.Parent); dialogue.Start(f.OrganizerPersonId, "sintetico@g.us", 0, DateTime.UtcNow); db.Add(dialogue); await db.SaveChangesAsync();
        var page = await service.FamilyAttendanceAsync(f.OrganizerPersonId, f.EventId, s.Household);
        await service.SaveFamilyAttendanceAsync(f.OrganizerPersonId, f.EventId, new(s.Household, [s.Child], ParticipationStatus.Confirmed, s.Day, 1, page.Snapshot, true));
        db.ChangeTracker.Clear(); Assert.Equal(AttendanceDialogueStep.Closed, (await db.Set<AttendanceDialogue>().SingleAsync()).Step);
        Assert.Equal(ParticipationStatus.NoResponse, (await db.EventParticipants.SingleAsync(x => x.PersonId == s.Parent)).Status);
    }

    [Fact]
    public async Task FixedDatesComeFromTheEventAndClosedEventRefusesEveryEntry()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var s = await Seed(f, scope);
        var service = scope.ServiceProvider.GetRequiredService<WhatsAppService>(); var db = scope.ServiceProvider.GetRequiredService<TRobotDbContext>(); var (actor, ev) = (f.OrganizerPersonId, f.EventId);
        await service.SetAttendanceStayModeAsync(actor, ev, false, 2, 0, true);
        var page = await service.FamilyAttendanceAsync(actor, ev, s.Household);
        var input = new FamilyAttendanceInput(s.Household, [s.Parent], ParticipationStatus.Confirmed, s.Day.AddDays(9), 9, page.Snapshot, true);
        await service.SaveFamilyAttendanceAsync(actor, ev, input); page = await service.FamilyAttendanceAsync(actor, ev, s.Household);
        var stay = page.Members.Single(x => x.PersonId == s.Parent).Stay!; Assert.Equal((s.Day, 2), (stay.Arrival, stay.Days));
        db.ChangeTracker.Clear(); (await db.Events.SingleAsync(x => x.Id == ev)).Close(DateTime.UtcNow); await db.SaveChangesAsync();
        page = await service.FamilyAttendanceAsync(actor, ev, s.Household);
        await Assert.ThrowsAsync<LocalValidationException>(() => service.SaveFamilyAttendanceAsync(actor, ev, input with { Status = ParticipationStatus.Absent, Snapshot = page.Snapshot }));
        await Assert.ThrowsAsync<LocalValidationException>(() => scope.ServiceProvider.GetRequiredService<MealProposalService>().AddAsync(actor, ev,
            new(Guid.NewGuid(), s.Parent, s.Day, MealKind.Lunch, "Tardi", false)));
    }

    [Fact]
    public async Task PagesRegisterFamilyProposalAndPreferences()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var s = await Seed(f, scope);
        using var client = f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        static string Field(string html, string name) => WebUtility.HtmlDecode(Regex.Match(html, $"name=\"{name}\"[^>]*value=\"([^\"]*)\"").Groups[1].Value);
        static FormUrlEncodedContent Form(params (string, string)[] values) => new(values.Select(x => KeyValuePair.Create(x.Item1, x.Item2)));
        const string T = "__RequestVerificationToken";
        await client.PostAsync("/Access/Login", Form(("UserName", LocalWebFactory.UserName), ("Password", LocalWebFactory.Password), (T, Field(await client.GetStringAsync("/Access/Login"), T))));
        var ev = f.EventId.ToString(); var day = $"{s.Day:yyyy-MM-dd}";
        async Task<string> Post(string url, string next, params (string, string)[] values)
        { Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync(url, Form(values))).StatusCode); return WebUtility.HtmlDecode(await client.GetStringAsync(next)); }

        Assert.Contains("Presenza per tutta la famiglia", await client.GetStringAsync("/Stays?eventId=" + ev));
        var familyUrl = $"/Stays/Family?eventId={ev}&householdId={s.Household}"; var html = await client.GetStringAsync(familyUrl); var token = Field(html, T);
        (string, string)[] family = [("EventId", ev), ("HouseholdId", s.Household.ToString()), ("Snapshot", Field(html, "Snapshot")), ("PersonIds", s.Parent.ToString()), ("PersonIds", s.Child.ToString()), ("Status", "Confirmed"), ("Arrival", day), ("Confirmed", "true"), (T, token)];
        // After an error the choices already made are shown again, never the defaults.
        var retry = await (await client.PostAsync("/Stays/Family", Form(family))).Content.ReadAsStringAsync(); Assert.Contains("Indica arrivo e giorni", retry);
        bool Checked(Guid id) => Regex.IsMatch(retry, $"value=\"{id}\"[^>]*checked"); Assert.True(Checked(s.Parent)); Assert.True(Checked(s.Child)); Assert.False(Checked(s.Loose));
        Assert.Matches("value=\"Confirmed\"[^>]*selected", retry); Assert.DoesNotMatch("value=\"Confirmed\"[^>]*selected", html);
        Assert.Contains("Presenza registrata per 2 persone", await Post("/Stays/Family", "/Stays?eventId=" + ev, [.. family, ("Days", "2")]));

        var proposals = "/MealProposals?eventId=" + ev;
        Assert.Contains("Inserita dal portale da", await Post("/MealProposals/Add", proposals, ("EventId", ev), ("Id", Guid.NewGuid().ToString()), ("PersonId", s.Parent.ToString()), ("Day", day), ("Meal", "Dinner"), ("DishName", "Lasagne"), (T, token)));
        await OpenVoting(scope, f, s, seedProposal: false);
        Assert.Contains("Registra le preferenze di una persona", await client.GetStringAsync("/MealVoting?eventId=" + ev));
        var ballotUrl = $"/MealVoting/Ballot?eventId={ev}&personId={s.Child}"; html = await client.GetStringAsync(ballotUrl); Assert.Contains("Lasagne", html);
        var ballot = new[] { "OperationId", "CycleId", "CycleRevision", "BallotRevision", "EligibilityFingerprint", "Day", "Meal", "EntryIds" }.Select(x => (x, Field(html, x)));
        Assert.Contains("Preferenze salvate", await Post("/MealVoting/SaveBallot", ballotUrl, [.. ballot, ("EventId", ev), ("PersonId", s.Child.ToString()), (T, token)]));
        Assert.Contains("dal portale", await client.GetStringAsync("/MealVoting?eventId=" + ev));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/Stays/Family", Form(("EventId", ev)))).StatusCode);
        Assert.Contains("non è aperta", await Closed());
        async Task<string> Closed()
        {
            var voting = scope.ServiceProvider.GetRequiredService<MealVotingService>(); var cycle = (await voting.ReadAsync(f.OrganizerPersonId, f.EventId)).CurrentCycle!;
            await voting.CloseAsync(f.OrganizerPersonId, f.EventId, cycle.Id, cycle.Revision);
            Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync(ballotUrl)).StatusCode); return WebUtility.HtmlDecode(await client.GetStringAsync("/MealVoting?eventId=" + ev));
        }
    }

    private sealed record Seeded(DateOnly Day, Guid Household, Guid Parent, Guid Child, Guid Loose, Guid Outsider);

    /// <summary>A household with a parent, a linked child and a child without parent, plus the factory's own participant.</summary>
    private static async Task<Seeded> Seed(LocalWebFactory f, IServiceScope scope)
    {
        var db = scope.ServiceProvider.GetRequiredService<TRobotDbContext>(); var household = new Household(f.EventId, "Nucleo sintetico", Guid.NewGuid()); db.Add(household);
        var people = new[] { new Person("Genitore sintetico"), new Person("Figlio sintetico"), new Person("Bambino non collegato") };
        foreach (var person in people) db.AddRange(person, new EventParticipant(f.EventId, person.Id));
        var parent = new HouseholdMember(f.EventId, household.Id, people[0].Id, HouseholdMemberKind.Adult, null, Guid.NewGuid());
        db.AddRange(parent, new HouseholdMember(f.EventId, household.Id, people[1].Id, HouseholdMemberKind.Child, parent.Id, Guid.NewGuid()),
            new HouseholdMember(f.EventId, household.Id, people[2].Id, HouseholdMemberKind.Child, null, Guid.NewGuid()));
        var ids = people.Select(x => x.Id).ToArray(); await db.SaveChangesAsync();
        var outsider = await db.EventParticipants.Where(x => x.EventId == f.EventId && !ids.Contains(x.PersonId)).Select(x => x.PersonId).FirstAsync();
        var day = (await scope.ServiceProvider.GetRequiredService<MealPlanService>().ReadAsync(f.OrganizerPersonId, f.EventId)).EventDay;
        return new(day, household.Id, ids[0], ids[1], ids[2], outsider);
    }

    private static async Task Confirm(IServiceScope scope, Guid personId, DateOnly? day)
    {
        var db = scope.ServiceProvider.GetRequiredService<TRobotDbContext>(); db.ChangeTracker.Clear();
        var participant = await db.EventParticipants.SingleAsync(x => x.PersonId == personId); participant.ChangeStatus(ParticipationStatus.Confirmed, DateTime.UtcNow);
        if (day is { } arrival)
        {
            var stay = await db.Set<AttendanceStay>().SingleOrDefaultAsync(x => x.Id == personId);
            if (stay is null) { stay = new(participant.EventId, personId); db.Add(stay); }
            stay.Set(arrival, 1);
        }
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
    }

    private static async Task OpenVoting(IServiceScope scope, LocalWebFactory f, Seeded s, bool seedProposal = true)
    {
        var db = scope.ServiceProvider.GetRequiredService<TRobotDbContext>(); var voting = scope.ServiceProvider.GetRequiredService<MealVotingService>(); var cycle = Guid.NewGuid();
        if (seedProposal) { db.Add(new MealProposal(f.EventId, s.Parent, s.Day, MealKind.Dinner, "Lasagne", false, DateTime.UtcNow)); await db.SaveChangesAsync(); }
        await voting.StartCycleAsync(f.OrganizerPersonId, f.EventId, cycle); await voting.CloseCollectionAsync(f.OrganizerPersonId, f.EventId, cycle, 0);
        await voting.OpenAsync(f.OrganizerPersonId, f.EventId, cycle, 1);
    }
}
