namespace Rpom.Domain.Configuration;

/// <summary>
///     Functional group for ConfigValue display. Maps 1:1 to accordion sections
///     in the config management UI. Stored as text in PostgreSQL.
/// </summary>
public enum ConfigGroup
{
    RestaurantProfile,
    Reservation,
    Kitchen,
    CustomerDisplay,
    Printing,
    TableLock,
    TicketTable,
    Pagination,
    Transfer,
    EInvoice,
    Scheduling,
    Email,
    AiLockSuggestion
}
