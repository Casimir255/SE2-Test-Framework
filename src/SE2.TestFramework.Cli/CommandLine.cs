using System.CommandLine;
using System.CommandLine.Invocation;
using System.Globalization;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Cli;

/// <summary>Parsing with System.CommandLine: the options every command has, and helpers to declare and read the others.</summary>
internal static class CommandLine
{
    public static readonly Option<bool> Json = new("--json") { Description = "Print raw JSON instead of a table", Recursive = true };
    public static readonly Option<string> Endpoint = Text("--endpoint", "file", @"Agent endpoint file (default %LOCALAPPDATA%\se2-test-framework\agent.json)", recursive: true);
    public static readonly Option<double?> Timeout = Number("--timeout", "seconds", "Request timeout (default 30)", recursive: true);

    private static readonly ParserConfiguration Configuration = new() { EnablePosixBundling = false, ResponseFileTokenReplacer = null };

    /// <summary>Parses a command line. Usage errors are FormatExceptions.</summary>
    public static ParseResult Parse(params string[] argv)
    {
        RootCommand root = Program.Commands();
        ParseResult result = root.Parse(Arrange(root, argv), Configuration);
        return result.Action is ParseErrorAction
            ? throw new FormatException(string.Join(Environment.NewLine, result.Errors.Select(e => e.Message).Distinct()))
            : result;
    }

    /// <summary>
    /// Puts the arguments in an order System.CommandLine reads the way se2test promises: the command, then
    /// --option=value, then "--" and the other words. So options work anywhere on the line and in any case, an
    /// option's value may start with a dash, a vector may be three arguments (PowerShell splits an unquoted 1,2,3),
    /// negative numbers are not options, and a word of a name is never taken for a subcommand.
    /// </summary>
    private static List<string> Arrange(RootCommand root, string[] argv)
    {
        var known = AllOptions(root).ToLookup(o => o.Name, StringComparer.OrdinalIgnoreCase);
        var options = new List<(string Name, string? Value)>();
        var words = new List<string>();
        for (int i = 0; i < argv.Length; i++)
        {
            string a = argv[i];
            if (a == "--")
            {
                words.AddRange(argv.Skip(i + 1));
                break;
            }
            if (!LooksLikeOption(a))
            {
                words.Add(a);
                continue;
            }

            int split = a.IndexOfAny(['=', ':']);
            string name = "--" + (split < 0 ? a : a[..split]).TrimStart('-');
            string? value = split < 0 ? null : a[(split + 1)..];
            if (name.ToLowerInvariant() is "--help" or "--h" or "--?")
                name = "--help";
            Option? option = known[name].FirstOrDefault();
            if (value == null && option is { Arity.MinimumNumberOfValues: > 0 } && i + 1 < argv.Length)
            {
                bool vector = option.ValueType == typeof(Vec3) || option.ValueType == typeof(int[]);
                int take = vector && i + 3 < argv.Length && argv.Skip(i + 1).Take(3).All(IsNumber) ? 3 : 1;
                value = string.Join(',', argv.Skip(i + 1).Take(take));
                i += take;
            }
            options.Add((option?.Name ?? a, value));
        }

        Command command = root;
        var line = new List<string>();
        while (words.Count > 0 && command.Subcommands.FirstOrDefault(c => c.Name.Equals(words[0], StringComparison.OrdinalIgnoreCase)) is { } sub)
        {
            foreach (Argument argument in command.Arguments)
                argument.Hidden = true; // else the help of "block set" shows the arguments of "block" too
            command = sub;
            line.Add(sub.Name);
            words.RemoveAt(0);
        }
        if (options.Any(o => o.Name == "--help"))
            return [.. line, "--help"];
        if (words.Count > 0 && command.Subcommands.Count > 0 && command.Arguments.Count == 0)
            throw new FormatException($"Unknown {(command == root ? "" : command.Name + " ")}command '{words[0]}'"
                + (command == root ? "." : $" ({string.Join(", ", command.Subcommands.Select(c => c.Name))})."));

        var allowed = command.Options.Concat(root.Options.Where(o => o.Recursive)).ToList();
        for (int i = 0; i < options.Count; i++)
        {
            var (name, value) = options[i];
            Option option = allowed.FirstOrDefault(o => o.Name == name)
                ?? throw new FormatException($"Unknown option '{name}'{(line.Count > 0 ? $" for '{string.Join(' ', line)}'" : "")}.");
            // The last value wins, unless the option may be repeated.
            if (option.Arity.MaximumNumberOfValues == 1 && options.Skip(i + 1).Any(o => o.Name == name))
                continue;
            // "--name=" would be no value at all.
            line.AddRange(value switch { null => [name], "" => [name, ""], _ => [$"{name}={value}"] });
        }
        if (words.Count > 0)
            line.AddRange(["--", .. words]);
        return line;
    }

