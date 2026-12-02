namespace Invoiceflow.Api.Models;

// The user's own calendar. The browser sends its time zone; only zones this server knows are accepted.
public static class UserTime
{
    public static TimeZoneInfo? FindZone(string? id) =>
        id is null ? TimeZoneInfo.Utc
        : id.Length <= 64 && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone
        : null;

    // Midnight in the user's zone, as UTC. A few zones skip the hour after midnight when clocks change, so use 1am there.
    public static DateTime ToUtc(DateTime local, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeToUtc(zone.IsInvalidTime(local) ? local.AddHours(1) : local, zone);

    public static DateOnly LocalDate(DateTime utc, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone));
}