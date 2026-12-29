using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TRobot.Application.Local;
using TRobot.Application.Menu;
using TRobot.Domain;
using TRobot.Infrastructure.Persistence;

namespace TRobot.Tests;

public sealed class MealPlanTests
{
    [Fact]
    public async Task ProposalEntersTheMenuOnceMovesDayAndReturnsAvailableWhenRemoved()
    {
        await using var factory = new WebFlowTests.LocalWebFactory(); using var scope = factory.Services.CreateScope();
        var (service, db, day, proposal) = await Seed(factory, scope);
        var id = Guid.NewGuid(); var (actor, ev) = (factory.OrganizerPersonId, factory.EventId);
        Assert.Single((await service.ReadAsync(actor, ev)).AvailableProposals);

        await service.AddAsync(actor, ev, id, proposal.Id, day, MealKind.Dinner, "Nome ignorato");
        await service.AddAsync(actor, ev, id, proposal.Id, day, MealKind.Dinner, null);
        await Assert.ThrowsAsync<LocalConflictException>(() => service.AddAsync(actor, ev, Guid.NewGuid(), proposal.Id, day, MealKind.Lunch, null));
        var page = await service.ReadAsync(actor, ev); var item = Assert.Single(page.Items);
        Assert.Equal("Lasagne", item.DishName); Assert.Empty(page.AvailableProposals); Assert.Null(item.CookWarning);

        // The cook is present only on the first day: moving is allowed, with a warning.
        Assert.True(await service.UpdateAsync(actor, ev, id, item.Revision, day.AddDays(1), MealKind.Lunch, "Lasagne al forno"));
        item = Assert.Single((await service.ReadAsync(actor, ev)).Items);
        Assert.Equal((day.AddDays(1), MealKind.Lunch, "Lasagne al forno"), (item.Day, item.Meal, item.DishName)); Assert.NotNull(item.CookWarning);
        Assert.False(await service.UpdateAsync(actor, ev, id, item.Revision, item.Day, item.Meal, item.DishName));
        await Assert.ThrowsAsync<LocalConflictException>(() => service.UpdateAsync(actor, ev, id, 0, day, MealKind.Dinner, "Vecchia pagina"));
        db.ChangeTracker.Clear(); var original = await db.Set<MealProposal>().SingleAsync();
        Assert.Equal((day, MealKind.Dinner, "Lasagne"), (original.Day, original.Meal, original.DishName));

        await service.RemoveAsync(actor, ev, id, item.Revision);
        page = await service.ReadAsync(actor, ev); Assert.Empty(page.Items); Assert.Single(page.AvailableProposals);
        await Assert.ThrowsAsync<LocalConflictException>(() => service.AddAsync(actor, ev, id, proposal.Id, day, MealKind.Dinner, null));
        await service.AddAsync(actor, ev, Guid.NewGuid(), proposal.Id, day, MealKind.Dinner, null);
        Assert.Single((await service.ReadAsync(actor, ev)).Items);
        Assert.Equal(["DishAdded", "DishAdded", "DishRemoved", "DishUpdated"], await db.Set<LocalAudit>().Where(x => x.Module == "MealPlan").Select(x => x.Action).OrderBy(x => x).ToArrayAsync());
    }

    [Fact]
    public async Task OrganizersAddTheirOwnDishesWithinLimitsAuthorizationAndOpenEvent()
    {
        await using var factory = new WebFlowTests.LocalWebFactory(); using var scope = factory.Services.CreateScope();
        var (service, db, day, proposal) = await Seed(factory, scope); var (actor, ev) = (factory.OrganizerPersonId, factory.EventId);
        await service.AddAsync(actor, ev, Guid.NewGuid(), null, day.AddDays(31), MealKind.Breakfast, "Brioche");
        Assert.Null(Assert.Single((await service.ReadAsync(actor, ev)).Items).Proposal);
        Task Add(string? dish, DateOnly when, Guid? source = null) => service.AddAsync(actor, ev, Guid.NewGuid(), source, when, MealKind.Lunch, dish);
        await Assert.ThrowsAsync<LocalValidationException>(() => Add("Tardi", day.AddDays(32)));
        await Assert.ThrowsAsync<LocalValidationException>(() => Add(" ", day));
        await Assert.ThrowsAsync<LocalValidationException>(() => Add(new string('x', 201), day));
        await Assert.ThrowsAsync<LocalValidationException>(() => Add("Due\nrighe", day));
        await Assert.ThrowsAsync<LocalValidationException>(() => Add(null, day, Guid.NewGuid()));
        var stranger = (await db.EventParticipants.SingleAsync(x => x.EventId == ev)).PersonId;
        await Assert.ThrowsAsync<LocalAccessException>(() => service.ReadAsync(stranger, ev));
        await Assert.ThrowsAsync<LocalAccessException>(() => service.AddAsync(stranger, ev, Guid.NewGuid(), null, day, MealKind.Lunch, "Abusivo"));
        (await db.Events.SingleAsync(x => x.Id == ev)).Close(DateTime.UtcNow); await db.SaveChangesAsync();
        await Assert.ThrowsAsync<LocalValidationException>(() => Add("A evento chiuso", day, proposal.Id));
        Assert.Single((await service.ReadAsync(actor, ev)).Items);
    }

