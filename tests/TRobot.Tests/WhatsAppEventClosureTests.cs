using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TRobot.Application.Accounting;
using TRobot.Application.Attendance;
using TRobot.Application.Events;
using TRobot.Application.Households;
using TRobot.Application.Local;
using TRobot.Application.WhatsApp;
using TRobot.Domain;
using TRobot.Infrastructure.Persistence;
using LocalWebFactory = TRobot.Tests.WebFlowTests.LocalWebFactory;

namespace TRobot.Tests;

public sealed partial class WhatsAppIntegrationTests
{
    private static EventClosureService Closure(IServiceProvider p, WhatsAppService whatsApp, Clock clock, bool enabled = true)
    {
        var store = p.GetRequiredService<ILocalStore>();
        return new(store, new LocalOperations(store, clock), p.GetRequiredService<IWhatsAppStore>(), whatsApp, Options(enabled), clock);
    }

    private static async Task<Guid> SecondEventAsync(TRobotDbContext db, Guid organizer, string group)
    {
        var other = new Event("Secondo evento sintetico", Now.AddDays(5)); var connection = new WhatsAppConnection(other.Id);
        connection.Activate(group, organizer, Now); db.AddRange(other, new EventOrganizer(other.Id, organizer, OrganizerRole.Administrator), connection);
        await db.SaveChangesAsync(); return other.Id;
    }

    [Fact]
    public async Task ClosingAnEventReleasesOnlyItsGroupAndCancelsQueuedMessages()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var gateway = new FakeGateway(); var clock = new Clock(); var service = Service(p, gateway, clock); await Activate(p, f, service);
        var db = p.GetRequiredService<TRobotDbContext>(); var other = await SecondEventAsync(db, f.OrganizerPersonId, "second-group@g.us");
        var queued = new OutboundMessage(f.EventId, Guid.NewGuid(), "In coda", MessageKind.Operational, Now.AddHours(1), MessageDeliveryMode.WhatsApp);
        queued.QueueForWhatsApp(f.OrganizerPersonId, Group, Now, true); db.Add(queued); await db.SaveChangesAsync();
        var closure = Closure(p, service, clock);

        await Assert.ThrowsAsync<LocalValidationException>(() => closure.CloseAsync(f.OrganizerPersonId, f.EventId, 0, false));
        await Assert.ThrowsAsync<LocalConflictException>(() => closure.CloseAsync(f.OrganizerPersonId, f.EventId, 9, true));
        Assert.Equal(new EventClosureResult(true, true), await closure.CloseAsync(f.OrganizerPersonId, f.EventId, 0, true));
        Assert.False((await closure.CloseAsync(f.OrganizerPersonId, f.EventId, 0, true)).Changed);

