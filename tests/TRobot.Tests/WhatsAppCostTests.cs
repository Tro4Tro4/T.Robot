using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TRobot.Application.Lodging;
using TRobot.Application.Local;
using TRobot.Application.WhatsApp;
using TRobot.Domain;
using TRobot.Infrastructure.Persistence;
using LocalWebFactory = TRobot.Tests.WebFlowTests.LocalWebFactory;

namespace TRobot.Tests;

public sealed partial class WhatsAppIntegrationTests
{
    private static AccommodationCostService CostService(IServiceProvider p)
    { var store = p.GetRequiredService<ILocalStore>(); return new(store, new LocalOperations(store, TimeProvider.System)); }

    [Fact]
    public async Task CostCommandStaysSilentWhenTheEventHasNoRates()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var service = Service(p, new FakeGateway(), new Clock()); await Activate(p, f, service);
        var reply = await service.IncomingAsync(Incoming("!costo", "cost-none"));
        Assert.True(reply.Handled); Assert.Null(reply.ReplyText);
    }

    [Fact]
    public async Task CostCommandRepliesPrivatelyWithTheTotalAndTheFamilyTotal()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var service = Service(p, new FakeGateway(), new Clock()); var sender = await Activate(p, f, service);
        var db = p.GetRequiredService<TRobotDbContext>(); var costs = CostService(p);
        (await db.EventParticipants.SingleAsync()).ChangeStatus(ParticipationStatus.Confirmed, Now);
        var household = new Household(f.EventId, "Famiglia Sintetica", Guid.NewGuid()); db.Add(household);
        db.Add(new HouseholdMember(f.EventId, household.Id, sender, HouseholdMemberKind.Adult, null, Guid.NewGuid()));
        var child = SummaryPerson(db, f.EventId, ParticipationStatus.Confirmed, household, HouseholdMemberKind.Child);
        var stranger = SummaryPerson(db, f.EventId, ParticipationStatus.Confirmed);
        foreach (var id in new[] { sender, child, stranger }) { var stay = new AttendanceStay(f.EventId, id); stay.Set(new DateOnly(2030, 12, 30), 4); db.Add(stay); }
        await db.SaveChangesAsync();
        await costs.SaveRateAsync(f.OrganizerPersonId, f.EventId, 3, 150m, true);
        await costs.SetChargesAsync(f.OrganizerPersonId, f.EventId, 1m, 15m, 0, true);

        // Appartamento non ancora assegnato: totale provvisorio senza adeguamento energetico.
        var reply = await service.IncomingAsync(Incoming("!costo", "cost-1"));
        var text = reply.ReplyText!;
        Assert.True(reply.Handled); Assert.True(reply.ReplyPrivately); Assert.Null(reply.Reaction);
        Assert.Contains("Affitto: 150 €", text); Assert.Contains("Tassa di soggiorno: 3 €", text);
        Assert.Contains("da definire", text); Assert.Contains("Totale per te: 153 €", text); Assert.Contains("provvisorio", text);
        Assert.Contains("Nucleo Famiglia Sintetica: 231 €", text); Assert.Contains("1 adulto e 1 bambino", text);
        Assert.DoesNotContain("NOME INDIVIDUALE PRIVATO", text); Assert.True(text.Length < 2000);

        // Un appartamento: 15 EUR a notte divisi tra i 2 adulti = 22,50 a testa in 3 notti; il bambino e' escluso.
        var apartment = new LodgingApartment(Guid.NewGuid(), f.EventId, "Appartamento", null); db.Add(apartment);
        var room = new LodgingRoom(Guid.NewGuid(), f.EventId, apartment.Id, "Camera", 4, null); db.Add(room);
        foreach (var id in new[] { sender, child, stranger }) db.Add(new LodgingAssignment(f.EventId, id, room.Id));
        // Spesa comune approvata anticipata dal mittente: 175 EUR ripartiti per peso (adulto 1, bambino 0,5).
        var expense = new Expense(f.EventId, Guid.NewGuid(), sender, f.OrganizerPersonId, "Spesa comune", 250m, Now);
        expense.Transition(ExpenseStatus.Approved, true, Now); db.Add(expense);
        await db.SaveChangesAsync();
        var full = (await service.IncomingAsync(Incoming("!costo", "cost-2"))).ReplyText!;
        Assert.Contains("Adeguamento energetico: 22,50 €", full); Assert.DoesNotContain("provvisorio", full);
        // Quota spese: 250 / 2,5 = 100 per l'adulto, 50 per il bambino. Totale: 150 + 3 + 22,50 + 100 = 275,50.
        Assert.Contains("Spese comuni, la tua quota: 100 €", full); Assert.Contains("Totale per te: 275,50 €", full);
        Assert.Contains("Già versato o anticipato: 250 €", full); Assert.Contains("Ancora da versare: 25,50 €", full);
        // Nucleo: adulto 275,50 + bambino (75 + 3 + 50 = 128) = 403,50.
        Assert.Contains("Nucleo Famiglia Sintetica: 403,50 €", full);
        Assert.Contains("Ancora da versare: 153,50 €", full);
    }

    [Fact]
    public async Task CostCommandIgnoresArgumentsAndUnconfirmedSenders()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var service = Service(p, new FakeGateway(), new Clock()); await Activate(p, f, service);
        await CostService(p).SaveRateAsync(f.OrganizerPersonId, f.EventId, 3, 150m, true);
        var notConfirmed = (await service.IncomingAsync(Incoming("!costo", "cost-unconfirmed"))).ReplyText!;
        Assert.Contains("Non ti trovo tra i confermati", notConfirmed);
        var withArguments = await service.IncomingAsync(Incoming("!costo 1", "cost-args"));
        Assert.Null(withArguments.ReplyText);
    }
}
