namespace SE2.TestFramework.Mods;

public enum ModSeverity { Warning, Error }

/// <summary>Something wrong in a mod. <paramref name="File"/> is relative to the mod folder.</summary>
public sealed record ModProblem(ModSeverity Severity, string Code, string File, int? Line, string Message)
{
    public override string ToString() => $"{File}{(Line is { } line ? $":{line}" : "")}: {(Severity == ModSeverity.Error ? "error" : "warning")} {Code}: {Message}";
}

/// <summary>The codes in docs/cli.md. They never change their meaning.</summary>
public static class ModCodes
{
    public const string NoProject = "MOD001";
    public const string SeveralProjects = "MOD002";
    public const string BadProject = "MOD003";
    public const string NotBuilt = "MOD004";
    public const string NoGame = "MOD005";
    public const string Unreadable = "MOD006";
    public const string BadJson = "MOD010";
    public const string BadLayout = "MOD011";
    public const string NoGuid = "MOD012";
    public const string MetaGuid = "MOD013";
    public const string UnknownType = "MOD020";
    public const string BundleNotListed = "MOD021";
    public const string NewerBundle = "MOD022";
    public const string UnknownProperty = "MOD023";
    public const string WrongValue = "MOD024";
    public const string DuplicateGuid = "MOD030";
    public const string GameGuid = "MOD031";
    public const string UnknownDefinition = "MOD040";
    public const string WrongDefinitionType = "MOD041";
    public const string UnknownAsset = "MOD042";
    public const string BadBase = "MOD043";
    public const string MissingFile = "MOD050";
    public const string Case = "MOD051";
}
