using System.Globalization;
using System.Text.Json.Nodes;

namespace PicklesPlayback.Qa;

/// <summary>A command's options. A typo or a senseless value is a usage error (<see cref="FormatException"/>), never a silent default:
/// a mistyped option could otherwise play ten songs instead of one.</summary>
internal sealed class CliOptions
{
    private static readonly HashSet<string> Flags = ["random", "natural", "dances", "tall", "user-said-ok"];

    /// <summary>Every command and its options; all take --owner and --pid.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Commands = new Dictionary<string, string[]>
    {
        ["status"] = [], ["acquire"] = ["minutes", "wait"], ["renew"] = [], ["release"] = ["user-said-ok"],
        ["deploy"] = ["worktree", "plugin-dir", "user-said-ok"], ["hello"] = [], ["state"] = [], ["sound"] = [], ["log"] = ["since"],
        ["songs"] = ["text", "random", "min-length", "limit"], ["queue-add"] = ["ids"], ["queue-clear"] = [], ["dances"] = [],
        ["queue-dance"] = ["entry", "mod", "group", "option"], ["delay"] = ["seconds"], ["play"] = ["entry"], ["next"] = [], ["prev"] = [],
        ["stop"] = [], ["seek"] = ["seconds"], ["window"] = ["open"], ["set"] = ["name", "value"], ["camera"] = ["to"],
        ["screenshot"] = ["window", "tab", "tall"], ["restore"] = [], ["wait"] = ["for", "timeout"], ["hear"] = ["seconds"],
        ["silence"] = ["switches", "mode", "natural", "camera", "ids", "dances", "delay"],
    };

    private readonly Dictionary<string, string> values = [];

    public CliOptions(string command, IReadOnlyList<string> args)
    {
        if (!Commands.TryGetValue(command, out var known)) throw new FormatException($"no command '{command}'");
        for (int i = 0; i < args.Count; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal)) throw new FormatException("unexpected '" + args[i] + "'");
            string name = args[i][2..];
            if (name is not ("owner" or "pid") && !known.Contains(name))
                throw new FormatException($"{command} has no --{name}" + (known.Length == 0 ? "" : "; it takes " + string.Join(", ", known.Select(k => "--" + k))));
            values[name] = Flags.Contains(name) ? "true" : i + 1 < args.Count ? args[++i] : throw new FormatException($"--{name} needs a value");
        }
    }

    public bool Has(string name) => values.ContainsKey(name);

    public string? Text(string name) => values.GetValueOrDefault(name);

    public string Need(string name) => Text(name) is { Length: > 0 } s ? s : throw new FormatException($"--{name} is missing");

    public double Number(string name, double other, double min, double max)
    {
        if (Text(name) is not { } text) return other;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= min && v <= max) return v;   // NaN fails both
        throw new FormatException(string.Create(CultureInfo.InvariantCulture, $"--{name} must be a number from {min} to {max}"));
    }

    public int Whole(string name, int other, int min, int max) =>
        Number(name, other, min, max) is var v && v == Math.Floor(v) ? (int)v : throw new FormatException($"--{name} must be a whole number");

    public bool Bool(string name) => bool.TryParse(Text(name), out bool b) ? b : throw new FormatException($"--{name} must be true or false");

    public JsonArray Ids() => new((Text("ids") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(i => (JsonNode)i).ToArray());
}
