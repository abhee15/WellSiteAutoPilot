using System.Globalization;
using System.Xml.Linq;

namespace WellSiteAutoPilot.Integration.CygNet.Adapter;

/// <summary>
/// Pure parsing for a CygNet DDS data-group setpoint read: picking the declared element out of a transaction's data
/// XML, and its unit out of the device's template XML. Kept free of the native CygNet API so it is unit-testable
/// without CygNet installed; <see cref="CygNetDataGroupSetpoint"/> has no own file in the CygNet project.
/// </summary>
public static class CygNetDataGroupSetpoint
{
    public const string Source = "cygnet:datagroup";
    public const string TimestampKind = "TransactionTime";

    /// <summary>
    /// The numeric value of <paramref name="elementId"/> in one data-group transaction's XML (CygNet's "dgData" document,
    /// one child element per data-group field). False when the element is absent or not numeric.
    /// </summary>
    public static bool TryReadElementValue(string? transactionDataXml, string elementId, out decimal value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(transactionDataXml)) return false;
        XDocument document;
        try { document = XDocument.Parse(transactionDataXml); }
        catch (System.Xml.XmlException) { return false; }
        var root = document.Root;
        if (root is null) return false;
        var element = root.Elements().FirstOrDefault(candidate => candidate.Name.LocalName == elementId);
        return element is not null &&
            decimal.TryParse(element.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>
    /// The unit a device template (CygNet's <c>ExtractDeviceTemplateToXml</c> result) states for one element of one data
    /// group, or null when the template, the group or the element's unit attribute is not there.
    /// </summary>
    public static string? FindElementUnit(string? deviceTemplateXml, string group, string elementId)
    {
        if (string.IsNullOrWhiteSpace(deviceTemplateXml)) return null;
        XDocument document;
        try { document = XDocument.Parse(deviceTemplateXml); }
        catch (System.Xml.XmlException) { return null; }
        var groupNode = document.Root?.Descendants().FirstOrDefault(candidate => candidate.Name.LocalName == group);
        var unit = groupNode?.Elements().FirstOrDefault(candidate => candidate.Name.LocalName == elementId)?.Attribute("units")?.Value;
        return string.IsNullOrWhiteSpace(unit) ? null : unit;
    }
}