    [Fact]
    public async Task PageAddsMovesAndRemovesDishesWithOldMenuSuspended()
    {
        await using var factory = new WebFlowTests.LocalWebFactory();
        using var host = factory.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) =>
            c.AddInMemoryCollection(new Dictionary<string, string?> { ["PortalModules:Enabled:Menu"] = "false" })));
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var url = "/MealPlan?eventId=" + factory.EventId;
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync(url)).StatusCode);
        var login = await client.GetStringAsync("/Access/Login");
        await client.PostAsync("/Access/Login", new FormUrlEncodedContent(new Dictionary<string, string> {
            ["UserName"] = WebFlowTests.LocalWebFactory.UserName, ["Password"] = WebFlowTests.LocalWebFactory.Password, ["__RequestVerificationToken"] = Token(login) }));
        using var scope = host.Services.CreateScope();
        var (_, db, day, proposal) = await Seed(factory, scope);
        var html = await client.GetStringAsync(url); var token = Token(html);
        Assert.Contains($"dal {day.AddDays(-31):dd/MM/yyyy} al {day.AddDays(31):dd/MM/yyyy}", html);
        Assert.Contains("Lasagne", html); Assert.Contains($"value=\"{day:yyyy-MM-dd}\"", html);
        async Task<string> Post(string action, Dictionary<string, string> data)
        {
            data["EventId"] = factory.EventId.ToString(); data["__RequestVerificationToken"] = token;
            Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync("/MealPlan/" + action, new FormUrlEncodedContent(data))).StatusCode);
            return WebUtility.HtmlDecode(await client.GetStringAsync(url));
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/MealPlan/Add", new FormUrlEncodedContent(new Dictionary<string, string> { ["EventId"] = factory.EventId.ToString() }))).StatusCode);
        var id = Guid.NewGuid().ToString();
        Assert.Contains("Scegli giorno e pasto", await Post("Add", new() { ["Id"] = id, ["DishName"] = "Risotto" }));
        await Post("Add", new() { ["Id"] = id, ["DishName"] = "Risotto <b>x</b>", ["Day"] = $"{day:yyyy-MM-dd}", ["Meal"] = "Lunch" });
        html = await client.GetStringAsync(url);
        Assert.Contains("Risotto &lt;b&gt;x&lt;/b&gt;", html); Assert.DoesNotContain("<b>x</b>", html);
        Assert.Contains($"Menu del {day.AddDays(2):dd/MM/yyyy}", await Post("Update", new() { ["Id"] = id, ["Revision"] = "0", ["DishName"] = "Risotto", ["Day"] = $"{day.AddDays(2):yyyy-MM-dd}", ["Meal"] = "Dinner" }));
        Assert.Contains("Dati modificati", await Post("Remove", new() { ["Id"] = id, ["Revision"] = "0" }));
        Assert.Contains("Il menu è vuoto", await Post("Remove", new() { ["Id"] = id, ["Revision"] = "1" }));
        Assert.Contains("disponibile a cucinare", await Post("Add", new() { ["Id"] = Guid.NewGuid().ToString(), ["ProposalId"] = proposal.Id.ToString(), ["Day"] = $"{day:yyyy-MM-dd}", ["Meal"] = "Dinner" }));
        var dish = (await db.Set<MealPlanItem>().AsNoTracking().SingleAsync(x => !x.IsRemoved)).Id.ToString();
        Assert.Contains("Persone assegnate al piatto", await Post("Assign", new() { ["Id"] = dish, ["PersonIds"] = proposal.PersonId.ToString(), ["Task"] = "<i>cucina</i>" }));
        html = await client.GetStringAsync(url); Assert.Contains("&lt;i&gt;cucina&lt;/i&gt;", html); Assert.DoesNotContain("<i>cucina</i>", html);
        Assert.Contains("Nessuna persona assegnata", await Post("Unassign", new() { ["Id"] = dish, ["PersonIds"] = proposal.PersonId.ToString() }));
        Assert.Contains("Scegli almeno una persona", await Post("Assign", new() { ["Id"] = dish }));
        Assert.Equal(proposal.Id, (await db.Set<MealPlanItem>().AsNoTracking().SingleAsync(x => !x.IsRemoved)).ProposalId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/Menu?eventId=" + factory.EventId)).StatusCode);
    }

    [Fact]
    public async Task SeveralPeopleWorkOnOneDishWithTasksWarningsAndSafeRemoval()
    {
        await using var factory = new WebFlowTests.LocalWebFactory(); using var scope = factory.Services.CreateScope();
        var (service, db, day, proposal) = await Seed(factory, scope); var (actor, ev) = (factory.OrganizerPersonId, factory.EventId);
        var other = new Person("Persona incerta"); var outsider = new Person("Persona esterna");
        db.AddRange(other, outsider, new EventParticipant(ev, other.Id)); await db.SaveChangesAsync();
        var id = Guid.NewGuid(); await service.AddAsync(actor, ev, id, proposal.Id, day, MealKind.Dinner, null);
        Guid[] both = [proposal.PersonId, other.Id];
        Assert.True(await service.AssignAsync(actor, ev, id, both, " cucina ")); Assert.False(await service.AssignAsync(actor, ev, id, both, "cucina"));
        var people = Assert.Single((await service.ReadAsync(actor, ev)).Items).Assignees; Assert.Equal(2, people.Count); Assert.All(people, x => Assert.Equal("cucina", x.Task));
        Assert.Null(people.Single(x => x.PersonId == proposal.PersonId).Warning); Assert.Equal("presenza non confermata", people.Single(x => x.PersonId == other.Id).Warning);

        // An empty task keeps what the people were already doing.
        Assert.False(await service.AssignAsync(actor, ev, id, both, null));

        // Moving the dish keeps its people and points out who is away.
        await service.UpdateAsync(actor, ev, id, 0, day.AddDays(1), MealKind.Lunch, "Lasagne");
        Assert.Equal("non è presente quel giorno", Assert.Single((await service.ReadAsync(actor, ev)).Items).Assignees.Single(x => x.PersonId == proposal.PersonId).Warning);
        Assert.True(await service.UnassignAsync(actor, ev, id, other.Id)); Assert.False(await service.UnassignAsync(actor, ev, id, other.Id));
        Assert.True(await service.AssignAsync(actor, ev, id, [other.Id], null)); Assert.Equal(2, await db.Set<MealPlanAssignment>().CountAsync());

        await Assert.ThrowsAsync<LocalValidationException>(() => service.AssignAsync(actor, ev, id, [], null));
        await Assert.ThrowsAsync<LocalValidationException>(() => service.AssignAsync(actor, ev, id, [outsider.Id], null));
        await Assert.ThrowsAsync<LocalValidationException>(() => service.AssignAsync(actor, ev, id, both, new string('x', 81)));
        await Assert.ThrowsAsync<LocalValidationException>(() => service.AssignAsync(actor, ev, id, both, "due\nrighe"));
        await Assert.ThrowsAsync<LocalAccessException>(() => service.AssignAsync(other.Id, ev, id, both, null));
        await Assert.ThrowsAsync<LocalAccessException>(() => service.AssignAsync(actor, ev, Guid.NewGuid(), both, null));
        db.ChangeTracker.Clear(); await service.RemoveAsync(actor, ev, id, 1);
        await Assert.ThrowsAsync<LocalConflictException>(() => service.AssignAsync(actor, ev, id, both, null));
        Assert.Equal(3, await db.Set<LocalAudit>().CountAsync(x => x.Action == "DishAssigned" || x.Action == "DishUnassigned"));
    }

    private static string Token(string html) => WebUtility.HtmlDecode(Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);

    /// <summary>One confirmed person, present only on the event day, who proposed a dish and offered to cook it.</summary>
    private static async Task<(MealPlanService, TRobotDbContext, DateOnly, MealProposal)> Seed(WebFlowTests.LocalWebFactory factory, IServiceScope scope)
    {
        var db = scope.ServiceProvider.GetRequiredService<TRobotDbContext>(); var service = scope.ServiceProvider.GetRequiredService<MealPlanService>();
        var day = (await service.ReadAsync(factory.OrganizerPersonId, factory.EventId)).EventDay;
        var participant = await db.EventParticipants.SingleAsync(x => x.EventId == factory.EventId);
        participant.ChangeStatus(ParticipationStatus.Confirmed, DateTime.UtcNow);
        var stay = new AttendanceStay(factory.EventId, participant.PersonId); stay.Set(day, 1);
        var proposal = new MealProposal(factory.EventId, participant.PersonId, day, MealKind.Dinner, "Lasagne", true, DateTime.UtcNow);
        db.AddRange(stay, proposal); await db.SaveChangesAsync(); return (service, db, day, proposal);
    }
}
