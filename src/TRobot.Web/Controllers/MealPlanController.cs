using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TRobot.Application.Local;
using TRobot.Application.Menu;
using TRobot.Domain;
using TRobot.Web.Models;

namespace TRobot.Web.Controllers;

[Authorize]
public sealed class MealPlanController(MealPlanService service) : LocalControllerBase
{
    [HttpGet]
    public Task<IActionResult> Index(Guid eventId, CancellationToken ct) => ExecuteAsync(async () =>
        View(await service.ReadAsync(ActorId, eventId, ct)));

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> Add(MealPlanInput input, CancellationToken ct) => Save(input, "Piatto aggiunto al menu.", () =>
    {
        var (day, meal) = Slot(input);
        return service.AddAsync(ActorId, input.EventId, input.Id, input.ProposalId, day, meal, input.DishName, ct);
    });

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> Update(MealPlanInput input, CancellationToken ct) => Save(input, "Menu aggiornato.", () =>
    {
        var (day, meal) = Slot(input);
        return service.UpdateAsync(ActorId, input.EventId, input.Id, input.Revision, day, meal, input.DishName, ct);
    });

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> Remove(MealPlanInput input, CancellationToken ct) => Save(input, "Piatto tolto dal menu.", () =>
        service.RemoveAsync(ActorId, input.EventId, input.Id, input.Revision, ct));

    private static (DateOnly Day, MealKind Meal) Slot(MealPlanInput input) => input is { Day: { } day, Meal: { } meal }
        ? (day, meal) : throw new LocalValidationException("Scegli giorno e pasto.");

    private Task<IActionResult> Save(MealPlanInput input, string done, Func<Task> action) => ExecuteAsync(async () =>
    {
        if (!ModelState.IsValid) return BadRequest("Controlla i campi e ricarica la pagina.");
        try { await action(); TempData["MealPlanDone"] = done; }
        catch (LocalValidationException ex) { TempData["MealPlanError"] = ex.Message; }
        catch (LocalConflictException ex) { TempData["MealPlanError"] = ex.Message; }
        return RedirectToAction(nameof(Index), new { input.EventId });
    });
}
