using System.Globalization;
using System.Text.Json;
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
    private static Guid RandomPerson(TRobotDbContext db, Guid eventId, string user, ParticipationStatus status,
        Household? household = null, HouseholdMemberKind kind = HouseholdMemberKind.Adult)
    {
        var person = SummaryPerson(db, eventId, status, household, kind);
        db.Add(new WhatsAppIdentityAlias(eventId, Options().Fingerprint("sender", user + "@lid"), person));
        return person;
    }

    private static bool RandomBackfires(string messageId)
    {
        var hash = Options().Fingerprint("message", Group + ":" + messageId);
        return uint.Parse(Options().Fingerprint("random-sender", hash)[..8], NumberStyles.HexNumber, CultureInfo.InvariantCulture) % 100 < 5;
    }

    [Fact]
    public async Task RandomBackfiresOnTheSenderInFivePercentOfMessagesWithDedicatedTexts()
    {
        Assert.InRange(Enumerable.Range(0, 10000).Count(i => RandomBackfires("rate-" + i)), 400, 600);
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var gateway = new FakeGateway(); var service = Service(p, gateway, new Clock()); var sender = await Activate(p, f, service);
        var db = p.GetRequiredService<TRobotDbContext>();
        var others = Enumerable.Range(0, 8).Select(i => "other" + i).ToArray();
        foreach (var user in others) RandomPerson(db, f.EventId, user, ParticipationStatus.Confirmed);
        await db.SaveChangesAsync();
        gateway.AvailableMembers = [new(Sender, [Alternate], "A"), .. others.Select(x => new GatewayMember(x + "@lid", [], x))];
        foreach (var id in Enumerable.Range(0, 10000).Select(i => "back-" + i).Where(RandomBackfires).Take(3))
        {
            var reply = await service.IncomingAsync(Incoming("!random", id));
            Assert.Equal(Sender, reply.ReplyMentionId);
            Assert.Contains(reply.ReplyText![("@" + Sender.Split('@')[0] + " ").Length..], WhatsAppService.RandomSenderTexts);
        }
        // Chi scrive ma risulta assente resta escluso anche in questo caso.
        (await db.EventParticipants.SingleAsync(x => x.PersonId == sender)).ChangeStatus(ParticipationStatus.Absent, Now);
        await db.SaveChangesAsync();
        var absent = await service.IncomingAsync(Incoming("!random", Enumerable.Range(0, 10000).Select(i => "away-" + i).First(RandomBackfires)));
        Assert.NotEqual(Sender, absent.ReplyMentionId); Assert.DoesNotContain("!random", absent.ReplyText);
    }

    [Fact]
    public void RandomTextsAreOneHundredDistinctAndAtMostOneHundredCharacters()
    {
        Assert.Equal(100, WhatsAppService.RandomJokeTexts.Count); Assert.Equal(100, WhatsAppService.RandomJokeTexts.Distinct().Count());
        Assert.Equal(20, WhatsAppService.RandomSenderTexts.Distinct().Count());
        Assert.All(WhatsAppService.RandomSenderTexts, text => Assert.Contains("!random", text));
        Assert.All(WhatsAppService.RandomJokeTexts.Concat(WhatsAppService.RandomSenderTexts), text =>
        {
            Assert.InRange(text.Length, 1, WhatsAppService.RandomTextMaxLength);
            Assert.DoesNotContain(((char)0x2014).ToString(), text); Assert.DoesNotContain("@", text); Assert.DoesNotContain("\n", text);
        });
    }

    [Fact]
    public async Task RandomMentionsOnlyAdultsInTheGroupWhoAreNotAbsentAndIsIdempotent()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var gateway = new FakeGateway(); var service = Service(p, gateway, new Clock()); await Activate(p, f, service);
        var db = p.GetRequiredService<TRobotDbContext>(); var household = new Household(f.EventId, "Nucleo", Guid.NewGuid()); db.Add(household);
        RandomPerson(db, f.EventId, "adult", ParticipationStatus.Confirmed);
        RandomPerson(db, f.EventId, "undecided", ParticipationStatus.Undecided);
        RandomPerson(db, f.EventId, "absent", ParticipationStatus.Absent);
        RandomPerson(db, f.EventId, "child", ParticipationStatus.Confirmed, household, HouseholdMemberKind.Child);
        RandomPerson(db, f.EventId, "left-group", ParticipationStatus.Confirmed);
        await db.SaveChangesAsync();
        gateway.AvailableMembers = [new(Sender, [Alternate], "A"), .. new[] { "adult", "undecided", "absent", "child", "unmapped" }
            .Select(x => new GatewayMember(x + "@lid", [], x))];
        var seen = new HashSet<string>(); var phrases = new HashSet<string>();
        for (var i = 0; i < WhatsAppService.RandomGroupLimit - 2; i++)
        {
            var reply = await service.IncomingAsync(Incoming("!RANDOM", "random-" + i));
            Assert.True(reply.Handled); Assert.False(reply.ReplyPrivately); Assert.NotNull(reply.ReplyOperationId);
            Assert.Equal(RandomBackfires("random-" + i), reply.ReplyMentionId == Sender);
            var prefix = "@" + reply.ReplyMentionId!.Split('@')[0] + " ";
            Assert.StartsWith(prefix, reply.ReplyText); Assert.Contains(reply.ReplyText![prefix.Length..], WhatsAppService.RandomJokeTexts.Concat(WhatsAppService.RandomSenderTexts));
            seen.Add(reply.ReplyMentionId); phrases.Add(reply.ReplyText[prefix.Length..]);
        }
        Assert.Subset(new HashSet<string> { Sender, "adult@lid", "undecided@lid" }, seen);
        Assert.Superset(new HashSet<string> { "adult@lid", "undecided@lid" }, seen);
        Assert.True(seen.Count > 1); Assert.True(phrases.Count > 1);
        // Diciannovesimo e ventesimo: testi fissi senza menzione, poi silenzio.
        foreach (var (id, text) in new[] { ("random-19", WhatsAppService.RandomWarning), ("random-20", WhatsAppService.RandomStop) })
        {
            var notice = await service.IncomingAsync(Incoming("!random", id));
            Assert.Equal(text, notice.ReplyText); Assert.Null(notice.ReplyMentionId); Assert.NotNull(notice.ReplyOperationId);
        }
        // Duplicati e messaggi oltre il limite non interrogano il gateway.
        var reads = gateway.MemberReads;
        Assert.Equal(new WhatsAppIncomingResult(true, true), await service.IncomingAsync(Incoming("!RANDOM", "random-0")));
        Assert.Equal(new WhatsAppIncomingResult(true), await service.IncomingAsync(Incoming("!random", "random-over")));
        Assert.Equal(reads, gateway.MemberReads);
        Assert.Equal(WhatsAppService.RandomGroupLimit, await db.Set<LocalAudit>().CountAsync(x => x.Action == WhatsAppService.RandomJokeAction));
    }

    [Fact]
    public async Task RandomStaysSilentForTenMinutesFromTheTwentiethReply()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var clock = new Clock(); var service = Service(p, new FakeGateway(), clock); await Activate(p, f, service);
        async Task<string?> Ask(string id) => (await service.IncomingAsync(At(Incoming("!random", id), clock))).ReplyText;
        for (var i = 1; i < WhatsAppService.RandomGroupLimit; i++) await Ask("early-" + i);
        clock.Utc = Now.AddMinutes(5); Assert.Equal(WhatsAppService.RandomStop, await Ask("twentieth"));
        // Le prime 19 sono uscite dalla finestra, ma il silenzio annunciato vale ancora.
        clock.Utc = Now.AddMinutes(14).AddSeconds(59); Assert.Null(await Ask("silent"));
        clock.Utc = Now.AddMinutes(15).AddSeconds(1); Assert.StartsWith("@", await Ask("again"));
        Assert.All(new[] { WhatsAppService.RandomWarning, WhatsAppService.RandomStop }, x => Assert.DoesNotContain(((char)0x2014).ToString(), x));
    }

    [Fact]
    public async Task RandomWithoutReachableMembersRepliesWithoutMentionAndOmitsTheFieldFromJson()
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var gateway = new FakeGateway(); var service = Service(p, gateway, new Clock()); await Activate(p, f, service);
        gateway.FailMembers = true;
        var reply = await service.IncomingAsync(Incoming("!random", "random-down"));
        Assert.Equal(WhatsAppService.RandomNoTarget, reply.ReplyText); Assert.Null(reply.ReplyMentionId);
        // Il gateway precedente rifiuta campi sconosciuti: senza menzione il campo non deve comparire.
        Assert.DoesNotContain("replyMentionId", JsonSerializer.Serialize(reply, JsonSerializerOptions.Web));
        Assert.Contains("replyMentionId", JsonSerializer.Serialize(reply with { ReplyMentionId = "1@lid" }, JsonSerializerOptions.Web));
    }

    [Theory]
    [InlineData("arguments")]
    [InlineData("feature-off")]
    [InlineData("unmapped-sender")]
    [InlineData("old")]
    public async Task RandomIsIgnoredWithArgumentsFeatureOffOrUnknownSender(string scenario)
    {
        await using var f = new LocalWebFactory(); using var scope = f.Services.CreateScope(); var p = scope.ServiceProvider;
        var gateway = new FakeGateway(); var service = Service(p, gateway, new Clock()); await Activate(p, f, service);
        var db = p.GetRequiredService<TRobotDbContext>(); var message = Incoming("!random", "random-ignored");
        if (scenario == "arguments") message = message with { Text = "!random 2" };
        if (scenario == "unmapped-sender") message = message with { SenderIds = ["stranger@lid"] };
        if (scenario == "old") message = message with { TimestampUnixSeconds = message.TimestampUnixSeconds - 121 };
        var reads = gateway.MemberReads;
        Assert.Contains("!random", (await service.IncomingAsync(Incoming("!aiuto", "help-on"))).ReplyText);
        if (scenario == "feature-off")
        {
            (await db.Set<WhatsAppConnection>().SingleAsync()).UpdateFeatures(new(WhatsAppFeature.All & ~WhatsAppFeature.FunReplies)); await db.SaveChangesAsync();
            Assert.DoesNotContain("!random", (await service.IncomingAsync(Incoming("!aiuto", "help-off"))).ReplyText);
        }
        Assert.Equal(new WhatsAppIncomingResult(false), await service.IncomingAsync(message)); Assert.Equal(reads, gateway.MemberReads);
        Assert.Empty(await db.Set<LocalAudit>().Where(x => x.Action == WhatsAppService.RandomJokeAction).ToListAsync());
    }
}
