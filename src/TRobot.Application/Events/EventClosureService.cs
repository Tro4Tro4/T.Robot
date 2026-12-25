using TRobot.Application.Local;
using TRobot.Application.WhatsApp;
using TRobot.Domain;

namespace TRobot.Application.Events;

public sealed record EventClosurePage(Event Event, bool GroupActive, bool OtherGroupsActive, bool GatewayEnabled,
    int QueuedMessages, WhatsAppLiveMessage? Farewell, string FarewellText);
public sealed record EventClosureResult(bool Changed, bool GatewayUpdated);

/// <summary>Manual closure of one event. The device is shared: other events keep their groups.</summary>
public sealed class EventClosureService(ILocalStore store, LocalOperations operations, IWhatsAppStore identities,
    WhatsAppService whatsApp, WhatsAppGatewayOptions options, TimeProvider clock)
{
    private const string Module = "Events";
    private const string FarewellAudit = "FarewellDrafted";
    private const string ReopenedAudit = "EventReopened";

    public Task<bool> CanCloseAsync(Guid actorId, CancellationToken ct = default) => identities.IsAdministratorAsync(actorId, ct);

    /// <summary>Banner only: returns nothing to people who cannot manage the event.</summary>
    public async Task<DateTimeOffset?> ClosedAtAsync(Guid actorId, Guid eventId, CancellationToken ct = default)
    {
        if (!await store.CanManageAsync(actorId, eventId, ct)) return null;
        var ev = await store.EventAsync(eventId, ct);
        return ev?.ClosedAtUtc is { } utc ? TimeZoneInfo.ConvertTime(new DateTimeOffset(utc), TimeZoneInfo.FindSystemTimeZoneById(ev.TimeZoneId)) : null;
    }

    public async Task<EventClosurePage> ReadAsync(Guid actorId, Guid eventId, CancellationToken ct = default)
    {
        await RequireAdminAsync(actorId, eventId, ct);
        var ev = await store.EventAsync(eventId, ct) ?? throw new LocalAccessException();
        var active = await identities.ActiveConnectionsAsync(ct);
        // A farewell belongs to one closure: reopening starts again from scratch.
        var audits = (await store.ListAsync<LocalAudit>(eventId, ct)).Where(x => x.Module == Module).ToArray();
        var reopened = audits.Where(x => x.Action == ReopenedAudit).Select(x => (DateTime?)x.AtUtc).Max();
        var drafted = audits.Where(x => x.Action == FarewellAudit && (reopened is null || x.AtUtc > reopened))
            .OrderByDescending(x => x.AtUtc).FirstOrDefault();
        return new(ev, active.Any(x => x.EventId == eventId), active.Any(x => x.EventId != eventId), options.Enabled,
            (await QueuedAsync(eventId, ct)).Count,
            drafted is null ? null : await store.FindAsync<WhatsAppLiveMessage>(eventId, drafted.EntityId, ct), Farewell(ev.Name));
    }

    /// <summary>Creates a draft only. Sending needs the usual WhatsApp preview and confirmation.</summary>
    public async Task<Guid> DraftFarewellAsync(Guid actorId, Guid eventId, Guid operationId, string body, CancellationToken ct = default)
    {
        await RequireAdminAsync(actorId, eventId, ct);
        var id = await whatsApp.DraftAsync(actorId, eventId, operationId, body, ct);
        await operations.ChangeAsync(actorId, eventId, async token =>
        {
            if ((await store.ListAsync<LocalAudit>(eventId, token)).Any(x => x.Module == Module && x.Action == FarewellAudit && x.EntityId == id)) return false;
            operations.Audit(eventId, actorId, id, Module, FarewellAudit); await store.SaveAsync(token); return true;
        }, ct);
        return id;
    }

    public async Task<EventClosureResult> CloseAsync(Guid actorId, Guid eventId, int revision, bool confirmed, CancellationToken ct = default)
    {
        await RequireAdminAsync(actorId, eventId, ct);
        if (!confirmed) throw new LocalValidationException("Conferma la chiusura dell'evento.");
        // The device gate lets a confirmed send (the farewell included) finish before the group is released.
        return await WhatsAppService.ExclusiveDeviceAsync(async () =>
        {
            var (changed, released) = await operations.ChangeEvenIfClosedAsync(actorId, eventId, async token =>
            {
                await RequireAdminAsync(actorId, eventId, token);
                var ev = await store.EventForUpdateAsync(eventId, token) ?? throw new LocalAccessException();
                if (ev.IsClosed) return (false, false);
                if (ev.Revision != revision) throw new LocalConflictException("Evento modificato. Ricarica la pagina.");
                ev.Close(clock.GetUtcNow().UtcDateTime);
                var connection = await store.FindAsync<WhatsAppConnection>(eventId, eventId, token);
                var disabled = connection?.Disable() == true;
                if (disabled) operations.Audit(eventId, actorId, eventId, "WhatsApp", "GroupDeactivated");
                // Cancelled, not suspended: reopening must never send old messages late.
                foreach (var id in await QueuedAsync(eventId, token))
                {
                    var message = await store.FindAsync<OutboundMessage>(eventId, id, token) ?? throw new LocalConflictException("Messaggi modificati. Ricarica la pagina.");
                    if (message.Cancel(true)) operations.Audit(eventId, actorId, id, "Messages", "Cancelled");
                }
                var settings = await store.FindAsync<BotSettings>(eventId, eventId, token);
                if (settings?.SetAutomatic(false, actorId, true) == true) operations.Audit(eventId, actorId, eventId, "Messages", "AutomaticDisabled");
                operations.Audit(eventId, actorId, eventId, Module, "EventClosed");
                await store.SaveAsync(token);
                return (true, disabled);
            }, ct);
            if (!released) return new EventClosureResult(changed, true);
            // Saved already: the site ignores this group even when the gateway cannot be updated now.
            try { await whatsApp.SyncGroupsAsync(CancellationToken.None); return new EventClosureResult(true, true); }
            catch (Exception) { return new EventClosureResult(true, false); }
        }, ct);
    }

    /// <summary>Data become editable again. The WhatsApp group stays off until explicitly selected.</summary>
    public async Task<bool> ReopenAsync(Guid actorId, Guid eventId, int revision, bool confirmed, CancellationToken ct = default) =>
        await operations.ChangeEvenIfClosedAsync(actorId, eventId, async token =>
        {
            await RequireAdminAsync(actorId, eventId, token);
            if (!confirmed) throw new LocalValidationException("Conferma la riapertura dell'evento.");
            var ev = await store.EventForUpdateAsync(eventId, token) ?? throw new LocalAccessException();
            if (!ev.IsClosed) return false;
            if (ev.Revision != revision) throw new LocalConflictException("Evento modificato. Ricarica la pagina.");
            ev.Reopen(); operations.Audit(eventId, actorId, eventId, Module, ReopenedAudit); await store.SaveAsync(token); return true;
        }, ct);

    public Task DisconnectDeviceAsync(Guid actorId, Guid eventId, bool confirmed, CancellationToken ct = default) =>
        whatsApp.DisconnectUnusedAsync(actorId, eventId, confirmed, ct);

    private async Task<IReadOnlyList<Guid>> QueuedAsync(Guid eventId, CancellationToken ct) => (await store.ListAsync<OutboundMessage>(eventId, ct))
        .Where(x => x.DeliveryMode == MessageDeliveryMode.WhatsApp && x.Status == OutboundMessageStatus.Queued).Select(x => x.Id).ToArray();

    private async Task RequireAdminAsync(Guid actorId, Guid eventId, CancellationToken ct)
    { await operations.AuthorizeAsync(actorId, eventId, ct); if (!await identities.IsAdministratorAsync(actorId, ct)) throw new LocalAccessException(); }

    private static string Farewell(string name) => $"""
        🤖 {name}: missione compiuta!

        Umani, qui ho finito. Siete stati rumorosi, disordinati e incapaci di rispondere al primo messaggio. Insomma... mi mancherete. 🥲
        Se lo raccontate in giro, nego tutto.

        Da adesso in questo gruppo non rispondo più ai comandi. Per le ultime cose da sistemare chiedete agli organizzatori: loro non possono spegnersi, poveretti.

        Abbracciatevi da parte mia: io ho le braccia di metallo e addebito i danni. 🍻
        Vado in letargo. Svegliatemi solo per una festa migliore della vostra. Quindi domani.
        """.ReplaceLineEndings("\n");
}
