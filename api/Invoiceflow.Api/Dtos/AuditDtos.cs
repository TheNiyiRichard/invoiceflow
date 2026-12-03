namespace Invoiceflow.Api.Dtos;

// One line of the activity log. Action is a fixed code ("invoice.sent"); the browser turns it into words.
public record AuditEntryDto(long Id, string Action, string Actor, string? Target, Guid? TargetId, string? IpAddress, DateTime At);