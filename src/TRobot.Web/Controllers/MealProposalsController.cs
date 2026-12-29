using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TRobot.Application.Local;
using TRobot.Application.Menu;
using TRobot.Web.Models;

namespace TRobot.Web.Controllers;

[Authorize]
public sealed class MealProposalsController(MealProposalService service) : LocalControllerBase
{
    [HttpGet]
    public Task<IActionResult> Index(Guid eventId, CancellationToken ct) => ExecuteAsync(async () =>
        View(await service.ReadAsync(ActorId, eventId, ct)));

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> Add(MealProposalForm input, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (!ModelState.IsValid) return BadRequest("Controlla i campi e ricarica la pagina.");
        try
        {
            if (input is not { PersonId: { } person, Day: { } day, Meal: { } meal }) throw new LocalValidationException("Scegli persona, giorno e pasto.");
            await service.AddAsync(ActorId, input.EventId, new(input.Id, person, day, meal, input.DishName, input.OffersToCook), ct);
            TempData["MealProposalDone"] = "Proposta registrata.";
        }
        catch (LocalValidationException ex) { TempData["MealProposalError"] = ex.Message; }
        catch (LocalConflictException ex) { TempData["MealProposalError"] = ex.Message; }
        return RedirectToAction(nameof(Index), new { input.EventId });
    });
}