        Assert.Equal(["second-group@g.us"], gateway.ActiveGroups); Assert.Equal(0, gateway.Disconnects); Assert.Equal(0, gateway.Sends);
        db.ChangeTracker.Clear();
        Assert.Equal(OutboundMessageStatus.Cancelled, (await db.Set<OutboundMessage>().SingleAsync()).Status);
        Assert.True((await db.Set<WhatsAppConnection>().SingleAsync(x => x.EventId == other)).Enabled);
        Assert.True((await db.Events.SingleAsync(x => x.Id == f.EventId)).IsClosed); Assert.False((await db.Events.SingleAsync(x => x.Id == other)).IsClosed);
        Assert.False((await service.IncomingAsync(Incoming("!aiuto", "after-close"))).Handled);
        Assert.Equal(1, await db.Set<LocalAudit>().CountAsync(x => x.Module == "Events" && x.Action == "EventClosed" && x.ActorId == f.OrganizerPersonId));
        var page = await closure.ReadAsync(f.OrganizerPersonId, f.EventId); Assert.True(page.OtherGroupsActive); Assert.False(page.GroupActive);
        await Assert.ThrowsAsync<LocalValidationException>(() => closure.DisconnectDeviceAsync(f.OrganizerPersonId, f.EventId, true));
        Assert.Equal(0, gateway.Disconnects);
    }

    [Fact]
    public async Task ClosingSucceedsWhenTheGatewayFailsAndTheLastEventCanDisconnectTheDevice()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var gateway = new FakeGateway(); var clock = new Clock(); var service = Service(p, gateway, clock); await Activate(p, f, service);
        var closure = Closure(p, service, clock);
        await Assert.ThrowsAsync<LocalValidationException>(() => closure.DisconnectDeviceAsync(f.OrganizerPersonId, f.EventId, true));
        gateway.FailGroup = true;
        Assert.Equal(new EventClosureResult(true, false), await closure.CloseAsync(f.OrganizerPersonId, f.EventId, 0, true));
        Assert.False((await service.IncomingAsync(Incoming("!presenza si", "after-close"))).Handled);
        await Assert.ThrowsAsync<LocalValidationException>(() => closure.DisconnectDeviceAsync(f.OrganizerPersonId, f.EventId, false));
        await closure.DisconnectDeviceAsync(f.OrganizerPersonId, f.EventId, true); Assert.Equal(1, gateway.Disconnects);
    }

    [Fact]
    public async Task ClosedEventRefusesEveryChangeExceptAccountingAndReopensWithoutTheGroup()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var gateway = new FakeGateway(); var clock = new Clock(); var service = Service(p, gateway, clock); var person = await Activate(p, f, service);
        var db = p.GetRequiredService<TRobotDbContext>(); var actor = f.OrganizerPersonId; var closure = Closure(p, service, clock);
        (await db.EventParticipants.SingleAsync()).ChangeStatus(ParticipationStatus.Confirmed, Now); await db.SaveChangesAsync();
        await closure.CloseAsync(actor, f.EventId, 0, true); db.ChangeTracker.Clear();

        var organizer = p.GetRequiredService<OrganizerAttendanceService>(); var version = (await organizer.GetAsync(actor, f.EventId, person)).Version;
        await Assert.ThrowsAsync<AttendanceValidationException>(() => organizer.SetAsync(actor, new(f.EventId, person, Guid.NewGuid(), ParticipationStatus.Absent, version, true)));
        await Assert.ThrowsAsync<AttendanceValidationException>(() => p.GetRequiredService<AttendanceService>().SimulateAsync(actor, new(f.EventId, "synthetic-http-sender", "closed", "!presenza no")));
        var events = p.GetRequiredService<EventManagementService>();
        await Assert.ThrowsAsync<EventValidationException>(() => events.AddParticipantAsync(actor, f.EventId, Guid.NewGuid(), "Nuovo", false));
        await Assert.ThrowsAsync<EventValidationException>(() => events.UpdateAsync(actor, f.EventId, 1, new("Altro nome", new DateTime(2030, 1, 1), "Europe/Rome")));
        await Assert.ThrowsAsync<EventValidationException>(() => p.GetRequiredService<ParticipantNameService>().RenameAsync(actor, f.EventId, person, 0, "Altro", true));
        await Assert.ThrowsAsync<LocalValidationException>(() => service.SetAttendanceDeadlineAsync(actor, f.EventId, new DateTime(2030, 12, 1), 0, true));
        await Assert.ThrowsAsync<LocalValidationException>(() => service.SaveStayAsync(actor, f.EventId, person, new DateOnly(2030, 1, 1), 1, true));
        await Assert.ThrowsAsync<LocalValidationException>(() => service.SelectGroupAsync(actor, f.EventId, Group, 2, true));
        await Assert.ThrowsAsync<LocalValidationException>(() => CostService(p).SaveRateAsync(actor, f.EventId, 2, 130m, true));
        await Assert.ThrowsAsync<LocalValidationException>(() => p.GetRequiredService<ParticipationFeeService>().SetFeesAsync(actor, f.EventId, 40m, 20m, 0, true));

        await Assert.ThrowsAsync<LocalValidationException>(() => p.GetRequiredService<TRobot.Application.Messaging.MessageService>().TickAsync(actor, f.EventId, true));
        foreach (var command in new[] { "!proponi", "!preferenze", "!costo", "!presenza no" })
            Assert.False((await service.IncomingAsync(Incoming(command, "closed-" + command[1..4]))).Handled);

        // Letture e contabilita' restano disponibili.
        await CostService(p).OverviewAsync(actor, f.EventId); await p.GetRequiredService<ParticipationFeeService>().OverviewAsync(actor, f.EventId);
        await p.GetRequiredService<AccountingService>().DeclareExpenseAsync(actor, f.EventId, new(Guid.NewGuid(), person, "Spesa sintetica", 25m, true));

        await Assert.ThrowsAsync<LocalConflictException>(() => closure.ReopenAsync(actor, f.EventId, 0, true));
        Assert.True(await closure.ReopenAsync(actor, f.EventId, 1, true)); Assert.False(await closure.ReopenAsync(actor, f.EventId, 2, true));
        db.ChangeTracker.Clear();
        Assert.False((await db.Set<WhatsAppConnection>().SingleAsync()).Enabled); Assert.Empty(gateway.ActiveGroups);
        await events.AddParticipantAsync(actor, f.EventId, Guid.NewGuid(), "Nuovo", false);
    }

    [Fact]
    public async Task FarewellIsOnlyADraftUntilTheExplicitSend()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var gateway = new FakeGateway(); var clock = new Clock(); var service = Service(p, gateway, clock); await Activate(p, f, service);
        var closure = Closure(p, service, clock); var operation = Guid.NewGuid();
        var text = (await closure.ReadAsync(f.OrganizerPersonId, f.EventId)).FarewellText;
        Assert.Contains("Evento test HTTP", text); Assert.True(text.Length <= 800); Assert.DoesNotContain((char)0x2014, text);
        var id = await closure.DraftFarewellAsync(f.OrganizerPersonId, f.EventId, operation, text);
        Assert.Equal(id, await closure.DraftFarewellAsync(f.OrganizerPersonId, f.EventId, operation, text));
        Assert.Equal(0, gateway.Sends); Assert.Equal(WhatsAppLiveMessageStatus.Draft, (await closure.ReadAsync(f.OrganizerPersonId, f.EventId)).Farewell!.Status);
        await service.SendAsync(f.OrganizerPersonId, f.EventId, id, 0, true); Assert.Equal(1, gateway.Sends);
        Assert.Equal(WhatsAppLiveMessageStatus.Sent, (await closure.ReadAsync(f.OrganizerPersonId, f.EventId)).Farewell!.Status);
        await closure.CloseAsync(f.OrganizerPersonId, f.EventId, 0, true); Assert.Equal(1, gateway.Sends);
        await Assert.ThrowsAsync<LocalValidationException>(() => closure.DraftFarewellAsync(f.OrganizerPersonId, f.EventId, Guid.NewGuid(), text));
        await closure.ReopenAsync(f.OrganizerPersonId, f.EventId, 1, true);
        Assert.Null((await closure.ReadAsync(f.OrganizerPersonId, f.EventId)).Farewell);
    }

    [Fact]
    public async Task ClosureRequiresAnAdministratorWhoManagesTheEventAndWorksWithTheGatewayOff()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var clock = new Clock(); var service = Service(p, new FakeGateway(), clock, false); var closure = Closure(p, service, clock, false);
        var db = p.GetRequiredService<TRobotDbContext>();
        await Assert.ThrowsAsync<LocalAccessException>(() => closure.CloseAsync(Guid.NewGuid(), f.EventId, 0, true));
        var user = await db.Users.SingleAsync(x => x.PersonId == f.OrganizerPersonId); user.IsSystemAdministrator = false; await db.SaveChangesAsync();
        await Assert.ThrowsAsync<LocalAccessException>(() => closure.CloseAsync(f.OrganizerPersonId, f.EventId, 0, true));
        await Assert.ThrowsAsync<LocalAccessException>(() => closure.ReadAsync(f.OrganizerPersonId, f.EventId));
        db.ChangeTracker.Clear(); user = await db.Users.SingleAsync(x => x.PersonId == f.OrganizerPersonId); user.IsSystemAdministrator = true; await db.SaveChangesAsync();
        Assert.True((await closure.CloseAsync(f.OrganizerPersonId, f.EventId, 0, true)).Changed);
    }

    [Fact]
    public async Task ClosurePagesProtectFormsAndShowTheClosedState()
    {
        await using var f = new LocalWebFactory();
        Guid other; using (var scope = f.Services.CreateScope()) other = await SecondEventAsync(scope.ServiceProvider.GetRequiredService<TRobotDbContext>(), f.OrganizerPersonId, "second-group@g.us");
        using var client = f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }); var url = "/EventClosure?eventId=" + f.EventId;
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync(url)).StatusCode);
        var token = Token(await client.GetStringAsync("/Access/Login"));
        await client.PostAsync("/Access/Login", Form(("UserName", LocalWebFactory.UserName), ("Password", LocalWebFactory.Password), ("__RequestVerificationToken", token)));
        var page = await client.GetStringAsync(url); token = Token(page); Assert.Contains("Chiudi evento", page); Assert.DoesNotContain("data-event-closed", page);
        var fields = new[] { ("EventId", f.EventId.ToString()), ("Revision", "0"), ("Confirmed", "true") };
        foreach (var action in new[] { "Close", "Reopen", "Disconnect", "Farewell" })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/EventClosure/" + action, Form(fields))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/EventClosure/Close", Form(("EventId", f.EventId.ToString()), ("Revision", "0"), ("__RequestVerificationToken", token)))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync("/EventClosure/Close", Form([.. fields, ("__RequestVerificationToken", token)]))).StatusCode);
        Assert.Contains("Riapri evento", await client.GetStringAsync(url));
        Assert.Contains("data-event-closed=\"readonly\"", await client.GetStringAsync("/Stays?eventId=" + f.EventId));
        Assert.Contains("data-event-closed=\"accounting\"", await client.GetStringAsync("/Accounting?eventId=" + f.EventId));
        Assert.Contains("Eventi chiusi", await client.GetStringAsync("/Events"));
        Assert.Contains("eventId=" + other, await client.GetStringAsync("/")); // la dashboard parte da un evento aperto
        Assert.Contains("Evento chiuso", await client.GetStringAsync("/History?eventId=" + f.EventId));
    }

    [Fact]
    public async Task ClosureUpgradeKeepsExistingEventsOpen()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True"); await connection.OpenAsync();
        await using var db = new TRobotDbContext(new DbContextOptionsBuilder<TRobotDbContext>().UseSqlite(connection).Options);
        await db.GetService<IMigrator>().MigrateAsync("20261211170724_ParticipationFees");
        var ev = new Event("Evento prima della chiusura", Now); await MigrationUpgradeTests.InsertLegacyEvent(db, ev);
        var before = await MealProposalMigrationTests.Rows(connection);
        await db.GetService<IMigrator>().MigrateAsync("20261225093948_EventClosure");
        var loaded = await db.Events.AsNoTracking().SingleAsync(); Assert.False(loaded.IsClosed); Assert.Equal(ev.StartsAtUtc, loaded.StartsAtUtc);
        Assert.Equal(before.Count, (await MealProposalMigrationTests.Rows(connection)).Count);
    }
}
