namespace Invoiceflow.Api.Dtos;

// What the owner gets back: the link to send, and when it stops working (Owner and Accountant only)
public record PaymentLinkDto(string Url, DateTimeOffset ExpiresAt);

// What anyone holding the link sees: enough to pay, nothing more. No ids, emails or addresses.
// Safe for a viewer too: anyone with the link sees it.
[ViewerSafe]
public record PaymentPageDto(
    string Number, string From, string Status, DateOnly IssueDate, DateOnly DueDate,
    List<PaymentLineDto> Lines, decimal Subtotal, decimal TaxRate, decimal Tax, decimal Total);

[ViewerSafe]
public record PaymentLineDto(int Position, string Description, decimal Quantity, decimal UnitPrice, decimal Amount);

// What the payment page needs to show Stripe's card form. The client secret lets this browser confirm
// this one payment only: it can't change the amount or see any other payment.
[ViewerSafe]
public record CardPaymentDto(string ClientSecret, string PublishableKey);

// One payment on the Payments page. StripeReference is null for invoices marked paid by hand.
public record PaymentDto([property: ViewerSafe] Guid InvoiceId, [property: ViewerSafe] string Number,
    [property: ViewerSafe] string ClientName, decimal Amount, [property: ViewerSafe] DateTime PaidAt, string? StripeReference);

// A page of payments, newest first, plus what came in during the user's current month ("yyyy-MM")
public record PaymentsDto([property: ViewerSafe] List<PaymentDto> Items, [property: ViewerSafe] int Page,
    [property: ViewerSafe] int PageSize, [property: ViewerSafe] int TotalCount,
    decimal CollectedThisMonth, [property: ViewerSafe] int CountThisMonth, [property: ViewerSafe] string Month);