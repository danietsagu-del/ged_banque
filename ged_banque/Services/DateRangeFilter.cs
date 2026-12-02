namespace ged_banque.Services;

/// <summary>
/// The "Du ... Au ..." date filter shared by the document lists and the audit page. Days are whole days: the range runs from
/// midnight of the first day up to (not including) midnight of the day after the last, so the whole last day is in and a bound on
/// the column itself can use an index.
/// <list type="bullet">
/// <item>"Du" and "Au" given: every day from "Du" to "Au" included (a reversed pair is put in order).</item>
/// <item>"Du" only: that day only.</item>
/// <item>"Au" only: everything up to and including that day.</item>
/// <item>Neither: no filter.</item>
/// </list>
/// </summary>
public static class DateRangeFilter
{
    /// <summary>The bounds to apply: <c>From</c> inclusive and <c>Before</c> exclusive, each null when that side is open.</summary>
    public static (DateTime? From, DateTime? Before) Resolve(DateTime? from, DateTime? to)
    {
        if (from is null && to is null) return (null, null);
        if (from is null) return (null, to!.Value.Date.AddDays(1));

        DateTime first = from.Value.Date;
        DateTime last = (to ?? from).Value.Date;
        if (last < first) (first, last) = (last, first);
        return (first, last.AddDays(1));
    }
}
