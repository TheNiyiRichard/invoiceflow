namespace Invoiceflow.Api.Dtos;

// Marks what a Viewer may receive: a whole type, or one field ([property: ViewerSafe] on a record).
// Everything else in Dtos is left out of their JSON (Auth/ViewerMasking.cs).
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property)]
public sealed class ViewerSafeAttribute : Attribute { }