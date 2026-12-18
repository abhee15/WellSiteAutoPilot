using System.Globalization;

namespace WellSiteAutoPilot.Integration.Contracts.Providers;

/// <summary>
/// The alarm count a module may read from ForeSite: how many alarm records are active on the well, or how many of one alarm type.
/// The count includes every record the provider returns, suppressed ones too.
/// </summary>
public static class ForeSiteAlarmContract
{
    public const string CountQuantity = "ActiveAlarmCount";
    public const string CountUnit = "count";

    /// <summary>The count of one alarm type (<see cref="CountOfType"/>) as a whole-name pattern; see <see cref="TryParseCount"/>.</summary>
    public const string TypeCountPattern = "ActiveAlarmCount:[1-9][0-9]{0,8}";

    /// <summary>The quantity of the active alarms of one provider alarm type, such as ActiveAlarmCount:12.</summary>
    public static string CountOfType(int typeId) => CountQuantity + ":" + typeId.ToString(CultureInfo.InvariantCulture);

    /// <summary>True for ActiveAlarmCount, or ActiveAlarmCount:{typeId}; typeId is the alarm type's positive provider id when one is named.</summary>
    public static bool TryParseCount(string? quantity, out int? typeId)
    {
        typeId = null;
        if (quantity == CountQuantity) return true;
        if (quantity is null || !quantity.StartsWith(CountQuantity + ":", StringComparison.Ordinal)) return false;
        var text = quantity[(CountQuantity.Length + 1)..];
        if (text.Length is 0 or > 9 || !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0 ||
            text.Length > 1 && text[0] == '0') return false;
        typeId = id;
        return true;
    }
}
