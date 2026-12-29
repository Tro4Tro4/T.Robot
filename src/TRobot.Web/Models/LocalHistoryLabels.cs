namespace TRobot.Web.Models;

public static class LocalHistoryLabels
{
    public static string Module(string? value) => value switch
    { "Events" => "Evento", "MealVoting" => "Preferenze pasti", "MealPlan" => "Menu dei pasti", "MealProposals" => "Proposte pasti", "Attendance" => "Presenze e soggiorni", "Tasks" => "Attività", "Households" => "Nuclei", "Menu" => "Menu", "Messages" => "Messaggi", "Polls" => "Sondaggi", "Accounting" => "Contabilità", "Games" => "Giochi", "Simulation" => "Simulatore", "WhatsApp" => "WhatsApp sperimentale", _ => "Modulo locale" };
    public static string Action(string? value) => value switch
    {
        "EventClosed" => "Evento chiuso", "EventReopened" => "Evento riaperto", "FarewellDrafted" => "Saluto finale preparato", "GroupDeactivated" => "Gruppo scollegato",
        "CycleStarted" => "Raccolta pasti avviata", "CollectionClosed" => "Raccolta pasti chiusa", "EntryPrepared" => "Piatto preparato per il voto",
        "ProposedFromPortal" => "Proposta inserita dal portale", "PreferencesSavedFromPortal" => "Preferenze inserite dal portale", "StaySavedFromPortal" => "Soggiorno registrato dal portale",
        "DishAdded" => "Piatto aggiunto al menu", "DishUpdated" => "Piatto del menu modificato", "DishRemoved" => "Piatto tolto dal menu",
        "DishAssigned" => "Persone assegnate a un piatto", "DishUnassigned" => "Persona tolta da un piatto",
        "VotingOpened" => "Votazione pasti aperta", "VotingClosed" => "Votazione pasti chiusa", "PreferencesConfirmed" => "Preferenze pasti confermate",
        "Created" => "Creato", "Updated" => "Modificato", "MemberAdded" => "Membro aggiunto", "MemberUpdated" => "Appartenenza modificata", "MemberRemoved" => "Appartenenza rimossa",
        "DraftCreated" => "Bozza creata", "DraftEdited" => "Bozza modificata", "Cancelled" => "Annullato", "Queued" => "Accodato", "PublicationQueued" => "Pubblicazione accodata",
        "ResultQueued" => "Risultato accodato", "SettingsChanged" => "Configurazione modificata", "SummaryQueued" => "Riepilogo accodato", "SentSimulated" => "Invio simulato concluso",
        "VoteSimulated" => "Voto simulato registrato", "Closed" => "Chiuso", "ExpenseDeclared" => "Spesa dichiarata", "ExpenseApproved" => "Spesa approvata", "ExpenseRejected" => "Spesa rifiutata",
        "ExpenseCancelled" => "Spesa annullata", "PaymentDeclared" => "Pagamento dichiarato", "PaymentConfirmed" => "Pagamento confermato manualmente", "PaymentCancelled" => "Pagamento annullato",
        "WeightsConfigured" => "Pesi configurati", "WeightOverridden" => "Peso individuale aggiornato", "Joined" => "Adesione registrata", "Withdrawn" => "Adesione ritirata", "AnswerSimulated" => "Risposta simulata registrata",
        "BringMenu" => "Impegno menu registrato", "ClaimTask" => "Attività presa in carico", "CompleteTask" => "Attività completata",
        "AutomaticEnabled" => "Scheduler automatico locale abilitato", "AutomaticDisabled" => "Scheduler automatico locale disattivato",
        "Disconnected" => "Dispositivo disconnesso", "GroupChangeStarted" => "Cambio gruppo avviato", "GroupActivated" => "Gruppo attivato",
        "IdentityMapped" => "Identità associata", "PresenceReceived" => "Presenza ricevuta nel gruppo", "FamilyPresenceApplied" => "Presenza estesa al nucleo dal mittente", "LiveDraftCreated" => "Bozza reale preparata",
        "LiveSending" => "Invio reale avviato", "LiveSent" => "Invio reale confermato", "LiveUncertain" => "Esito invio reale incerto",
        _ => "Operazione registrata"
    };
}
