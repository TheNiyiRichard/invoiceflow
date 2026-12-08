using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Invoiceflow.Api.Dtos;

namespace Invoiceflow.Api.Auth;

// What a Viewer receives. Not hidden in the browser (anyone can open dev tools): left out of the JSON on the server.
// Deny by default: for a Viewer, every field of every DTO is left out unless it's marked [ViewerSafe],
// so a field added later stays hidden from viewers until someone decides they should see it.
public static class ViewerMasking
{
    const string DtoNamespace = "Invoiceflow.Api.Dtos";

    public static void Apply(JsonSerializerOptions options, IHttpContextAccessor http) =>
        options.TypeInfoResolver = (options.TypeInfoResolver ?? new DefaultJsonTypeInfoResolver())
            .WithAddedModifier(info => LeaveOutForViewers(info, http));

    static void LeaveOutForViewers(JsonTypeInfo info, IHttpContextAccessor http)
    {
        if (info.Kind != JsonTypeInfoKind.Object || info.Type.Namespace != DtoNamespace) return;
        if (info.Type.IsDefined(typeof(ViewerSafeAttribute), inherit: false)) return; // the whole type is fine for viewers

        foreach (var property in info.Properties)
        {
            if (property.AttributeProvider?.IsDefined(typeof(ViewerSafeAttribute), inherit: true) == true) continue;
            var before = property.ShouldSerialize;
            // Left out entirely, not sent as null or 0: a viewer can't tell a hidden $0 from a hidden $10,000
            property.ShouldSerialize = (obj, value) => !IsViewer(http) && (before?.Invoke(obj, value) ?? true);
        }
    }

    static bool IsViewer(IHttpContextAccessor http) =>
        http.HttpContext?.User is { Identity.IsAuthenticated: true } user && CurrentUser.RoleOf(user) == TeamRoles.Viewer;
}