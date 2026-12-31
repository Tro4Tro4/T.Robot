import { createHmac } from 'node:crypto';
import { GatewayError } from './journal.js';

export const validGroup = id => typeof id === 'string' && /^\d{1,30}(?:-\d{1,30})?@g\.us$/.test(id);
const validOperation = id => typeof id === 'string' && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(id);
export function validateCallback(result) {
  if (!result || typeof result !== 'object' || Array.isArray(result)
    || Object.keys(result).some(key => !['handled', 'duplicate', 'reaction', 'replyText', 'replyOperationId', 'replyPrivately', 'replyMentionId'].includes(key))
    || typeof result.handled !== 'boolean' || typeof result.duplicate !== 'boolean'
    || (result.reaction != null && typeof result.reaction !== 'string')
    || (result.replyPrivately != null && typeof result.replyPrivately !== 'boolean')) throw new Error('callback_invalid');
  const replyText = result.replyText ?? null; const replyOperationId = result.replyOperationId ?? null;
  if ((replyText === null) !== (replyOperationId === null)
    || (replyText !== null && (typeof replyText !== 'string' || !replyText.trim() || replyText.length > 2000
      || !validOperation(replyOperationId) || (result.reaction != null && !result.replyPrivately)))
    || (result.replyPrivately === true && replyText === null)) throw new Error('callback_invalid');
  // A mention only decorates the group reply: it never selects a recipient.
  const replyMentionId = result.replyMentionId ?? null;
  if (replyMentionId !== null && (normalizeSender(replyMentionId) !== replyMentionId || replyText === null
    || result.replyPrivately === true || !replyText.includes('@' + replyMentionId.split('@')[0] + ' '))) throw new Error('callback_invalid');
  return { handled: result.handled, duplicate: result.duplicate,
    reaction: result.reaction === '✅' ? '✅' : null, replyText, replyOperationId,
    replyPrivately: result.replyPrivately === true, replyMentionId };
}
export const normalizeSender = jid => {
  if (typeof jid !== 'string') return null;
  const match = /^(\d{1,30})(?::\d+)?@(s\.whatsapp\.net|lid)$/.exec(jid);
  return match ? match[1] + '@' + match[2] : null;
};

// Baileys keeps group-key distribution metadata next to the decrypted message.
// Disappearing text is also a normal live message. Do not use its broad normalizer:
// that would unwrap edited messages, view-once media and other unsupported content.
export function extractPlainText(content) {
  const metadata = ['senderKeyDistributionMessage', 'messageContextInfo'];
  for (let depth = 0; depth <= 5; depth++) {
    if (!content || typeof content !== 'object' || Array.isArray(content)) return null;
    const keys = Object.keys(content).filter(key => !metadata.includes(key));
    if (keys.length !== 1) return null;
    if (keys[0] === 'ephemeralMessage') {
      if (depth === 5) return null;
      content = content.ephemeralMessage?.message;
      continue;
    }
    if (keys[0] === 'conversation') return typeof content.conversation === 'string' ? content.conversation : null;
    if (keys[0] === 'extendedTextMessage')
      return typeof content.extendedTextMessage?.text === 'string' ? content.extendedTextMessage.text : null;
    return null;
  }
  return null;
}

