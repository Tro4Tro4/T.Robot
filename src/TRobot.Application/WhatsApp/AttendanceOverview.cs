using TRobot.Application.Attendance;
using TRobot.Domain;

namespace TRobot.Application.WhatsApp;

public sealed record AttendanceStayRow(Guid PersonId, string Name, ParticipationStatus Status, AttendanceStay? Stay);
public sealed record AttendanceDailyCount(DateOnly Day, int People);
public sealed record AttendanceOverview(Guid EventId, string EventName, IReadOnlyList<AttendanceStayRow> People,
    IReadOnlyList<AttendanceDailyCount> Days, AttendanceCollectionInfo Collection,
    IReadOnlyList<AttendanceQuestionView>? Questions = null, ParticipationFeeOverview? ParticipationFees = null,
    IReadOnlyList<FamilyOption>? Families = null)
{
    public IReadOnlyList<AttendanceStayRow> Pending => People.Where(p => p.Status is ParticipationStatus.NoResponse or ParticipationStatus.Undecided
        || p.Status == ParticipationStatus.Confirmed && p.Stay is null).ToArray();
}

public sealed partial class WhatsAppService
{
    public async Task<AttendanceOverview> AttendanceOverviewAsync(Guid actorId, Guid eventId, CancellationToken ct = default)
    {
        await operations.AuthorizeAsync(actorId, eventId, ct);
        var ev = (await store.EventAsync(eventId, ct))!;
        var people = await store.ParticipationsAsync(eventId, ct);
        var stays = await WithImplicitStaysAsync(eventId, people.Where(p => p.Status == ParticipationStatus.Confirmed).Select(p => p.PersonId),
            (await store.ListAsync<AttendanceStay>(eventId, ct)).ToDictionary(s => s.Id), ct);
        var rows = people.Select(p => new AttendanceStayRow(p.PersonId, p.Name, p.Status,
            stays.GetValueOrDefault(p.PersonId))).ToArray();
        var counts = rows.Where(p => p.Status == ParticipationStatus.Confirmed && p.Stay is not null)
            .SelectMany(p => Enumerable.Range(0, p.Stay!.Days).Select(offset => p.Stay.Arrival.AddDays(offset)))
            .GroupBy(day => day).OrderBy(g => g.Key).Select(g => new AttendanceDailyCount(g.Key, g.Count())).ToArray();
        var collection = await AttendanceCollectionInfoAsync(eventId, ct);
        await operations.AuthorizeAsync(actorId, eventId, ct);
        return new(eventId, ev.Name, rows, counts, collection, await AttendanceQuestionViewsAsync(eventId, ct),
            await ParticipationFeeService.ComputeAsync(store, eventId, ct), await FamiliesAsync(actorId, eventId, ct));
    }
}
