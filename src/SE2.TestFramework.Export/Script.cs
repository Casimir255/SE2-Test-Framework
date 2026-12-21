using System.Globalization;
using System.Text;

namespace SE2.TestFramework.Export;

/// <summary>
/// A variable of the generated test. Code refers to it by <see cref="Token"/>; it gets its name at the end, when it is
/// known which results are used at all.
/// </summary>
internal sealed class Variable(int number, string name)
{
    public string Name { get; } = name;
    /// <summary>Can't be in a literal or a comment: Code lets no control characters in there.</summary>
    public string Token { get; } = $"\u0001{number.ToString(CultureInfo.InvariantCulture)}\u0002";
}

/// <summary>One statement with the asserts on its result, or only comments.</summary>
internal sealed class Statement
{
    /// <summary>Stands for the result in <see cref="Checks"/>.</summary>
    public const string Result = "\u0003";

    /// <summary>Without the slashes.</summary>
    public List<string> Comments { get; } = new();
    /// <summary>What is awaited. Null: only comments.</summary>
    public string? Call { get; init; }
    /// <summary>Started here, and awaited by a later statement.</summary>
    public bool Start { get; init; }
    public Variable? Variable { get; init; }
    /// <summary>Declare the variable even when it is used only once.</summary>
    public bool Named { get; init; }
    public List<string> Checks { get; } = new();
}

/// <summary>The statements of the test, in order.</summary>
internal sealed class Script
{
    public const string TodoMark = "TODO: ";

    private readonly List<Statement> _statements = new();
    private int _variables;

    /// <summary>Comments for the next statement.</summary>
    public List<string> Pending { get; } = new();

    public Variable NewVariable(string name) => new(_variables++, name);

    public void Add(Statement s)
    {
        s.Comments.InsertRange(0, Pending);
        Pending.Clear();
        _statements.Add(s);
    }

    public void Comment(string text)
    {
        var s = new Statement();
        s.Comments.Add(text);
        Add(s);
    }

    /// <summary>Once, at the end.</summary>
    public (string Body, int Todos) Render(string indent)
    {
        if (Pending.Count > 0)
            Add(new Statement());
        var used = new HashSet<string>(_statements.SelectMany(s => s.Checks.Append(s.Call ?? "")).SelectMany(Tokens));
        var names = new Dictionary<string, string>();
        var taken = new HashSet<string> { "game", "output" };
        var lines = new List<string>();
        int todos = 0;
        foreach (Statement s in _statements)
        {
            lines.AddRange(s.Comments.Select(c => $"// {c}"));
            todos += s.Comments.Count(c => c.StartsWith(TodoMark, StringComparison.Ordinal));
            if (s.Call == null)
                continue;
            string bare = $"await {s.Call}", value = $"({bare})";
            int uses = s.Checks.Sum(c => c.Count(x => x == Statement.Result[0]));
            if (s.Variable is { } v && (s.Start || s.Named || uses > 1 || used.Contains(v.Token)))
            {
                string name = v.Name;
                for (int n = 2; !taken.Add(name); n++)
                    name = v.Name + n.ToString(CultureInfo.InvariantCulture);
                names[v.Token] = bare = value = name;
                lines.Add($"var {name} = {(s.Start ? "" : "await ")}{s.Call};");
            }
            else if (uses == 0)
            {
                lines.Add($"await {s.Call};");
            }
            // As an argument it needs no parentheses.
            lines.AddRange(s.Checks.Select(c => c.Replace($"({Statement.Result},", $"({bare},").Replace(Statement.Result, value)));
        }
        if (_statements.TrueForAll(s => s.Call == null))
            lines.Add("await Task.CompletedTask;");

        var b = new StringBuilder();
        foreach (string line in lines)
        {
            string named = line;
            foreach (string token in Tokens(line).Distinct())
                named = named.Replace(token, names[token]);
            b.Append(indent).Append(named).Append('\n');
        }
        return (b.ToString(), todos);
    }

    private static IEnumerable<string> Tokens(string code)
    {
        for (int start = code.IndexOf('\u0001'); start >= 0; start = code.IndexOf('\u0001', start + 1))
            yield return code[start..(code.IndexOf('\u0002', start) + 1)];
    }
}
