using TRobot.Application.Simulation;
using TRobot.Domain;

namespace TRobot.Application.WhatsApp;

public sealed partial class WhatsAppService
{
    private const string MenuSyntax = "ℹ️ Sintassi:\n!menu oppure !menu gg/mm [pagina]\nIndica un giorno valido, per esempio !menu 31/12.";
    private const string MenuEmptyPlain = "🍽️ Il menu non è ancora stato deciso.";
    // The gateway refuses replies over 2000 characters: the rest is left for headings and closing lines.
    private const int MenuBodyLimit = 1500;
    private const int MenuDishLimit = 500;

    /// <summary>Frasi per !menu quando gli organizzatori non hanno ancora deciso niente.</summary>
    public static readonly IReadOnlyList<string> MenuEmptyTexts =
    [
        "🍽️ Il menu? Non esiste ancora. Gli organizzatori ci stanno pensando, e si sente il rumore degli ingranaggi.",
        "🦴 Per ora il menu prevede aria fritta. Senza la frittura.",
        "🤖 Niente menu. Io vado avanti a lubrificante, voi arrangiatevi.",
        "🧑‍🍳 In cucina regna il silenzio. Gli organizzatori non hanno ancora deciso niente, che sorpresa.",
        "🍕 Menu vuoto, come le promesse degli organizzatori. Riprova più tardi.",
        "🥫 Ho cercato il menu dappertutto: ho trovato una scatoletta e tanta indecisione.",
        "⏳ Nessun piatto deciso. Digiunare fortifica, dicono quelli che hanno già mangiato.",
        "🔥 I fornelli sono freddi e il menu è bianco. Io non mangio, quindi rido.",
        "🍝 Il menu è un segreto. Così segreto che non lo conoscono nemmeno gli organizzatori.",
        "🧊 Menu non pervenuto. Se hai fame, il ghiaccio è gratis."
    ];

    private async Task<string> MealMenuReplyAsync(WhatsAppConnection connection, string[] parts, string messageHash, CancellationToken ct)
    {
        var ev = (await store.EventAsync(connection.EventId, ct))!;
        var zone = TimeZoneInfo.FindSystemTimeZoneById(ev.TimeZoneId);
        DateOnly Local(DateTime utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, zone));
        var today = Local(clock.GetUtcNow().UtcDateTime);
        var items = (await store.ListAsync<MealPlanItem>(connection.EventId, ct)).Where(x => !x.IsRemoved).ToArray();
        var planned = items.Select(x => x.Day).Distinct().Order().ToArray();

        DateOnly? requested = null; var page = 1;
        if (parts.Length > 1)
        {
            requested = MenuDay(parts[1], planned, today, Local(ev.StartsAtUtc));
            if (requested is null || parts.Length > 3 || parts.Length == 3 && (!int.TryParse(parts[2], out page) || page < 1)) return MenuSyntax;
        }
        if (items.Length == 0) return connection.Allows(WhatsAppFeature.FunReplies) ? MenuEmptyTexts[FunIndex(messageHash)] : MenuEmptyPlain;
        var upcoming = planned.Where(x => x >= today).ToArray();
        if (requested is { } day && !planned.Contains(day))
            return $"🍽️ *{DayLabel(day)}*\nPer questo giorno non è ancora deciso niente. Porta un panino, umano."
                + (upcoming.Length > 0 ? "\n\n" + OtherDays("Giorni già decisi:", upcoming) : "");
        if (requested is null && upcoming.Length == 0)
            return "🍽️ I giorni del menu sono già passati. Avete mangiato tutto, e io ho solo guardato.";

