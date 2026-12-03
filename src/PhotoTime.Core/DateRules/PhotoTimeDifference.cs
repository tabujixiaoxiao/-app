namespace PhotoTime.Core.DateRules;

public enum TimeDifference { NeedsCorrection, WithinOneDay, Unknown }

public static class PhotoTimeDifference
{
    public static TimeDifference Compare(DateTime localTarget, long? modifiedMilliseconds, TimeZoneInfo zone)
    {
        if (modifiedMilliseconds is null) return TimeDifference.Unknown;
        var local = DateTime.SpecifyKind(localTarget,DateTimeKind.Unspecified);
        if(zone.IsInvalidTime(local)||zone.IsAmbiguousTime(local))return TimeDifference.Unknown;
        try
        {
            var target=new DateTimeOffset(local,zone.GetUtcOffset(local));
            var modified=DateTimeOffset.FromUnixTimeMilliseconds(modifiedMilliseconds.Value);
            return (target-modified).Duration()>TimeSpan.FromDays(1)
                ? TimeDifference.NeedsCorrection : TimeDifference.WithinOneDay;
        }
        catch(ArgumentException) { return TimeDifference.Unknown; }
    }
}
