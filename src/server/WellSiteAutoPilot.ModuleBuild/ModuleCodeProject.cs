using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Failures;

namespace WellSiteAutoPilot.ModuleBuild;

/// <summary>A global using a project declares with a <c>Using</c> item.</summary>
internal sealed record ModuleCodeUsing(string Namespace, string? Alias, bool Static);

/// <summary>
/// What the compiler takes from a code draft's project file. The file is read, never evaluated: MSBuild would run whatever
/// targets, tasks and imports the project names, and nobody has reviewed it yet. So only a fixed set of plain properties,
/// the module SDK reference and <c>Using</c> items are understood, and anything else is refused by name, so the author
/// knows what to take out. A property with an MSBuild expression or a condition is refused too, because its value would
/// depend on an evaluation that never happens.
/// </summary>
internal sealed partial record ModuleCodeProject(
    string AssemblyName,
    LanguageVersion LanguageVersion,
    NullableContextOptions Nullable,
    bool ImplicitUsings,
    bool TreatWarningsAsErrors,
    int WarningLevel,
    IReadOnlyList<string> NoWarn,
    IReadOnlyList<ModuleCodeUsing> Usings)
{
    /// <summary>The only project SDK a module project can name.</summary>
    public const string ProjectSdk = "Microsoft.NET.Sdk";

    /// <summary>The C# version a project gets when it names none: the default for the framework the module SDK targets.</summary>
    public const LanguageVersion DefaultLanguageVersion = LanguageVersion.CSharp14;

    private const string MsBuildNamespace = "http://schemas.microsoft.com/developer/msbuild/2003";
    private const string SdkAssembly = "WellSiteAutoPilot.ModuleSdk";

    /// <summary>Properties that describe the package rather than the build. They are accepted and play no part in it.</summary>
    private static readonly HashSet<string> DescriptiveProperties = new(StringComparer.Ordinal)
    {
        "Authors", "Company", "Copyright", "Description", "Product", "Version", "VersionPrefix", "VersionSuffix",
        "AssemblyVersion", "FileVersion", "InformationalVersion", "GenerateDocumentationFile", "Deterministic", "IsPackable"
    };

    /// <summary>
    /// Reads a project file, refusing with <c>MODULE_CODE_PROJECT_UNSUPPORTED</c> anything outside the supported set.
    /// <paramref name="targetFramework"/> is the framework the module SDK targets, which the project must name.
    /// </summary>
    public static ModuleCodeProject Read(string path, string text, string targetFramework)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(text);
        var root = Parse(path, text);
        if (root.Name.LocalName != "Project" || !IsMsBuild(root.Name))
            throw Unsupported(path, "is not an MSBuild project file.");
        foreach (var attribute in root.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration))
        {
            if (attribute.Name.LocalName != "Sdk")
                throw Unsupported(path, $"sets {attribute.Name.LocalName} on <Project>. Only Sdk=\"{ProjectSdk}\" can be set there.");
        }
        if (!string.Equals((string?)root.Attribute("Sdk"), ProjectSdk, StringComparison.Ordinal))
            throw Unsupported(path, $"must use Sdk=\"{ProjectSdk}\".");

        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        var usings = new List<ModuleCodeUsing>();
        var sdkReferences = 0;
        foreach (var group in root.Elements())
        {
            RequireUnconditional(path, group);
            switch (group.Name.LocalName)
            {
                case "PropertyGroup" when IsMsBuild(group.Name):
                    foreach (var property in group.Elements()) ReadProperty(path, property, properties);
                    break;
                case "ItemGroup" when IsMsBuild(group.Name):
                    foreach (var item in group.Elements())
                    {
                        RequireUnconditional(path, item);
                        switch (item.Name.LocalName)
                        {
                            case "Reference":
                                ReadSdkReference(path, item);
                                sdkReferences++;
                                break;
                            case "Using":
                                usings.Add(ReadUsing(path, item));
                                break;
                            default:
                                throw Unsupported(path, $"can't use <{item.Name.LocalName}> items. Only the module SDK reference and " +
                                                        "<Using> items can be listed.");
                        }
                    }
                    break;
                default:
                    throw Unsupported(path, $"can't use <{group.Name.LocalName}>. A module project holds properties and items only.");
            }
        }

        if (sdkReferences > 1) throw Unsupported(path, "references the module SDK more than once.");
        if (!properties.TryGetValue("TargetFramework", out var framework))
            throw Unsupported(path, $"must set <TargetFramework> to {targetFramework}.");
        if (!string.Equals(framework, targetFramework, StringComparison.OrdinalIgnoreCase))
            throw Unsupported(path, $"targets {framework}, but modules run on {targetFramework}.");
        if (properties.TryGetValue("OutputType", out var outputType) &&
            !string.Equals(outputType, "Library", StringComparison.OrdinalIgnoreCase))
            throw Unsupported(path, "must build a library, so <OutputType> can only be Library.");

        var assemblyName = properties.GetValueOrDefault("AssemblyName") ?? Path.GetFileNameWithoutExtension(path.Split('/')[^1]);
        if (!AssemblyNamePattern().IsMatch(assemblyName))
            throw Unsupported(path, "needs an assembly name of letters, digits, dots, dashes and underscores.");
        var languageVersion = DefaultLanguageVersion;
        if (properties.TryGetValue("LangVersion", out var lang) && !LanguageVersionFacts.TryParse(lang, out languageVersion))
            throw Unsupported(path, $"sets <LangVersion> to {lang}, which this C# compiler doesn't know.");

        return new ModuleCodeProject(
            assemblyName,
            languageVersion,
            NullableOf(path, properties.GetValueOrDefault("Nullable")),
            Switch(path, "ImplicitUsings", properties.GetValueOrDefault("ImplicitUsings"), "enable", "disable"),
            Switch(path, "TreatWarningsAsErrors", properties.GetValueOrDefault("TreatWarningsAsErrors"), "true", "false"),
            WarningLevelOf(path, properties.GetValueOrDefault("WarningLevel"), framework),
            NoWarnOf(path, properties.GetValueOrDefault("NoWarn")),
            usings);
    }

    private static XElement Parse(string path, string text)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), settings);
            return XDocument.Load(reader).Root ?? throw Unsupported(path, "is empty.");
        }
        catch (XmlException exception)
        {
            throw Unsupported(path, $"is not well-formed XML (line {exception.LineNumber}).");
        }
    }

    private static void ReadProperty(string path, XElement property, Dictionary<string, string> properties)
    {
        RequireUnconditional(path, property);
        var name = property.Name.LocalName;
        if (property.HasElements) throw Unsupported(path, $"puts elements inside <{name}>. A property holds text only.");
        var value = property.Value.Trim();
        if (value.Contains("$(", StringComparison.Ordinal) || value.Contains("@(", StringComparison.Ordinal) ||
            value.Contains("%(", StringComparison.Ordinal))
            throw Unsupported(path, $"sets <{name}> with an MSBuild expression. Write the value itself.");
        switch (name)
        {
            case "TargetFramework" or "OutputType" or "AssemblyName" or "RootNamespace" or "Nullable" or "ImplicitUsings" or
                "TreatWarningsAsErrors" or "LangVersion" or "WarningLevel" or "NoWarn":
                // A later definition wins in MSBuild, and here too.
                properties[name] = value;
                break;
            case var descriptive when DescriptiveProperties.Contains(descriptive):
                break;
            default:
                throw Unsupported(path, $"sets <{name}>, which a module built in the app can't use. Remove it to import the project.");
        }
    }

    private static void ReadSdkReference(string path, XElement item)
    {
        var include = ((string?)item.Attribute("Include"))?.Split(',')[0].Trim();
        if (!string.Equals(include, SdkAssembly, StringComparison.Ordinal))
            throw Unsupported(path, $"references {include ?? "an assembly"}. The module SDK is the only reference a module can have.");
        foreach (var attribute in item.Attributes().Where(attribute => attribute.Name.LocalName is not ("Include" or "HintPath" or "Private")))
            throw Unsupported(path, $"sets {attribute.Name.LocalName} on the module SDK reference.");
        foreach (var metadata in item.Elements())
        {
            RequireUnconditional(path, metadata);
            if (metadata.Name.LocalName is not ("HintPath" or "Private"))
                throw Unsupported(path, $"sets <{metadata.Name.LocalName}> on the module SDK reference.");
        }
        var hintPath = (string?)item.Attribute("HintPath") ?? item.Elements().FirstOrDefault(element => element.Name.LocalName == "HintPath")?.Value;
        if (hintPath is not null &&
            !string.Equals(hintPath.Trim().Replace('\\', '/').Split('/')[^1], SdkAssembly + ".dll", StringComparison.OrdinalIgnoreCase))
            throw Unsupported(path, $"points the module SDK reference at {hintPath.Trim()}. It should be {RulesCSharpModule.SdkReferencePath}.");
    }

    private static ModuleCodeUsing ReadUsing(string path, XElement item)
    {
        string? Read(string name) =>
            ((string?)item.Attribute(name) ?? item.Elements().FirstOrDefault(element => element.Name.LocalName == name)?.Value)?.Trim();

        foreach (var attribute in item.Attributes().Where(attribute => attribute.Name.LocalName is not ("Include" or "Alias" or "Static")))
            throw Unsupported(path, $"sets {attribute.Name.LocalName} on a <Using> item.");
        foreach (var metadata in item.Elements())
        {
            RequireUnconditional(path, metadata);
            if (metadata.Name.LocalName is not ("Alias" or "Static"))
                throw Unsupported(path, $"sets <{metadata.Name.LocalName}> on a <Using> item.");
        }
        var @namespace = Read("Include");
        if (@namespace is null || !QualifiedNamePattern().IsMatch(@namespace))
            throw Unsupported(path, "has a <Using> item that doesn't name a namespace or type.");
        var alias = Read("Alias");
        if (alias is { Length: 0 }) alias = null;
        if (alias is not null && !IdentifierPattern().IsMatch(alias))
            throw Unsupported(path, $"gives a <Using> item the alias {alias}, which is not a C# name.");
        var isStatic = Switch(path, "Static", Read("Static"), "true", "false");
        if (alias is not null && isStatic) throw Unsupported(path, "has a <Using> item with both an alias and Static.");
        return new ModuleCodeUsing(@namespace, alias, isStatic);
    }

    private static NullableContextOptions NullableOf(string path, string? value) => value?.ToLowerInvariant() switch
    {
        null or "" or "disable" => NullableContextOptions.Disable,
        "enable" => NullableContextOptions.Enable,
        "warnings" => NullableContextOptions.Warnings,
        "annotations" => NullableContextOptions.Annotations,
        _ => throw Unsupported(path, $"sets <Nullable> to {value}. Use enable, disable, warnings or annotations.")
    };

    private static bool Switch(string path, string name, string? value, string on, string off)
    {
        if (string.IsNullOrEmpty(value)) return false;
        if (string.Equals(value, on, StringComparison.OrdinalIgnoreCase) || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(value, off, StringComparison.OrdinalIgnoreCase) || string.Equals(value, "false", StringComparison.OrdinalIgnoreCase))
            return false;
        throw Unsupported(path, $"sets <{name}> to {value}. Use {on} or {off}.");
    }

    /// <summary>The warning level MSBuild gives a project that sets none: the framework's major version.</summary>
    private static int WarningLevelOf(string path, string? value, string framework)
    {
        if (string.IsNullOrEmpty(value))
            return int.Parse(framework.AsSpan(3, framework.IndexOf('.', StringComparison.Ordinal) - 3), provider: null);
        return int.TryParse(value, out var level) && level is >= 0 and <= 9999
            ? level
            : throw Unsupported(path, $"sets <WarningLevel> to {value}. Use a number from 0 to 9999.");
    }

    private static string[] NoWarnOf(string path, string? value)
    {
        if (string.IsNullOrEmpty(value)) return [];
        var codes = value.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(code => code.All(char.IsAsciiDigit) ? "CS" + code.PadLeft(4, '0') : code)
            .ToArray();
        return codes.All(code => DiagnosticIdPattern().IsMatch(code))
            ? codes
            : throw Unsupported(path, "lists something in <NoWarn> that is not a warning code.");
    }

    private static void RequireUnconditional(string path, XElement element)
    {
        if (element.Attribute("Condition") is not null)
            throw Unsupported(path, $"puts a condition on <{element.Name.LocalName}>. Conditions can't be used in a module project.");
    }

    private static bool IsMsBuild(XName name) => name.NamespaceName.Length == 0 || name.NamespaceName == MsBuildNamespace;

    private static WellSiteAutoPilotException Unsupported(string path, string detail) =>
        new("MODULE_CODE_PROJECT_UNSUPPORTED", FailureKind.Validation, path + " " + detail);

    [GeneratedRegex("^[A-Za-z0-9_][A-Za-z0-9_.-]*$")]
    private static partial Regex AssemblyNamePattern();

    [GeneratedRegex(@"^(global::)?[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$")]
    private static partial Regex QualifiedNamePattern();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex IdentifierPattern();

    [GeneratedRegex("^[A-Za-z]+[0-9]+$")]
    private static partial Regex DiagnosticIdPattern();
}
