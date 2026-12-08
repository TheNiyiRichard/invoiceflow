using System.ComponentModel.DataAnnotations;

namespace Invoiceflow.Api.Dtos;

// [ViewerSafe] = a Viewer receives it. Unmarked (amounts, notes) = left out for viewers.
public record LineItemDto(
    [property: ViewerSafe] Guid Id, [property: ViewerSafe] int Position, [property: ViewerSafe] string Description,
    [property: ViewerSafe] decimal Quantity, decimal UnitPrice, decimal Amount);

public record InvoiceDto(
    [property: ViewerSafe] Guid Id, [property: ViewerSafe] string Number, [property: ViewerSafe] Guid ClientId,
    [property: ViewerSafe] string ClientName, [property: ViewerSafe] string Status,
    [property: ViewerSafe] DateOnly IssueDate, [property: ViewerSafe] DateOnly DueDate, string? Notes,
    decimal Subtotal, [property: ViewerSafe] decimal TaxRate, decimal Tax, decimal Total,
    [property: ViewerSafe] List<LineItemDto> LineItems, [property: ViewerSafe] DateTime CreatedAt, [property: ViewerSafe] DateTime UpdatedAt,
    [property: ViewerSafe] DateTime? PaidAt, [property: ViewerSafe] DateTime? LastRemindedAt);

public record InvoiceSummaryDto(
    [property: ViewerSafe] Guid Id, [property: ViewerSafe] string Number, [property: ViewerSafe] Guid ClientId,
    [property: ViewerSafe] string ClientName, [property: ViewerSafe] string Status,
    [property: ViewerSafe] DateOnly IssueDate, [property: ViewerSafe] DateOnly DueDate, decimal Total);

// The wrapper is safe; each item is masked by its own type's rules
[ViewerSafe]
public record PagedResult<T>(List<T> Items, int Page, int PageSize, int TotalCount);

// What the API accepts. No OwnerId, Number, Status, rate or totals: the server decides those.
public class InvoiceInput
{
    [Required]
    public Guid? ClientId { get; set; }

    [Required]
    public DateOnly? IssueDate { get; set; }

    [Required]
    public DateOnly? DueDate { get; set; }

    [StringLength(2000)]
    public string? Notes { get; set; }

    [Required, MinLength(1, ErrorMessage = "Add at least one line item."), MaxLength(100)]
    public List<LineItemInput> LineItems { get; set; } = [];
}

public class LineItemInput
{
    [Required, StringLength(500)]
    public string Description { get; set; } = "";

    [Range(0.01, 9_999_999.99)]
    public decimal Quantity { get; set; }

    [Range(0, 1_000_000_000)]
    public decimal UnitPrice { get; set; }
}