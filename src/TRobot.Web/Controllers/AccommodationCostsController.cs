using Microsoft.AspNetCore.Mvc;
using TRobot.Application.Lodging;
using TRobot.Web.Models;

namespace TRobot.Web.Controllers;

[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class AccommodationCostsController(AccommodationCostService service) : LocalControllerBase
{
    [HttpGet] public Task<IActionResult> Index(Guid eventId, CancellationToken ct) => ExecuteAsync(async () =>
        View(await service.OverviewAsync(ActorId, eventId, ct)));

    [HttpPost, ValidateAntiForgeryToken] public Task<IActionResult> SaveRate(AccommodationRateForm input, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (!ModelState.IsValid) return BadRequest("Controlla le notti (da 1 a 30) e l'importo in EUR con massimo due decimali.");
        await service.SaveRateAsync(ActorId, input.EventId, input.Nights!.Value, AccountingInput.Number(input.Amount), input.Confirmed, ct);
        return RedirectToAction(nameof(Index), new { eventId = input.EventId });
    });

    [HttpPost, ValidateAntiForgeryToken] public Task<IActionResult> SetChildPercent(AccommodationChildPercentForm input, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (!ModelState.IsValid) return BadRequest("La percentuale dei bambini deve essere un intero da 0 a 100.");
        await service.SetChildPercentAsync(ActorId, input.EventId, input.ChildPercent!.Value, input.Revision, input.Confirmed, ct);
        return RedirectToAction(nameof(Index), new { eventId = input.EventId });
    });

    [HttpPost, ValidateAntiForgeryToken] public Task<IActionResult> SetCharges(AccommodationChargesForm input, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (!ModelState.IsValid) return BadRequest("Controlla gli importi in EUR: punto o virgola, massimo due decimali.");
        await service.SetChargesAsync(ActorId, input.EventId, AccountingInput.Number(input.TouristTax), AccountingInput.Number(input.Energy),
            input.Revision, input.Confirmed, ct);
        return RedirectToAction(nameof(Index), new { eventId = input.EventId });
    });
}
