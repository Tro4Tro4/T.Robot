using TRobot.Application.Attendance;
using TRobot.Application.Local;
using TRobot.Domain;

namespace TRobot.Application.WhatsApp;

public sealed partial class WhatsAppService(ILocalStore store, IWhatsAppStore identities, LocalOperations operations,
    IWhatsAppGateway gateway, WhatsAppGatewayOptions options, TimeProvider clock)
{
    private static readonly SemaphoreSlim DeviceGate = new(1, 1);

    public async Task<WhatsAppMessagePreview> PreviewAsync(Guid actorId, Guid eventId, Guid messageId, CancellationToken ct = default)
    {
        await operations.AuthorizeAsync(actorId, eventId, ct);
        var ev = await store.EventAsync(eventId, ct) ?? throw new LocalAccessException();
        var message = await store.FindAsync<WhatsAppLiveMessage>(eventId, messageId, ct) ?? throw new LocalValidationException("Messaggio non trovato in questo evento.");
        string? groupName = null;
        var pinMatches = false;
        var metadataStatus = "Gateway disattivato: nome del gruppo non verificabile.";
        if (options.Enabled)
        {
            try
            {
                options.RequireEnabled();
                var health = await gateway.HealthAsync(ct);
                metadataStatus = "Dispositivo non collegato: nome del gruppo non verificabile. Ricollega il dispositivo e verifica il gruppo.";
                if (health.Status == "connected")
                {
                    // Resolve only the immutable recipient approved in this message. Other
                    // group names, QR data and membership metadata never enter this DTO.
                    var matches = (await gateway.GroupsAsync(ct)).Where(x => x.Id == message.GroupId).Take(2).ToArray();
                    if (matches.Length == 1 && !string.IsNullOrWhiteSpace(matches[0].Name) && matches[0].Name.Length <= 200)
                        groupName = matches[0].Name.Trim();
                    pinMatches = health.IsActive(message.GroupId);
                    metadataStatus = groupName is null ? "Nome del gruppo non disponibile per l'ID approvato. Invio disabilitato."
                        : !pinMatches ? "Il gruppo attivo sul dispositivo non corrisponde al destinatario approvato. Invio disabilitato."
                        : "Destinatario verificato: nome e ID corrispondono al gruppo attivo.";
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                // A failed lookup must preserve historical visibility without inventing a
                // recipient or propagating gateway diagnostics/private metadata to the UI.
                groupName = null; pinMatches = false;
                metadataStatus = "Gateway non raggiungibile: nome del gruppo non verificabile. Invio disabilitato; riprova quando il gateway è disponibile.";
            }
        }
        await operations.AuthorizeAsync(actorId, eventId, ct);
        // Re-read a detached snapshot after the external lookup; a concurrent group change
        // must not be hidden by EF's tracked instance from an earlier request operation.
        var connection = (await store.ListAsync<WhatsAppConnection>(eventId, ct)).SingleOrDefault(x => x.Id == eventId);
        var bindingMatches = connection?.Enabled == true && connection.GroupId == message.GroupId
            && connection.Revision == message.ConnectionRevision && connection.ActorId is { } activator
            && await store.CanManageAsync(activator, eventId, ct) && await identities.IsAdministratorAsync(activator, ct);
        if (!bindingMatches)
            metadataStatus = "Il collegamento è cambiato o non è più autorizzato rispetto alla bozza. Per un nuovo invio prepara una nuova bozza dopo aver verificato il gruppo attivo.";
        return new(ev.Name, message, groupName, bindingMatches && pinMatches && groupName is not null, metadataStatus);
    }

    public async Task<WhatsAppPage> ReadAsync(Guid actorId, Guid eventId, CancellationToken ct = default)
    {
        await operations.AuthorizeAsync(actorId, eventId, ct);
        var participants = await store.ParticipantsAsync(eventId, ct);
        var canManageDevice = await identities.IsAdministratorAsync(actorId, ct);
        // La rubrica comune e' globale, ma il pannello ne mostra solo i nomi dei partecipanti
        // di questo evento: nessun nome di un altro evento entra nella pagina.
        var rubrica = canManageDevice ? RubricaEntries(participants, await identities.ActiveContactsAsync(ct)) : [];
        return new(await store.EventAsync(eventId, ct) ?? throw new LocalAccessException(),
            await store.FindAsync<WhatsAppConnection>(eventId, eventId, ct), participants,
            await store.ListAsync<WhatsAppIdentityAlias>(eventId, ct),
            (await store.ListAsync<WhatsAppLiveMessage>(eventId, ct)).OrderByDescending(x => x.CreatedAtUtc).Take(30).ToArray(),
            canManageDevice, options.Enabled, rubrica);
    }

    public async Task<GatewayHealth> HealthAsync(Guid actorId, Guid eventId, CancellationToken ct = default)
    {
        await RequireAdmin(actorId, eventId, ct);
        var connection = await store.FindAsync<WhatsAppConnection>(eventId, eventId, ct);
        var group = connection?.Enabled == true ? connection.GroupId : null;
        var health = await gateway.HealthAsync(ct);
        // Never expose groups belonging to other events through the event page.
        return health with
        {
            ActiveGroupIds = group is null ? [] : health.ActiveGroupIds?.Where(x => x == group).ToArray() ?? [],
            UnavailableGroupIds = group is null ? [] : health.UnavailableGroupIds?.Where(x => x == group).ToArray() ?? []
        };
    }
    public async Task<GatewayHealth> ConnectAsync(Guid actorId, Guid eventId, bool confirmed, CancellationToken ct = default)
    {
        await RequireAdmin(actorId, eventId, ct); Confirm(confirmed);
        await DeviceGate.WaitAsync(ct);
        try
        {
            await RequireAdmin(actorId, eventId, ct);
            var health = await gateway.ConnectAsync(ct);
            if (health.Status == "connected") await SyncGroupsAsync(ct);
            return health;
        }
        finally { DeviceGate.Release(); }
    }
    public Task DisconnectAsync(Guid actorId, Guid eventId, bool confirmed, CancellationToken ct = default) =>
        DisconnectCoreAsync(actorId, eventId, confirmed, false, ct);

    /// <summary>From a closed event only: refuses when any event still uses the shared device.</summary>
    public Task DisconnectUnusedAsync(Guid actorId, Guid eventId, bool confirmed, CancellationToken ct = default) =>
        DisconnectCoreAsync(actorId, eventId, confirmed, true, ct);

    private async Task DisconnectCoreAsync(Guid actorId, Guid eventId, bool confirmed, bool onlyUnused, CancellationToken ct)
    {
        await RequireAdmin(actorId, eventId, ct); Confirm(confirmed); await DeviceGate.WaitAsync(ct);
        try
        {
            await operations.ChangeEvenIfClosedAsync(actorId, eventId, async token =>
            {
                await RequireAdmin(actorId, eventId, token);
                var active = await identities.ActiveConnectionsAsync(token);
                // Checked under the device gate: another event may have been activated since the page was read.
                if (onlyUnused && (active.Count > 0 || await store.EventAsync(eventId, token) is not { IsClosed: true }))
                    throw new LocalValidationException("Il dispositivo serve ancora ad altri eventi, oppure questo evento non è chiuso.");
                var changed = false;
                foreach (var connection in active)
                {
                    if (!connection.Disable()) continue;
                    operations.Audit(connection.EventId, actorId, connection.EventId, "WhatsApp", "Disconnected");
                    changed = true;
                }
                if (changed) await store.SaveAsync(token);
                return true;
            }, ct);
            await gateway.DisconnectAsync(ct);
        }
        finally { DeviceGate.Release(); }
    }

    public async Task<IReadOnlyList<GatewayGroup>> GroupsAsync(Guid actorId, Guid eventId, CancellationToken ct = default)
    { await RequireAdmin(actorId, eventId, ct); return await gateway.GroupsAsync(ct); }
    public async Task<IReadOnlyList<GatewayMember>> MembersAsync(Guid actorId, Guid eventId, CancellationToken ct = default)
    {
        await RequireAdmin(actorId, eventId, ct);
        var connection = await RequireConnection(eventId, ct);
        var aliases = await store.ListAsync<WhatsAppIdentityAlias>(eventId, ct);
        var associatedHashes = aliases.Where(x => x.IsActive).Select(x => x.SenderHash).ToHashSet();
        return (await gateway.MembersAsync(connection.GroupId!, ct))
            .Select(member => member with
            {
                IsAssociated = member.AlternateIds.Append(member.Id)
                    .Select(alias => options.Fingerprint("sender", alias))
                    .Any(associatedHashes.Contains)
            })
            .OrderBy(member => member.IsAssociated)
            .ToArray();
    }

    public async Task SelectGroupAsync(Guid actorId, Guid eventId, string groupId, int revision, bool confirmed, CancellationToken ct = default)
    {
        await RequireAdmin(actorId, eventId, ct); Confirm(confirmed);
        if (string.IsNullOrWhiteSpace(groupId) || groupId.Length > 200 || !groupId.EndsWith("@g.us", StringComparison.Ordinal))
            throw new LocalValidationException("Seleziona un gruppo valido.");
        await DeviceGate.WaitAsync(ct);
        try
        {
            await RequireAdmin(actorId, eventId, ct);
            if (!(await gateway.GroupsAsync(ct)).Any(x => x.Id == groupId)) throw new LocalValidationException("Gruppo non disponibile per questo dispositivo.");
            var claimedRevision = await operations.ChangeAsync(actorId, eventId, async token =>
            {
                await RequireAdmin(actorId, eventId, token);
                var other = await identities.ConnectionByGroupAsync(groupId, token);
                if (other is not null && other.EventId != eventId) throw new LocalConflictException("Il gruppo è già attivo per un altro evento.");
                var connection = await store.FindAsync<WhatsAppConnection>(eventId, eventId, token);
                var fresh = connection is null; connection ??= new(eventId); LocalOperations.Revision(connection, revision);
                var disabled = connection.Disable();
                if (fresh) store.Add(connection);
                if (fresh || disabled) { operations.Audit(eventId, actorId, eventId, "WhatsApp", "GroupChangeStarted"); await store.SaveAsync(token); }
                return connection.Revision;
            }, ct);
            await operations.ChangeAsync(actorId, eventId, async token =>
            {
                await RequireAdmin(actorId, eventId, token);
                var connection = await store.FindAsync<WhatsAppConnection>(eventId, eventId, token) ?? throw new LocalConflictException("Collegamento modificato.");
                LocalOperations.Revision(connection, claimedRevision);
                if (connection.Enabled) throw new LocalConflictException("Collegamento già attivato.");
                var utc = clock.GetUtcNow().UtcDateTime;
                connection.Activate(groupId, actorId, new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc));
                operations.Audit(eventId, actorId, eventId, "WhatsApp", "GroupActivated"); await store.SaveAsync(token); return true;
            }, ct);
            try { await SyncGroupsAsync(ct); }
            catch
            {
                // The gateway refused the set: keep this event disabled until recovery retries.
                await operations.ChangeEvenIfClosedAsync(actorId, eventId, async token =>
                {
                    var connection = await store.FindAsync<WhatsAppConnection>(eventId, eventId, token);
                    if (connection is null || !connection.Enabled || connection.GroupId != groupId) return false;
                    connection.Disable(); operations.Audit(eventId, actorId, eventId, "WhatsApp", "Disconnected");
                    await store.SaveAsync(token); return true;
                }, CancellationToken.None);
                throw;
            }
            // La rubrica e' un aiuto: un errore del gateway o un conflitto non devono
            // annullare un'attivazione gia' salvata. Il pulsante nel pannello riprova.
            try
            {
                var active = await RequireConnection(eventId, ct);
                await AssociateFromRubricaAsync(actorId, eventId, active.Revision, true, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is LocalValidationException or LocalConflictException
                or WhatsAppGatewayRejectedException or OperationCanceledException) { }
        }
        finally { DeviceGate.Release(); }
    }

    public async Task<bool> DeactivateGroupAsync(Guid actorId, Guid eventId, int revision, bool confirmed, CancellationToken ct = default)
    {
        await RequireAdmin(actorId, eventId, ct); Confirm(confirmed); await DeviceGate.WaitAsync(ct);
        try
        {
            await RequireAdmin(actorId, eventId, ct);
            var changed = await operations.ChangeEvenIfClosedAsync(actorId, eventId, async token =>
            {
                await RequireAdmin(actorId, eventId, token);
                var connection = await store.FindAsync<WhatsAppConnection>(eventId, eventId, token) ?? throw new LocalValidationException("Nessun collegamento WhatsApp per questo evento.");
                LocalOperations.Revision(connection, revision);
                if (!connection.Disable()) return false;
                operations.Audit(eventId, actorId, eventId, "WhatsApp", "GroupDeactivated"); await store.SaveAsync(token); return true;
            }, ct);
            if (changed) await SyncGroupsAsync(ct);
            return changed;
        }
        finally { DeviceGate.Release(); }
    }

    public async Task<bool> UpdateFeaturesAsync(Guid actorId, Guid eventId, WhatsAppFeatureSet features, int featuresRevision, bool confirmed, CancellationToken ct = default)
    {
        await RequireAdmin(actorId, eventId, ct); Confirm(confirmed);
        var connection = await RequireConnection(eventId, ct);
        return await operations.ChangeAsync(actorId, eventId, async token =>
        {
            await RequireAdmin(actorId, eventId, token);
            var current = await RequireConnection(eventId, token);
            if (current.FeaturesRevision != featuresRevision) throw new LocalConflictException("Funzioni modificate nel frattempo. Ricarica la pagina.");
            var changed = current.UpdateFeatures(features);
            if (!changed) return false;
            operations.Audit(eventId, actorId, eventId, "WhatsApp", "FeaturesUpdated"); await store.SaveAsync(token); return true;
        }, ct);
    }

    public async Task<GatewayHealth> SyncGroupsAsync(CancellationToken ct = default)
    {
        options.RequireEnabled();
        var groupIds = new List<string>();
        foreach (var connection in await identities.ActiveConnectionsAsync(ct))
            if (connection.GroupId is { } groupId && await AuthorizedActivatorAsync(connection, ct)) groupIds.Add(groupId);
        return await gateway.SetGroupsAsync(groupIds, ct);
    }

    public async Task MapAsync(Guid actorId, Guid eventId, string memberId, Guid personId, int connectionRevision, bool confirmed, CancellationToken ct = default)
    {
        await RequireAdmin(actorId, eventId, ct); Confirm(confirmed);
        var connection = await RequireConnection(eventId, ct);
        LocalOperations.Revision(connection, connectionRevision);
        var members = await gateway.MembersAsync(connection.GroupId!, ct);
        var member = members.SingleOrDefault(x => x.Id == memberId) ?? throw new LocalValidationException("Membro non presente nel gruppo attivo.");
        var hashes = HashAliases(new[] { member.Id }.Concat(member.AlternateIds).ToArray());
        await operations.ChangeAsync(actorId, eventId, async token =>
        {
            await RequireAdmin(actorId, eventId, token);
            LocalOperations.Revision(await RequireConnection(eventId, token), connectionRevision);
            if (await identities.ParticipantAsync(eventId, personId, token) is null) throw new LocalValidationException("Scegli un partecipante già esistente in questo evento.");
            var aliases = await store.ListAsync<WhatsAppIdentityAlias>(eventId, token); var changed = false;
            foreach (var hash in hashes)
            {
                var existing = aliases.SingleOrDefault(x => x.SenderHash == hash);
                if (existing is not null && existing.PersonId != personId) throw new LocalConflictException("Identità già associata a un'altra persona: associazione ambigua rifiutata.");
                if (existing is null) { store.Add(new WhatsAppIdentityAlias(eventId, hash, personId)); changed = true; }
                else if (!existing.IsActive) changed |= (await store.FindAsync<WhatsAppIdentityAlias>(eventId, existing.Id, token))!.SetActive(true);
            }
            if (changed) { operations.Audit(eventId, actorId, personId, "WhatsApp", "IdentityMapped"); await store.SaveAsync(token); }
            return true;
        }, ct);
    }

    public async Task<WhatsAppIncomingResult> IncomingAsync(WhatsAppIncoming input, CancellationToken ct = default)
    {
        options.RequireEnabled();
        if (input.IsPrivate || input.Text?.Trim().Equals("!proponi", StringComparison.OrdinalIgnoreCase) == true
            || input.Text?.Trim().Equals("!preferenze", StringComparison.OrdinalIgnoreCase) == true)
            return await MealIncomingAsync(input, ct);
        if (string.IsNullOrWhiteSpace(input.GroupId) || input.GroupId.Length > 200 || !input.GroupId.EndsWith("@g.us", StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(input.MessageId) || input.MessageId.Length > 200 || string.IsNullOrWhiteSpace(input.Text) || input.Text.Length > 100)
            return new(false);
        var parts = input.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var command = parts[0].ToLowerInvariant();
        var informational = command is "!aiuto" or "!menu" or "!todo" or "!riepilogo" or "!costo";
        var random = command == "!random" && parts.Length == 1;
        var operational = command is "!porto" or "!prendo" or "!fatto" or "!conferma";
        var attendanceEdit = parts.Length == 2 && command == "!presenza" && parts[1].Equals("modifica", StringComparison.OrdinalIgnoreCase);
        var attendanceAnswer = command == "!annulla" && parts.Length == 1 || AttendanceCandidate(input.Text);
        // A malformed !presenza (missing or invalid argument) gets a fun informational reply.
        var presenceMisuse = false;
        ParticipationStatus status = default;
        if (!informational && !random && !operational && !attendanceAnswer && !attendanceEdit)
        {
            try { status = AttendanceService.Parse(input.Text); }
            catch (AttendanceValidationException) { if (command != "!presenza") return new(false); presenceMisuse = true; }
        }
        string[] hashes;
        try { hashes = HashAliases(input.SenderIds); } catch (LocalValidationException) { return new(false); }
        DateTime timestamp;
        try { timestamp = DateTimeOffset.FromUnixTimeSeconds(input.TimestampUnixSeconds).UtcDateTime; }
        catch (ArgumentOutOfRangeException) { return new(false); }
        // Discovery is not authorization: repeat every check inside the mutating transaction.
        var active = await RequireConnectionByGroup(input.GroupId!, ct);
        if (active?.ActorId is not { } actor) return new(false);
        var eventId = active.EventId;
        var messageHash = options.Fingerprint("message", input.GroupId + ":" + input.MessageId);
        var randomMembers = random ? await RandomMembersAsync(active, hashes, messageHash, timestamp, ct) : null;
        return await operations.ChangeAsync(actor, eventId, async token =>
        {
            await RequireAdmin(actor, eventId, token);
            var connection = await identities.ConnectionByGroupAsync(input.GroupId!, token);
            var now = clock.GetUtcNow().UtcDateTime;
            if (connection is null || connection.EventId != eventId || connection.ActorId != actor || connection.GroupId != input.GroupId
                || !connection.ActivatedAtUtc.HasValue || timestamp < connection.ActivatedAtUtc.Value || timestamp < now.AddSeconds(-120) || timestamp > now.AddSeconds(30)) return new WhatsAppIncomingResult(false);
            var required = random ? WhatsAppFeature.FunReplies : RequiredCommandFeature(command, informational, operational, attendanceAnswer, attendanceEdit, presenceMisuse);
            if (required is { } feature && !connection.Allows(feature)) return new WhatsAppIncomingResult(false);
            var matches = (await store.ListAsync<WhatsAppIdentityAlias>(connection.EventId, token)).Where(x => x.IsActive && hashes.Contains(x.SenderHash)).Select(x => x.PersonId).Distinct().ToArray();
            if (matches.Length != 1) return new WhatsAppIncomingResult(false);
            var participant = await identities.ParticipantAsync(connection.EventId, matches[0], token);
            if (participant is null) return new WhatsAppIncomingResult(false);
            var receipt = await identities.ReceiptAsync(connection.EventId, messageHash, token);
            var commandReceipts = await store.ListAsync<WhatsAppCommandReceipt>(connection.EventId, token);
            var informationReceipt = commandReceipts.SingleOrDefault(x => x.MessageHash == messageHash);
            if (informational || random || operational || attendanceAnswer || attendanceEdit || presenceMisuse)
            {
                if (receipt is not null) throw new LocalConflictException("Identificativo messaggio già utilizzato per una presenza.");
                var commandHash = options.Fingerprint("command", input.Text);
                if (informationReceipt is not null)
                {
                    if (informationReceipt.PersonId != participant.PersonId || informationReceipt.ActorId != actor || informationReceipt.CommandHash != commandHash)
                        throw new LocalConflictException("Identificativo messaggio già elaborato con dati diversi.");
                    return new WhatsAppIncomingResult(true, true);
                }
                if (random)
                {
                    var randomRecord = new WhatsAppCommandReceipt(connection.EventId, messageHash, commandHash, participant.PersonId, actor, now);
                    store.Add(randomRecord); operations.Audit(connection.EventId, actor, randomRecord.Id, "WhatsApp", "InformationReceived");
                    // After the stop announcement the command is handled silently, like the other fun replies.
                    if (await RandomCountAsync(connection.EventId, now, token) is not { } sent) { await store.SaveAsync(token); return new WhatsAppIncomingResult(true); }
                    var stop = sent >= RandomGroupLimit - 1;
                    var (text, mentionId) = stop ? (RandomStop, null) : sent == RandomGroupLimit - 2 ? (RandomWarning, null)
                        : await RandomJokeAsync(connection, participant.PersonId, randomMembers, messageHash, token);
                    if (stop) operations.Audit(connection.EventId, actor, randomRecord.Id, "WhatsApp", RandomStopAction);
                    operations.Audit(connection.EventId, actor, randomRecord.Id, "WhatsApp", RandomJokeAction);
                    await store.SaveAsync(token);
                    return new WhatsAppIncomingResult(true, ReplyText: text, ReplyOperationId: randomRecord.Id, ReplyMentionId: mentionId);
                }
                var funReplies = connection.Allows(WhatsAppFeature.FunReplies);
                var presenceFun = presenceMisuse && funReplies
                    && await FunReplyAllowedAsync(connection.EventId, participant.PersonId, commandReceipts, now, token);
                var outcome = presenceMisuse
                    ? (Reply: !funReplies ? PresenceUsage : presenceFun ? PresenceMisuseReply(messageHash) : null, Success: false)
                    : attendanceEdit
                    ? (Reply: (string?)await StartAttendanceEditAsync(connection, participant, now, token), Success: false)
                    : attendanceAnswer
                    ? (Reply: await AttendanceReplyAsync(connection, participant, input.Text.Trim(), now, timestamp, token), Success: false)
                    : command == "!costo"
                    ? (Reply: await CostReplyAsync(connection, participant, parts, token), Success: false)
                    : operational
                    ? await OperationalReplyAsync(connection, participant, parts, now, token)
                    : (Reply: (string?)await InformationReplyAsync(connection, parts, messageHash, token), Success: false);
                if (attendanceAnswer && outcome.Reply is null) return new WhatsAppIncomingResult(false);
                // Over the limit the existing syntax text is still sent, only without the fun phrase.
                var funSent = presenceMisuse ? presenceFun
                    : informational && connection.Allows(WhatsAppFeature.FunReplies) && MisuseTexts(command) is not null && IsSyntaxReply(outcome.Reply)
                    && await FunReplyAllowedAsync(connection.EventId, participant.PersonId, commandReceipts, now, token);
                if (funSent && !presenceMisuse) outcome.Reply = SyntaxMisuseReply(command, messageHash, outcome.Reply!);
                var informationRecord = new WhatsAppCommandReceipt(connection.EventId, messageHash, commandHash, participant.PersonId, actor, now);
                store.Add(informationRecord); operations.Audit(connection.EventId, actor, informationRecord.Id, "WhatsApp", attendanceAnswer ? "AttendanceAnswerReceived" : operational ? "OperationalReceived" : "InformationReceived");
                if (funSent) operations.Audit(connection.EventId, actor, informationRecord.Id, "WhatsApp", FunReplyAction);
                await store.SaveAsync(token);
                // A fun reply suppressed by the anti-spam limit is handled silently: no text, no reaction, nothing sent.
                if (presenceMisuse && outcome.Reply is null) return new WhatsAppIncomingResult(true);
                return outcome.Success ? new WhatsAppIncomingResult(true, Reaction: "✅")
                    : new WhatsAppIncomingResult(true, ReplyText: outcome.Reply, ReplyOperationId: informationRecord.Id, ReplyPrivately: command == "!costo");
            }
            if (informationReceipt is not null) throw new LocalConflictException("Identificativo messaggio già utilizzato per un comando informativo.");
            if (receipt is not null)
            {
                if (receipt.PersonId != participant.PersonId || receipt.Status != status || receipt.ActorId != actor)
                    throw new LocalConflictException("Identificativo messaggio già elaborato con dati diversi.");
                return new WhatsAppIncomingResult(true, true);
            }
            var previous = participant.Status; participant.ChangeStatus(status, now);
            var record = new WhatsAppIncomingReceipt(connection.EventId, messageHash, participant.PersonId, actor, previous, status, now);
            store.Add(record); operations.Audit(connection.EventId, actor, record.Id, "WhatsApp", "PresenceReceived"); await store.SaveAsync(token);
            if (status == ParticipationStatus.Confirmed)
            {
                var reply = await StartAttendanceAsync(connection, participant, now, token); await store.SaveAsync(token);
                return new WhatsAppIncomingResult(true, ReplyText: reply, ReplyOperationId: record.Id);
            }
            if (status is ParticipationStatus.Undecided or ParticipationStatus.Absent
                && await StartFamilyStatusAsync(connection, participant, status, now, token) is { } familyReply)
            {
                await store.SaveAsync(token);
                return new WhatsAppIncomingResult(true, ReplyText: familyReply, ReplyOperationId: record.Id);
            }
            if (await CloseAttendanceAsync(connection.EventId, participant.PersonId, token)) await store.SaveAsync(token);
            return new WhatsAppIncomingResult(true, false, "✅");
        }, ct);
    }

    public Task<Guid> DraftAsync(Guid actorId, Guid eventId, Guid operationId, string body, CancellationToken ct = default) =>
        operations.ChangeAsync(actorId, eventId, async token =>
        {
            options.RequireEnabled(); var connection = await RequireConnection(eventId, token);
            var candidate = new WhatsAppLiveMessage(eventId, operationId, actorId, connection.GroupId!, connection.Revision, body, clock.GetUtcNow().UtcDateTime);
            var previous = await store.FindAsync<WhatsAppLiveMessage>(eventId, operationId, token);
            if (previous is not null)
            {
                if (previous.ActorId == actorId && previous.Body == candidate.Body && previous.GroupId == candidate.GroupId && previous.ConnectionRevision == candidate.ConnectionRevision) return previous.Id;
                throw new LocalConflictException("Identificativo bozza già utilizzato.");
            }
            store.Add(candidate); operations.Audit(eventId, actorId, operationId, "WhatsApp", "LiveDraftCreated"); await store.SaveAsync(token); return candidate.Id;
        }, ct);

    public async Task<WhatsAppLiveMessageStatus> SendAsync(Guid actorId, Guid eventId, Guid id, int revision, bool confirmed, CancellationToken ct = default)
    {
        options.RequireEnabled(); Confirm(confirmed); await DeviceGate.WaitAsync(ct);
        try { return await SendCoreAsync(actorId, eventId, id, revision, confirmed, ct); }
        finally { DeviceGate.Release(); }
    }

    private async Task<WhatsAppLiveMessageStatus> SendCoreAsync(Guid actorId, Guid eventId, Guid id, int revision, bool confirmed, CancellationToken ct)
    {
        options.RequireEnabled(); Confirm(confirmed);
        var claim = await operations.ChangeAsync(actorId, eventId, async token =>
        {
            var message = await store.FindAsync<WhatsAppLiveMessage>(eventId, id, token) ?? throw new LocalAccessException();
            if (message.Status != WhatsAppLiveMessageStatus.Draft) return (Send: false, Message: message);
            LocalOperations.Revision(message, revision); var connection = await RequireConnection(eventId, token);
            if (message.GroupId != connection.GroupId || message.ConnectionRevision != connection.Revision)
                throw new LocalConflictException("Gruppo o collegamento cambiato dopo l'anteprima. Prepara una nuova bozza.");
            message.ClaimSending(); operations.Audit(eventId, actorId, id, "WhatsApp", "LiveSending"); await store.SaveAsync(token);
            return (Send: true, Message: message);
        }, ct);
        if (!claim.Send) return claim.Message.Status;
        var sent = false;
        try { sent = (await gateway.SendAsync(id, claim.Message.GroupId, claim.Message.Body, ct)).Status == "sent"; }
        catch (Exception) { /* Sending is persisted: never retry an ambiguous external operation. */ }
        // Record the transport outcome even if this HTTP request was canceled. Failure leaves
        // Sending visible and non-retriable; no background dispatcher picks it up.
        try
        {
            return await operations.ChangeEvenIfClosedAsync(actorId, eventId, async token =>
            {
                var message = await store.FindAsync<WhatsAppLiveMessage>(eventId, id, token) ?? throw new LocalAccessException();
                if (message.Status != WhatsAppLiveMessageStatus.Sending) return message.Status;
                message.Complete(sent, clock.GetUtcNow().UtcDateTime);
                operations.Audit(eventId, actorId, id, "WhatsApp", sent ? "LiveSent" : "LiveUncertain"); await store.SaveAsync(token); return message.Status;
            }, CancellationToken.None);
        }
        catch (LocalAccessException) { return WhatsAppLiveMessageStatus.Sending; }
    }

    /// <summary>Serializes an operation with sends and group changes on the single shared device.</summary>
    internal static async Task<T> ExclusiveDeviceAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        await DeviceGate.WaitAsync(ct);
        try { return await action(); }
        finally { DeviceGate.Release(); }
    }

    private async Task RequireAdmin(Guid actorId, Guid eventId, CancellationToken ct)
    { options.RequireEnabled(); await operations.AuthorizeAsync(actorId, eventId, ct); if (!await identities.IsAdministratorAsync(actorId, ct)) throw new LocalAccessException(); }
    private async Task<WhatsAppConnection> RequireConnection(Guid eventId, CancellationToken ct)
    {
        options.RequireEnabled(); var connection = await store.FindAsync<WhatsAppConnection>(eventId, eventId, ct);
        if (connection is null || !connection.Enabled || connection.GroupId is null || connection.ActorId is not { } actor
            || !await store.CanManageAsync(actor, eventId, ct) || !await identities.IsAdministratorAsync(actor, ct))
            throw new LocalValidationException("Nessun gruppo attivo con attivatore autorizzato per questo evento.");
        return connection;
    }
    private async Task<WhatsAppConnection?> RequireConnectionByGroup(string groupId, CancellationToken ct)
    {
        var connection = await identities.ConnectionByGroupAsync(groupId, ct);
        if (connection is null) return null;
        return await AuthorizedActivatorAsync(connection, ct) ? connection : null;
    }
    private async Task<bool> AuthorizedActivatorAsync(WhatsAppConnection connection, CancellationToken ct) =>
        connection.GroupId is not null && connection.ActorId is { } actor
        && await store.CanManageAsync(actor, connection.EventId, ct) && await identities.IsAdministratorAsync(actor, ct);
    private static WhatsAppFeature? RequiredCommandFeature(string command, bool informational, bool operational,
        bool attendanceAnswer, bool attendanceEdit, bool presenceMisuse) =>
        command == "!presenza" || attendanceAnswer || attendanceEdit || presenceMisuse ? WhatsAppFeature.Attendance
        : informational ? WhatsAppFeature.Information
        : operational ? WhatsAppFeature.Operations : null;
    private string[] HashAliases(IReadOnlyList<string> aliases)
    {
        if (aliases is null || aliases.Count is < 1 or > 4 || aliases.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 200
            || !(x.EndsWith("@s.whatsapp.net", StringComparison.Ordinal) || x.EndsWith("@lid", StringComparison.Ordinal))))
            throw new LocalValidationException("Identità WhatsApp non valida.");
        return aliases.Select(x => options.Fingerprint("sender", x)).Distinct().ToArray();
    }
    private static void Confirm(bool confirmed)
    { if (!confirmed) throw new LocalValidationException("Conferma esplicitamente l'operazione WhatsApp."); }
}