        var names = (await store.PeopleAsync(connection.EventId, ct)).ToDictionary(x => x.Id, x => x.Name);
        var assignments = (await store.ListAsync<MealPlanAssignment>(connection.EventId, ct)).Where(x => !x.IsRemoved).ToLookup(x => x.ItemId);
        IReadOnlyList<string> Pages(DateOnly date) => DayPages(date, items.Where(x => x.Day == date), assignments, names);
        if (requested is { } only)
        {
            var pages = Pages(only);
            return page > pages.Count ? $"ℹ️ Pagina inesistente. Come la tua mira.\nPer questo giorno ce ne sono {pages.Count}. Riparti da:\n{DayCommand(only)}"
                : pages[page - 1] + (page < pages.Count ? NextPage(only, page + 1) : "");
        }
        var text = "";
        for (var i = 0; i < upcoming.Length; i++)
        {
            var pages = Pages(upcoming[i]);
            // Whole days only: a day that does not fit is asked for on its own.
            if (i > 0 && (pages.Count > 1 || text.Length + pages[0].Length > MenuBodyLimit))
                return text + "\n\n" + OtherDays("➡️ Gli altri giorni, uno alla volta:", upcoming[i..]);
            text += (i > 0 ? "\n\n" : "") + pages[0] + (pages.Count > 1 ? NextPage(upcoming[i], 2) : "");
        }
        return text;
    }

    private static IReadOnlyList<string> DayPages(DateOnly day, IEnumerable<MealPlanItem> source, ILookup<Guid, MealPlanAssignment> assignments,
        IReadOnlyDictionary<Guid, string> names)
    {
        var title = $"🍽️ *{DayLabel(day)}*"; var pages = new List<string>(); var text = title; MealKind? meal = null;
        foreach (var item in source.OrderBy(x => x.Meal).ThenBy(x => x.DishName, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Id))
        {
            var dish = DishLine(item, assignments[item.Id].Select(x => (names.GetValueOrDefault(x.PersonId, "Partecipante"), x.Task)));
            var heading = $"\n\n*{MealTitle(item.Meal)}*";
            if (text.Length + heading.Length + dish.Length > MenuBodyLimit) { pages.Add(text); text = title; meal = null; }
            text += (item.Meal == meal ? "" : heading) + "\n" + dish; meal = item.Meal;
        }
        pages.Add(text); return pages;
    }

    private static string DishLine(MealPlanItem item, IEnumerable<(string Name, string? Task)> assigned)
    {
        var text = "• " + OperationalListText.PublicText(item.DishName);
        var people = assigned.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => OperationalListText.PublicText(x.Name) + (x.Task is { } task ? $" ({OperationalListText.PublicText(task)})" : "")).ToArray();
        for (var i = 0; i < people.Length; i++)
        {
            // Never cut a name in half: say how many are missing.
            if (i > 0 && text.Length + people[i].Length > MenuDishLimit) return text + (people.Length - i == 1 ? " e un'altra persona" : $" e altre {people.Length - i} persone");
            text += (i == 0 ? "\n   👉 " : ", ") + people[i];
        }
        return text;
    }

    private static string DayCommand(DateOnly day) => $"!menu {day.Day:00}/{day.Month:00}";
    private static string NextPage(DateOnly day, int page) => $"\n\n➡️ Non è finita qui:\n{DayCommand(day)} {page}";

    /// <summary>Accepts oggi, domani, gg/mm[/aaaa] or just the day number, matched first against the days on the menu.</summary>
    private static DateOnly? MenuDay(string text, DateOnly[] planned, DateOnly today, DateOnly eventDay)
    {
        if (text.Equals("oggi", StringComparison.OrdinalIgnoreCase)) return today;
        if (text.Equals("domani", StringComparison.OrdinalIgnoreCase)) return today.AddDays(1);
        if (text.Length > 2 || !text.All(char.IsAsciiDigit)) return ParseArrival(text, eventDay);
        var number = int.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        var matches = planned.Where(x => x.Day == number).ToArray();
        if (matches.Length > 0) return matches.Where(x => x >= today).Cast<DateOnly?>().FirstOrDefault() ?? matches[^1];
        return Enumerable.Range(-31, 63).Select(eventDay.AddDays).Where(x => x.Day == number)
            .OrderBy(x => Math.Abs(x.DayNumber - eventDay.DayNumber)).Cast<DateOnly?>().FirstOrDefault();
    }

    private static string OtherDays(string title, IReadOnlyCollection<DateOnly> days) =>
        title + "\n" + string.Join("\n", days.Take(10).Select(DayCommand)) + (days.Count > 10 ? (days.Count == 11 ? "\ne un altro giorno" : $"\ne altri {days.Count - 10} giorni") : "");

    private static string MealTitle(MealKind meal) => meal switch { MealKind.Breakfast => "☕ Colazione", MealKind.Lunch => "🍝 Pranzo", _ => "🌙 Cena" };
    // Written out: the names must not depend on the cultures installed on the server.
    private static readonly string[] WeekDays = ["Domenica", "Lunedì", "Martedì", "Mercoledì", "Giovedì", "Venerdì", "Sabato"];
    private static readonly string[] Months = ["gennaio", "febbraio", "marzo", "aprile", "maggio", "giugno", "luglio", "agosto", "settembre", "ottobre", "novembre", "dicembre"];
    private static string DayLabel(DateOnly day) => $"{WeekDays[(int)day.DayOfWeek]} {day.Day} {Months[day.Month - 1]}";
}
