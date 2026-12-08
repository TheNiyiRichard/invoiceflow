namespace Invoiceflow.Api.Dtos;

// Stands in for a DTO someone adds next month: one field marked safe for viewers, one forgotten (ViewerMaskingTests)
public record FutureDto([property: ViewerSafe] string Label, decimal Secret);