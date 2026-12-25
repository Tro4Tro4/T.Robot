using Microsoft.AspNetCore.Mvc;
using TRobot.Application.Events;
using TRobot.Web.Models;

namespace TRobot.Web.Controllers;

public sealed class EventClosureController(EventClosureService closure) : LocalControllerBase
{
    [HttpGet] public Task<IActionResult> Index(Guid eventId, CancellationToken ct) =>
        ExecuteAsync(async () => View(await closure.ReadAsync(ActorId, eventId, ct)));

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> Farewell(EventFarewellInput input, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (!ModelState.IsValid) return BadRequest("Testo del saluto non valido: massimo 1000 caratteri.");
        var id = await closure.DraftFarewellAsync(ActorId, input.EventId, input.OperationId, input.Body.ReplaceLineEndings("\n"), ct);
        return RedirectToAction("Preview", "WhatsApp", new { eventId = input.EventId, id });
    });

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> Close(EventClosureInput input, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (!ModelState.IsValid) return BadRequest("Richiesta non valida. Ricarica la pagina.");
        var result = await closure.CloseAsync(ActorId, input.EventId, input.Revision!.Value, input.Confirmed, ct);
        TempData["ClosureNotice"] = !result.Changed ? "L'evento era già chiuso." : result.GatewayUpdated ? "Evento chiuso."
            : "Evento chiuso. WhatsApp non ha risposto: il sito ignora già i comandi di questo gruppo e il gateway verrà riallineato al prossimo collegamento.";
        return RedirectToAction(nameof(Index), new { input.EventId });
    });

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> Reopen(EventClosureInput input, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (!ModelState.IsValid) return BadRequest("Richiesta non valida. Ricarica la pagina.");
        await closure.ReopenAsync(ActorId, input.EventId, input.Revision!.Value, input.Confirmed, ct);
        TempData["ClosureNotice"] = "Evento aperto. Il gruppo WhatsApp resta scollegato: se serve, riattivalo dalla pagina WhatsApp.";
        return RedirectToAction(nameof(Index), new { input.EventId });
    });

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> Disconnect(EventClosureInput input, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (!ModelState.IsValid) return BadRequest("Richiesta non valida. Ricarica la pagina.");
        await closure.DisconnectDeviceAsync(ActorId, input.EventId, input.Confirmed, ct);
        TempData["ClosureNotice"] = "Dispositivo WhatsApp scollegato.";
        return RedirectToAction(nameof(Index), new { input.EventId });
    });
}
