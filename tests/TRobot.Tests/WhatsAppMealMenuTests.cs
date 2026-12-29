using System.Net;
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

public sealed partial class WhatsAppIntegrationTests
{
    [Fact]
    public async Task MenuShowsDishesAndPeopleAsSoonAsTheyAreEnteredAndJokesUntilThen()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var gateway = new FakeGateway(); var service = Service(p, gateway, new Clock()); var person = await Activate(p, f, service);
        var plan = p.GetRequiredService<MealPlanService>(); var db = p.GetRequiredService<TRobotDbContext>();
        await EventToday(db);
        async Task<string> Menu(string text, string id) => (await service.IncomingAsync(Incoming(text, id))).ReplyText!;
        Assert.Contains(await Menu("!menu", "empty"), WhatsAppService.MenuEmptyTexts);
        Assert.Contains(await Menu("!menu 31/12", "empty-day"), WhatsAppService.MenuEmptyTexts);
        Assert.Equal(10, WhatsAppService.MenuEmptyTexts.Distinct().Count()); Assert.DoesNotContain(WhatsAppService.MenuEmptyTexts, x => x.Contains('\u2014'));

        var today = DateOnly.FromDateTime(Now); var (first, second, soup) = (today, today.AddDays(1), Guid.NewGuid()); var roast = Guid.NewGuid();
        await plan.AddAsync(f.OrganizerPersonId, f.EventId, soup, null, first, MealKind.Dinner, "Zuppa *calda*");
        await plan.AddAsync(f.OrganizerPersonId, f.EventId, roast, null, first, MealKind.Dinner, "Arrosto");
        await plan.AddAsync(f.OrganizerPersonId, f.EventId, Guid.NewGuid(), null, second, MealKind.Lunch, "Pasta");
        await plan.AddAsync(f.OrganizerPersonId, f.EventId, Guid.NewGuid(), null, today.AddDays(-1), MealKind.Lunch, "Piatto passato");
        await plan.AssignAsync(f.OrganizerPersonId, f.EventId, roast, [person], "cucina");
        var name = (await db.People.SingleAsync(x => x.Id == person)).DisplayName;
        var all = await Menu("!menu", "all");
        Assert.Contains($"• Arrosto\n   👉 {name} (cucina)\n• Zuppa ＊calda＊", all); Assert.Contains("Pasta", all); Assert.DoesNotContain("Piatto passato", all);
        Assert.Single(all.Split("🌙 Cena").Skip(1)); Assert.True(all.IndexOf("Cena", StringComparison.Ordinal) < all.IndexOf("Pranzo", StringComparison.Ordinal));
        Assert.Equal(all, await Menu("!MENU", "all-upper"));
        foreach (var text in new[] { $"!menu {second.Day}", $"!menu {second.Day}/{second.Month}", "!menu domani" })
        {
            var one = await Menu(text, text); Assert.Contains("Pasta", one); Assert.DoesNotContain("Arrosto", one);
        }
        await plan.UnassignAsync(f.OrganizerPersonId, f.EventId, roast, person);
        Assert.DoesNotContain(name, await Menu("!menu oggi", "unassigned"));
        Assert.Equal(0, gateway.Sends);
    }

    [Fact]
    public async Task MenuMissingDaysSyntaxAndLongMenusStayWithinTheReplyLimit()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider; var clock = new Clock();
        var service = Service(p, new FakeGateway(), clock); await Activate(p, f, service); var plan = p.GetRequiredService<MealPlanService>();
        await EventToday(p.GetRequiredService<TRobotDbContext>()); var today = DateOnly.FromDateTime(Now); var i = 0;
        async Task<string> Menu(string text) => (await service.IncomingAsync(Incoming(text, "limit-" + i++))).ReplyText!;
        for (var d = 0; d < 12; d++)
            for (var n = 0; n < 15; n++)
                await plan.AddAsync(f.OrganizerPersonId, f.EventId, Guid.NewGuid(), null, today.AddDays(d), (MealKind)(n % 3), $"Piatto {d}-{n} " + new string('x', d == 1 ? 180 : 30));
        var all = await Menu("!menu"); Assert.InRange(all.Length, 1, 2000);
        Assert.Contains("Piatto 0-14", all); Assert.Contains($"!menu {today.AddDays(1):dd}/{today.AddDays(1):MM}", all); Assert.DoesNotContain("Piatto 1-", all);
        Assert.Contains("e un altro giorno", all);
        // Every dish of a crowded day can be reached by following the command shown at the end.
        var command = "!menu domani"; var seen = new HashSet<int>(); var pages = 0;
        while (command is not null)
        {
            var reply = await Menu(command); pages++; Assert.InRange(reply.Length, 1, 2000);
            for (var n = 0; n < 15; n++) if (reply.Contains($"Piatto 1-{n} ")) Assert.True(seen.Add(n));
            command = reply.Split('\n')[^1] is var last && last.StartsWith("!menu") ? last : null;
        }
        Assert.Equal(15, seen.Count); Assert.True(pages > 1); Assert.Contains("Pagina inesistente", await Menu("!menu domani 9"));
        var missing = await Menu($"!menu {today.AddDays(20):dd}/{today.AddDays(20):MM}"); Assert.Contains("non è ancora deciso niente", missing); Assert.InRange(missing.Length, 1, 2000);
        foreach (var wrong in new[] { "!menu boh", "!menu 99", "!menu 40/40", "!menu 31/12 extra", "!menu 31/12 0", "!menu 31/12 1 2" }) Assert.Contains("ℹ️ Sintassi:\n!menu oppure", await Menu(wrong));
    }

    [Fact]
    public async Task PreferencesExplainThatOrganizersDecideWhenNoVoteExists()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var service = Service(p, new FakeGateway(), new Clock()); await Activate(p, f, service);
        var reply = await service.IncomingAsync(Incoming("!preferenze", "no-vote"));
        Assert.True(reply.ReplyPrivately); Assert.Contains("non si votano più", reply.ReplyText); Assert.Contains("!menu", reply.ReplyText);
        Assert.Empty(await p.GetRequiredService<TRobotDbContext>().Set<MealPreferenceSession>().Where(x => x.Step != MealPreferenceStep.Closed).ToListAsync());
    }

    private static async Task EventToday(TRobotDbContext db)
    { var ev = await db.Events.SingleAsync(); ev.UpdateDetails(ev.Name, Now, ev.TimeZoneId); await db.SaveChangesAsync(); }
}