export class WhatsAppGateway {
  constructor({ transportFactory, journal, token, callback, now = () => Date.now(), timers = globalThis, log = () => {}, random = Math.random }) {
    Object.assign(this, { transportFactory, journal, token, callback, now, timers, log, random });
    this.opened = false; this.logWindow = { until: 0, lines: 0 };
    this.status = 'disconnected'; this.errorCode = null; this.qrDataUrl = null;
    this.activeGroupIds = new Set(); this.unavailableGroupIds = new Set();
    this.routingEpoch = 0; this.activation = 0; this.socket = null;
    this.epoch = 0; this.requested = false; this.retries = 0; this.reconnect = null;
    this.startTail = Promise.resolve(); this.closing = Promise.resolve();
    this.sendTail = Promise.resolve(); this.callbackTail = Promise.resolve(); this.queued = 0;
    this.seen = new Map(); this.rates = new Map();
    // Fixed, aggregate counters only. Never retain IDs, JIDs, text, QR or exception payloads.
    this.diagnostics = { notifyBatches: 0, received: 0, contextRejected: 0, envelopeRejected: 0,
      commandRejected: 0, senderRejected: 0, duplicateOrBusy: 0, rateRejected: 0, queued: 0,
      callbackAttempts: 0, callbackHandled: 0, callbackIgnored: 0, callbackDuplicate: 0,
      callbackRetried: 0, callbackFailed: 0, reactionSent: 0, reactionFailed: 0 };
  }
  health() { return { status: this.status, qrDataUrl: this.qrDataUrl,
    activeGroupIds: [...this.activeGroupIds], unavailableGroupIds: [...this.unavailableGroupIds],
    errorCode: this.errorCode, reconnecting: this.reconnect !== null, diagnostics: { ...this.diagnostics } }; }
  count(name) { this.diagnostics[name] = Math.min(Number.MAX_SAFE_INTEGER, this.diagnostics[name] + 1); }
  // Fixed vocabulary only: no IDs, JIDs, names, text or exception details can reach the log.
  note(event, reason = null, isPrivate = null) {
    const now = this.now();
    if (now >= this.logWindow.until) this.logWindow = { until: now + 60000, lines: 0 };
    if (++this.logWindow.lines > 30) return;
    this.log(event + (reason === null ? '' : ' motivo=' + reason)
      + (isPrivate === null ? '' : ' ambito=' + (isPrivate ? 'privato' : 'gruppo')));
  }
  async connect() {
    if (this.requested && ['connecting', 'qr', 'connected'].includes(this.status)) return this.health();
    this.requested = true; this.retries = 0; this.opened = false;
    if (this.reconnect) this.timers.clearTimeout(this.reconnect);
    this.reconnect = null;
    await this.startSocket();
    return this.health();
  }
  startSocket() {
    const task = this.startTail.then(() => this.openSocket());
    this.startTail = task.catch(() => {});
    return task;
  }
  closeTransport(socket) {
    const close = Promise.resolve().then(() => socket?.close()).catch(() => {});
    this.closing = Promise.all([this.closing, close]).then(() => {});
  }
  async openSocket() {
    if (!this.requested) return;
    const epoch = ++this.epoch;
    this.closeTransport(this.socket); this.socket = null;
    this.status = 'connecting'; this.errorCode = null; this.qrDataUrl = null;
    await this.closing;
    if (!this.requested || epoch !== this.epoch) return;
    this.socketStarted = this.now();
    try {
      const socket = await this.transportFactory({
        update: update => this.connectionUpdate(epoch, update),
        messages: batch => this.incoming(epoch, batch),
        // WhatsApp marks what was sent while offline: it is never executed, but it must be visible.
        deferred: count => { if (epoch === this.epoch) this.note('messaggi_arretrati_scartati', String(Number(count) || 0)); }
      });
      if (!this.requested || epoch !== this.epoch) { await socket.close(); return; }
      this.socket = socket;
    } catch {
      if (epoch === this.epoch && this.requested) this.connectionUpdate(epoch, { connection: 'close' });
    }
  }
  connectionUpdate(epoch, update) {
    if (epoch !== this.epoch || !this.requested) return;
    if (update.qrDataUrl) { this.status = 'qr'; this.qrDataUrl = update.qrDataUrl; }
    if (update.connection === 'open') {
      this.status = 'connected'; this.qrDataUrl = null; this.errorCode = null; this.retries = 0;
      this.opened = true; this.log('connesso');
    }
    if (update.connection === 'close') {
      // Invalidate every pending callback/reaction from the closed socket immediately.
      this.epoch++;
      this.closeTransport(this.socket); this.socket = null; this.qrDataUrl = null; this.status = 'disconnected';
      // Outside the per-minute cap: discarded chat commands must not hide a disconnection.
      this.log('connessione_chiusa motivo=' + (Number.isInteger(update.statusCode) ? update.statusCode : 'sconosciuto'));
      if (update.loggedOut || update.fatalCode === 'auth_state_unavailable') {
        this.requested = false; this.status = 'error';
        this.errorCode = update.loggedOut ? 'session_logged_out' : 'auth_state_unavailable'; return;
      }
      // A connection that already worked keeps retrying slowly; a failed pairing stays bounded.
      if (++this.retries > 5 && !this.opened) {
        this.requested = false; this.status = 'error'; this.errorCode = 'reconnect_exhausted'; return;
      }
      this.reconnect = this.timers.setTimeout(() => {
        this.reconnect = null;
        if (this.requested) void this.startSocket();
      }, this.retries <= 5 ? 1000 * 2 ** (this.retries - 1) : Math.min(60000 * 2 ** (this.retries - 6), 300000));
      this.reconnect.unref?.();
    }
  }
  disconnect() {
    this.requested = false; this.opened = false; this.epoch++;
    if (this.reconnect) this.timers.clearTimeout(this.reconnect);
    this.reconnect = null;
    this.closeTransport(this.socket); this.socket = null;
    this.status = 'disconnected'; this.errorCode = null; this.qrDataUrl = null;
    this.activeGroupIds.clear(); this.unavailableGroupIds.clear();
    this.routingEpoch++; this.activation = this.now();
    return this.health();
  }
  connected() {
    if (!this.socket || this.status !== 'connected') throw new GatewayError('not_connected', 409);
    return this.socket;
  }
  async groups() { return { groups: await this.connected().groups() }; }
  async members(groupId) {
    if (!validGroup(groupId)) throw new GatewayError('invalid_group');
    if (!this.activeGroupIds.has(groupId)) throw new GatewayError('inactive_group', 403);
    const socket = this.connected();
    const epoch = this.epoch; const routingEpoch = this.routingEpoch;
    if (!(await socket.groups()).some(g => g.id === groupId)) throw new GatewayError('group_not_available', 403);
    const members = await socket.members(groupId);
    if (socket !== this.socket || epoch !== this.epoch || routingEpoch !== this.routingEpoch
      || !this.activeGroupIds.has(groupId)) throw new GatewayError('connection_changed', 409);
    return { members };
  }
  async setGroups(groupIds) {
    if (!Array.isArray(groupIds) || groupIds.length > 50 || new Set(groupIds).size !== groupIds.length
      || groupIds.some(id => !validGroup(id))) throw new GatewayError('invalid_groups');
    const socket = this.connected(); const epoch = this.epoch;
    const available = new Set((await socket.groups()).map(group => group.id));
    if (socket !== this.socket || epoch !== this.epoch) throw new GatewayError('connection_changed', 409);
    this.activeGroupIds = new Set(groupIds.filter(id => available.has(id)));
    this.unavailableGroupIds = new Set(groupIds.filter(id => !available.has(id)));
    // Any routing change invalidates callbacks queued for the previous set.
    this.routingEpoch++;
    this.activation = this.now();
    return this.health();
  }
  send(request) {
    const task = this.sendTail.then(() => this.sendOnce(request));
    this.sendTail = task.catch(() => {});
    return task;
  }
  async sendOnce({ operationId, groupId, text }, original = null, maximum = 1000, privateRecipient = null, mentionId = null) {
    const privateSend = privateRecipient !== null;
    if (!validOperation(operationId) || typeof text !== 'string' || !text.trim() || text.length > maximum
      || (!privateSend && !validGroup(groupId))) throw new GatewayError('invalid_send');
    if (privateSend && (!original || normalizeSender(privateRecipient) !== privateRecipient))
      throw new GatewayError('invalid_send');
    const { socket, epoch, routingEpoch } = original ?? { socket: this.socket, epoch: this.epoch, routingEpoch: this.routingEpoch };
    operationId = operationId.toLowerCase();
    const scope = privateSend ? 'private:' + privateRecipient : groupId;
    const digest = this.journal.fingerprint(scope, text);
    const prior = await this.journal.get(operationId, digest);
    if (prior) return prior;
    this.connected();
    if (!privateSend && !this.activeGroupIds.has(groupId)) throw new GatewayError('inactive_group', 403);
    await this.journal.pending(operationId, digest);
    let result = { status: 'uncertain', messageId: null };
    try {
      if (socket === this.socket && epoch === this.epoch && routingEpoch === this.routingEpoch
        && (privateSend || this.activeGroupIds.has(groupId)) && this.status === 'connected') {
        const messageId = privateSend ? await socket.sendPrivate(privateRecipient, text) : await socket.send(groupId, text, mentionId);
        result = { status: 'sent', messageId: typeof messageId === 'string' ? messageId : null };
      }
    } catch { /* An external send failure can be ambiguous. Never retry it automatically. */ }
    try { await this.journal.complete(operationId, digest, result); }
    catch { return { status: 'uncertain', messageId: null }; }
    return result;
  }
  // !random arrives by surprise, 30-180 seconds later, unless it backfires on its own sender. Nothing waits for it: a restart in the
  // meantime drops the joke. After a reconnection it uses the current socket, if the group is still active.
  sendLater(request, mentionId) {
    const timer = this.timers.setTimeout(() => {
      const task = this.sendTail.then(() => this.sendOnce(request, null, 2000, null, mentionId));
      this.sendTail = task.catch(() => {});
    }, 30000 + Math.floor(this.random() * 150001));
    timer.unref?.();
  }
  digest(value) { return createHmac('sha256', this.token).update(value).digest('hex'); }
  trimCaches(now) {
    for (const [key, expiry] of this.seen) if (expiry <= now) this.seen.delete(key);
    for (const [key, entry] of this.rates) if (entry.until <= now) this.rates.delete(key);
    while (this.seen.size >= 2000) this.seen.delete(this.seen.keys().next().value);
    while (this.rates.size >= 1000) this.rates.delete(this.rates.keys().next().value);
  }
  expired(payload) { return this.now() > payload.timestampUnixSeconds * 1000 + 120000; }
  // An idle website on the small VM can need far more than ten seconds to load its memory back
  // from disk. One retry is safe: Application stores a unique receipt per message in the same
  // transaction, so a request that was already saved is answered as duplicate.
  async callApplication(payload, isCurrent) {
    // Waited too long behind a slow request: Application would refuse it without a reason.
    if (this.expired(payload)) throw Object.assign(new Error('callback_unavailable'), { reason: 'messaggio_scaduto' });
    for (let attempt = 1; ; attempt++) {
      try { return validateCallback(await this.callback(payload, attempt === 1 ? 45000 : 30000)); }
      catch (error) {
        const reason = typeof error?.reason === 'string' && /^(?:http_\d{3}|tempo_scaduto|rete)$/.test(error.reason) ? error.reason : 'errore';
        const transient = /^(?:http_5\d{2}|tempo_scaduto|rete)$/.test(reason);
        // Application refuses messages older than two minutes.
        const recent = () => this.now() < payload.timestampUnixSeconds * 1000 + 115000;
        if (attempt === 1 && transient && isCurrent() && recent()) {
          // A refused connection usually means that the website is restarting.
          if (reason !== 'tempo_scaduto') await new Promise(resolve => this.timers.setTimeout(resolve, 10000));
          if (isCurrent() && recent()) {
            this.count('callbackRetried'); this.note('sito_nuovo_tentativo', reason, payload.isPrivate); continue;
          }
        }
        throw Object.assign(new Error('callback_unavailable'), { reason });
      }
    }
  }
  incoming(epoch, batch) {
    if (epoch !== this.epoch || batch?.type !== 'notify') return;
    if (this.status !== 'connected' || this.activeGroupIds.size === 0) {
      this.note('messaggi_scartati', this.status !== 'connected' ? 'non_connesso' : 'nessun_gruppo_attivo'); return;
    }
    this.count('notifyBatches');
    for (const message of batch.messages ?? []) {
      this.count('received');
      const key = message.key;
      const remoteJid = key?.remoteJid;
      const isPrivate = normalizeSender(remoteJid) !== null;
      const groupId = isPrivate ? null : remoteJid;
      const timestamp = Number(message.messageTimestamp);
      const now = this.now();
      if (key?.fromMe || (isPrivate ? false : (!validGroup(groupId) || !this.activeGroupIds.has(groupId)))
        || (!isPrivate && !key?.participant)
        || typeof key.id !== 'string' || !key.id || key.id.length > 200 || !Number.isSafeInteger(timestamp) || timestamp <= 0
        || timestamp * 1000 < Math.max(this.activation, this.socketStarted) - 999
        || timestamp * 1000 < now - 120000 || timestamp * 1000 > now + 30000) {
        this.count('contextRejected');
        if (!key?.fromMe && (isPrivate || this.activeGroupIds.has(groupId)))
          this.note('messaggio_scartato', Number.isSafeInteger(timestamp) && timestamp > 0 ? 'orario_non_valido_o_vecchio' : 'incompleto', isPrivate);
        continue;
      }
      const text = extractPlainText(message.message);
      if (text === null) {
        this.count('envelopeRejected');
        // Media and reactions are normal chat; only a failed decryption can hide a command.
        if (message.messageStubType === 2) this.note('messaggio_scartato', 'non_decifrato', isPrivate);
        continue;
      }
      // Ordinary chat is never logged, not even as an event: only texts written as commands.
      const isCommand = text.trimStart().startsWith('!');
      // Only Application knows whether this sender has an authorized attendance dialog.
      // Trim solely for candidate recognition; preserve the exact text in the callback.
      if (isPrivate ? (!text.trim() || text.length > 300) : (text.length > 100 || (!/^!(?:presenza|aiuto|menu|todo|riepilogo|porto|prendo|fatto|conferma|annulla)(?:\s|$)/i.test(text)
        && !/^!(?:proponi|preferenze|costo|random)$/i.test(text.trim())
        && !/^(?:\d{1,2}[/\.\-]\d{1,2}(?:[/\.\-]\d{4})?|\d{1,3}|s[iì]|no)$/i.test(text.trim())))) {
        this.count('commandRejected'); if (isCommand) this.note('comando_scartato', 'non_riconosciuto', isPrivate); continue;
      }
      const senderIds = [...new Set((isPrivate ? [remoteJid, key.remoteJidAlt] : [key.participant, key.participantAlt]).map(normalizeSender).filter(Boolean))];
      if (!senderIds.length) { this.count('senderRejected'); if (isCommand) this.note('comando_scartato', 'mittente_non_valido', isPrivate); continue; }
      this.trimCaches(now);
      const seenId = this.digest('incoming:' + remoteJid + ':' + key.id);
      if (this.seen.has(seenId) || this.queued >= 50) {
        this.count('duplicateOrBusy'); if (isCommand) this.note('comando_scartato', 'duplicato_o_coda_piena', isPrivate); continue;
      }
      // Each event has its own group budget; private dialogs keep a separate per-sender budget.
      const sender = this.digest((isPrivate ? 'private-sender:' : groupId + ':sender:') + senderIds[0]);
      const rate = this.rates.get(sender) ?? { count: 0, until: now + 60000 };
      if (rate.count >= (isPrivate ? 15 : 6)) {
        this.count('rateRejected'); if (isCommand) this.note('comando_scartato', 'troppi_messaggi', isPrivate); continue;
      }
      rate.count++; this.rates.set(sender, rate); this.seen.set(seenId, now + 600000);
      this.queued++;
      this.count('queued');
      const routingEpoch = this.routingEpoch; const socket = this.socket;
      const payload = { groupId, senderIds, messageId: key.id, text, timestampUnixSeconds: timestamp, isPrivate };
      this.callbackTail = this.callbackTail.then(async () => {
        const isCurrent = () => epoch === this.epoch && routingEpoch === this.routingEpoch && socket === this.socket
          && (isPrivate || this.activeGroupIds.has(groupId));
        if (!isCurrent()) {
          if (isCommand) this.note('comando_scartato', 'connessione_cambiata', isPrivate); return;
        }
        this.count('callbackAttempts');
        let result;
        try { result = await this.callApplication(payload, isCurrent); }
        catch (error) {
          this.count('callbackFailed'); this.note('sito_non_ha_elaborato', error.reason, isPrivate); return;
        }
        // Private text can only go back to the verified author of this message.
        // Application owns persisted dialog authorization and its five-minute expiry.
        if ((isPrivate && !result.replyPrivately && result.replyText !== null)
          || (result.replyMentionId !== null && (isPrivate || !/^!random$/i.test(text.trim())))
          || (result.replyPrivately && !isPrivate && !/^!(?:proponi|preferenze|costo)$/i.test(text.trim()))) {
          this.count('callbackFailed'); this.note('sito_non_ha_elaborato', 'risposta_non_ammessa', isPrivate); return;
        }
        // Also for plain answers such as a date: an expired message must never disappear silently.
        if (!result.handled && this.expired(payload)) this.note('sito_non_ha_elaborato', 'messaggio_scaduto', isPrivate);
        else if (isCommand) this.note(result.duplicate ? 'comando_gia_elaborato' : result.handled ? 'comando_elaborato' : 'comando_ignorato_dal_sito', null, isPrivate);
        this.count(result?.handled ? 'callbackHandled' : 'callbackIgnored');
        if (result?.duplicate) this.count('callbackDuplicate');
        if (result.handled && !result.duplicate && result.replyMentionId !== null && !senderIds.includes(result.replyMentionId)) {
          this.sendLater({ operationId: result.replyOperationId, groupId, text: result.replyText }, result.replyMentionId);
        } else if (result.handled && !result.duplicate && result.replyText !== null) {
          // Preserve the originating socket and pin through both the send queue and
          // every journal await. A new socket or same-group repin cannot adopt it.
          const task = this.sendTail.then(() => this.sendOnce({ operationId: result.replyOperationId,
            groupId, text: result.replyText }, { socket, epoch, routingEpoch }, 2000,
          result.replyPrivately ? senderIds[0] : null, result.replyMentionId));
          this.sendTail = task.catch(() => {});
          await task.catch(() => {});
        }
        if (!isPrivate && result?.handled && !result.duplicate && result.reaction
          && epoch === this.epoch && routingEpoch === this.routingEpoch && this.activeGroupIds.has(groupId)
          && socket === this.socket && this.status === 'connected') {
          try { await socket.react(groupId, key, '✅'); this.count('reactionSent'); }
          catch { this.count('reactionFailed'); }
        }
      }).finally(() => { this.queued--; });
    }
  }
  idle() { return this.callbackTail; }
}