    private static IEnumerable<Option> AllOptions(Command command) => command.Options.Concat(command.Subcommands.SelectMany(AllOptions));

    private static bool LooksLikeOption(string s) => s.StartsWith("--") || (s.Length > 1 && s[0] == '-' && !char.IsDigit(s[1]) && s[1] != '.');

    // No thousands separators, so "1,2,3" is a vector and not a number.
    private static bool IsNumber(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    // ---- declaring ----

    public static Command Command(string name, string description, Func<ParseResult, Task<int>> run, params Symbol[] parts)
    {
        var command = new Command(name, description);
        command.SetAction((args, _) => run(args));
        foreach (Symbol part in parts)
        {
            if (part is Option option) command.Options.Add(option);
            else if (part is Argument argument) command.Arguments.Add(argument);
            else command.Subcommands.Add((Command)part);
        }
        return command;
    }

    /// <summary>The words that are not options. The commands check them, to say what is missing and to join unquoted names.</summary>
    public static Argument<string[]> WordsArgument(string name, string description) => new(name) { Description = description, Arity = ArgumentArity.ZeroOrMore };

    public static Option<bool> Flag(string name, string description) => new(name) { Description = description };

    public static Option<string> Text(string name, string value, string description, bool recursive = false) =>
        new(name) { HelpName = value, Description = description, Recursive = recursive, Arity = ArgumentArity.ExactlyOne };

    /// <summary>An option that may be given more than once.</summary>
    public static Option<string[]> Texts(string name, string value, string description) =>
        new(name) { HelpName = value, Description = description, Arity = ArgumentArity.OneOrMore };

    public static Option<double?> Number(string name, string value, string description, bool recursive = false) =>
        Parsed<double?>(name, value, description, recursive, s =>
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : throw new FormatException($"'{s}' is not a number."));

    public static Option<Vec3?> Vector(string name, string description) => Parsed<Vec3?>(name, "x,y,z", description, false, Vec3.Parse);

    public static Option<int[]?> Cell(string name, string description) => Parsed<int[]?>(name, "x,y,z", description, false, BlockRef.ParseCell);

    // Own parsers, because the built-in ones follow the computer's culture.
    private static Option<T> Parsed<T>(string name, string value, string description, bool recursive, Func<string, T> parse) => new(name)
    {
        HelpName = value,
        Description = description,
        Recursive = recursive,
        Arity = ArgumentArity.ExactlyOne,
        CustomParser = result =>
        {
            try
            {
                return parse(result.Tokens[0].Value);
            }
            catch (FormatException ex)
            {
                result.AddError($"{name}: {ex.Message}");
                return default;
            }
        },
    };

    // ---- reading ----

    /// <summary>The words after the command, in order.</summary>
    public static List<string> Words(this ParseResult args) =>
        args.CommandResult.Command.Arguments.SelectMany(a => args.GetResult(a)?.Tokens ?? []).Select(t => t.Value).ToList();

    /// <summary>Null when the option is not given (GetValue makes that an empty array).</summary>
    public static int[]? CellValue(this ParseResult args, Option<int[]?> option) => args.GetResult(option) == null ? null : args.GetValue(option);

    /// <summary>Re-joins the words, so an unquoted name with spaces still works.</summary>
    public static string Selector(IEnumerable<string> words, string missing)
    {
        string text = string.Join(' ', words);
        return text.Length > 0 ? EntitySelector.Parse(text).ToString() : throw new FormatException(missing);
    }

    public static int? Whole(this ParseResult args, Option<double?> option, int min) => args.GetValue(option) is not { } n ? null
        : n >= min && n <= int.MaxValue && n == Math.Floor(n) ? (int)n
        : throw new FormatException($"{option.Name} must be a whole number, at least {min}.");
}
