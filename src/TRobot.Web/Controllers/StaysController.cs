using Microsoft.AspNetCore.Mvc;
using TRobot.Application.Attendance;
using TRobot.Application.Local;
using TRobot.Application.WhatsApp;
using TRobot.Web.Models;

namespace TRobot.Web.Controllers;

[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class StaysController(WhatsAppService service, ParticipationFeeService fees) : LocalControllerBase
{
    [HttpGet]
    public Task<IActionResult> Index(Guid eventId, CancellationToken ct) => ExecuteAsync(async () =>
        View(await service.AttendanceOverviewAsync(ActorId, eventId, ct)));

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> Deadline(AttendanceDeadlineInput input, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (!ModelState.IsValid) return BadRequest();
        await service.SetAttendanceDeadlineAsync(ActorId, input.EventId, input.DeadlineLocal, input.Revision, input.Confirmed, ct);
        return RedirectToAction(nameof(Index), new { input.EventId });
    });

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> StayMode(AttendanceStayModeInput input, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (!ModelState.IsValid) return BadRequest();
        await service.SetAttendanceStayModeAsync(ActorId, input.EventId, input.AskStayDates, input.EventDays, input.Revision, input.Confirmed, ct);
        return RedirectToAction(nameof(Index), new { input.EventId });
    });

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> AddQuestion(AttendanceQuestionInput input, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (!ModelState.IsValid) return BadRequest();
        await service.AddAttendanceQuestionAsync(ActorId, input.EventId, input.Text, input.Options, input.Confirmed, ct);
        return RedirectToAction(nameof(Index), new { input.EventId });
    });

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> QuestionActive(AttendanceQuestionActiveInput input, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (!ModelState.IsValid) return BadRequest();
        await service.SetAttendanceQuestionActiveAsync(ActorId, input.EventId, input.QuestionId, input.Active, input.Revision, input.Confirmed, ct);
        return RedirectToAction(nameof(Index), new { input.EventId });
    });

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> Answer(AttendanceAnswerInput input, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (!ModelState.IsValid) return BadRequest();
        var changed = await service.SaveAttendanceAnswerAsync(ActorId, input.EventId, input.PersonId, input.QuestionId,
            input.OptionId, input.Confirmed, ct);
        TempData["EventNotice"] = changed ? "Risposta registrata dal portale." : "Risposta gia' uguale: nessuna modifica.";
        return RedirectToAction(nameof(Index), new { input.EventId });
    });

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> Stay(AttendanceStayInput input, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (!ModelState.IsValid) return BadRequest("Scegli la persona, la data di arrivo e i giorni.");
        var changed = await service.SaveStayAsync(ActorId, input.EventId, input.PersonId, input.Arrival, input.Days, input.Confirmed, ct);
        TempData["EventNotice"] = changed ? "Soggiorno registrato dal portale." : "Soggiorno gia' uguale: nessuna modifica.";
        return RedirectToAction(nameof(Index), new { input.EventId });
    });

    [HttpGet]
    public Task<IActionResult> Family(Guid eventId, Guid householdId, CancellationToken ct) => ExecuteAsync(async () =>
        View(await service.FamilyAttendanceAsync(ActorId, eventId, householdId, ct)));

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> Family(FamilyAttendanceForm input, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (!ModelState.IsValid) return BadRequest("Controlla i campi e ricarica la pagina.");
        try
        {
            var changed = await service.SaveFamilyAttendanceAsync(ActorId, input.EventId, new(input.HouseholdId, input.PersonIds,
                input.Status ?? throw new LocalValidationException("Scegli la presenza."), input.Arrival, input.Days, input.Snapshot, input.Confirmed), ct);
            TempData["EventNotice"] = changed == 0 ? "Dati già uguali: nessuna modifica." : $"Presenza registrata per {changed} {(changed == 1 ? "persona" : "persone")}.";
            return RedirectToAction(nameof(Index), new { input.EventId });
        }
        catch (LocalValidationException ex) { ViewData["FamilyError"] = ex.Message; }
        catch (LocalConflictException ex) { ViewData["FamilyError"] = ex.Message; }
        // Fresh data and snapshot, but the choices already made: a retry must never fall back to the defaults.
        ModelState.Clear(); ViewData["Submitted"] = input;
        return View(await service.FamilyAttendanceAsync(ActorId, input.EventId, input.HouseholdId, ct));
    });

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> Fees(AttendanceFeesInput input, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (!ModelState.IsValid) return BadRequest("Controlla gli importi in EUR: punto o virgola, massimo due decimali.");
        await fees.SetFeesAsync(ActorId, input.EventId, AccountingInput.Number(input.Adult), AccountingInput.Number(input.Child),
            input.Revision, input.Confirmed, ct);
        TempData["EventNotice"] = "Quote di partecipazione salvate.";
        return RedirectToAction(nameof(Index), new { input.EventId });
    });

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> OptionCost(AttendanceOptionCostInput input, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (!ModelState.IsValid) return BadRequest("Controlla il costo della risposta in EUR: punto o virgola, massimo due decimali.");
        await fees.SetOptionCostAsync(ActorId, input.EventId, input.OptionId, AccountingInput.Number(input.Surcharge), input.Revision, input.Confirmed, ct);
        TempData["EventNotice"] = "Costo della risposta salvato.";
        return RedirectToAction(nameof(Index), new { input.EventId });
    });

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> CompleteFixedStays(AttendanceCompleteFixedStaysInput input, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (!ModelState.IsValid) return BadRequest();
        await service.CompleteFixedStaysAsync(ActorId, input.EventId, input.Confirmed, ct);
        return RedirectToAction(nameof(Index), new { input.EventId });
    });

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> Reminder(AttendanceReminderInput input, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (!ModelState.IsValid) return BadRequest();
        var id = await service.DraftAttendanceReminderAsync(ActorId, input.EventId, input.OperationId, ct);
        return RedirectToAction("Preview", "WhatsApp", new { input.EventId, id });
    });
}
