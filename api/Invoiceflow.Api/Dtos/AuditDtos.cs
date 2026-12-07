namespace Invoiceflow.Api.Dtos;

// One line of the activity log. Action is a fixed code ("invoice.sent"); the browser turns it into words.
public record AuditEntryDto(long Id, string Action, string Actor, string? Target, Guid? TargetId, string? IpAddress, DateTime At);

// Intact = every entry matches its seal and links to the one before it.
// Problem: "link_broken" (an entry before BrokenAtId was removed, or this one was inserted) or "entry_changed".
// Head is the newest seal: a later check that ends on an older seal means entries were removed from the end.
public record AuditVerifyDto(bool Intact, int Checked, long? BrokenAtId, string? Problem, string? Head);