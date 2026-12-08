namespace Invoiceflow.Api.Dtos;

// Viewers get the counts, never the money
public record DashboardStatsDto(
    decimal Outstanding, [property: ViewerSafe] int OutstandingCount, decimal Overdue,
    decimal PaidThisMonth,
    decimal Drafts, [property: ViewerSafe] int DraftCount,
    [property: ViewerSafe] int? AverageDaysToPay); // null until something has been paid in the last 90 days

// One bar on the chart. Month is "yyyy-MM" in the user's time zone; the browser formats it.
public record CashFlowMonthDto([property: ViewerSafe] string Month, decimal Paid, decimal Outstanding);