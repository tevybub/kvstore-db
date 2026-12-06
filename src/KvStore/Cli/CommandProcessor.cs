using System.Globalization;

using KvStore.Storage;

namespace KvStore.Cli;

/// <summary>The output lines for one command, and whether the program should exit.</summary>
internal readonly record struct CommandResult(IReadOnlyList<string> Lines, bool Exit = false);

/// <summary>
/// Parses one line of input, runs it against a <see cref="Database"/>, and
/// formats the reply as lines of text.
/// </summary>
/// <remarks>
/// Output conventions:
/// <list type="bullet">
/// <item>Writes that have no other result print <c>OK</c>.</item>
/// <item>A missing value from GET/HGET/LPOP/RPOP prints an empty line.</item>
/// <item>A missing value inside MGET prints <c>(nil)</c>, so each key keeps its own line.</item>
/// <item>Counts and numbers print as plain integers.</item>
/// <item>RANGE, LRANGE and HGETALL print one item per line followed by <c>END</c>.</item>
/// <item>Errors print a single line starting with <c>ERR</c> or <c>WRONGTYPE</c>.</item>
/// </list>
/// </remarks>
internal sealed class CommandProcessor(Database db)
{
    private const string Ok = "OK";
    private const string Nil = "(nil)";
    private const string End = "END";

    private static readonly CommandResult NoOutput = new([]);

    /// <summary>Runs one input line. Errors are returned as output, never thrown.</summary>
    public CommandResult Execute(string line)
    {
        try
        {
            List<string> tokens = Tokenizer.Split(line);
            if (tokens.Count == 0)
            {
                return NoOutput;
            }

            string name = tokens[0].ToUpperInvariant();
            List<string> args = tokens.GetRange(1, tokens.Count - 1);
            return Dispatch(name, args);
        }
        catch (CommandException ex)
        {
            return Lines(ex.Message);
        }
    }

    private static CommandResult Lines(params string[] lines) => new(lines);

    private static CommandResult Integer(long n) => Lines(n.ToString(CultureInfo.InvariantCulture));

    private static CommandResult List(IEnumerable<string> items) => new([.. items, End]);

    /// <summary>Throws unless <paramref name="args"/> has an allowed number of items.</summary>
    private static void Arity(string name, List<string> args, int min, int max = int.MaxValue, bool pairs = false)
    {
        bool ok = args.Count >= min && args.Count <= max && (!pairs || (args.Count - min) % 2 == 0);
        if (!ok)
        {
            throw new CommandException(
                $"ERR wrong number of arguments for '{name.ToLowerInvariant()}' command");
        }
    }

    private static long ParseInt(string text) =>
        long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long n)
            ? n
            : throw new CommandException("ERR value is not an integer or out of range");

    /// <summary>Groups <c>a b c d</c> starting at <paramref name="offset"/> into pairs (a,b), (c,d).</summary>
    private static List<KeyValuePair<string, string>> Pairs(List<string> args, int offset)
    {
        var pairs = new List<KeyValuePair<string, string>>();
        for (int i = offset; i + 1 < args.Count; i += 2)
        {
            pairs.Add(new KeyValuePair<string, string>(args[i], args[i + 1]));
        }

        return pairs;
    }

    /// <summary>An empty RANGE bound (written <c>""</c>) means "unbounded".</summary>
    private static string? Bound(string text) => text.Length == 0 ? null : text;

    private CommandResult Dispatch(string name, List<string> args)
    {
        switch (name)
        {
            case "SET":
                // Allow unquoted values with spaces: everything after the key is the value.
                Arity(name, args, 2);
                db.Set(args[0], string.Join(' ', args.Skip(1)));
                return Lines(Ok);

            case "GET":
                Arity(name, args, 1, 1);
                return Lines(db.Get(args[0]) ?? string.Empty);

            case "DEL":
                Arity(name, args, 1);
                return Integer(db.Delete(args));

            case "EXISTS":
                Arity(name, args, 1);
                return Integer(db.Exists(args));

            case "MSET":
                Arity(name, args, 2, pairs: true);
                db.MultiSet(Pairs(args, 0));
                return Lines(Ok);

            case "MGET":
                Arity(name, args, 1);
                return new([.. db.MultiGet(args).Select(v => v ?? Nil)]);

            case "EXPIRE":
                Arity(name, args, 2, 2);
                return Integer(db.Expire(args[0], ParseInt(args[1])) ? 1 : 0);

            case "TTL":
                Arity(name, args, 1, 1);
                return Integer(db.TimeToLive(args[0]));

            case "RANGE":
                Arity(name, args, 2, 2);
                return List(db.Range(Bound(args[0]), Bound(args[1])));

            case "BEGIN":
                Arity(name, args, 0, 0);
                db.Begin();
                return Lines(Ok);

            case "COMMIT":
                Arity(name, args, 0, 0);
                db.Commit();
                return Lines(Ok);

            case "ABORT" or "ROLLBACK":
                Arity(name, args, 0, 0);
                db.Abort();
                return Lines(Ok);

            case "HSET":
                Arity(name, args, 3, pairs: true);
                return Integer(db.HashSet(args[0], Pairs(args, 1)));

            case "HGET":
                Arity(name, args, 2, 2);
                return Lines(db.HashGet(args[0], args[1]) ?? string.Empty);

            case "HGETALL":
                Arity(name, args, 1, 1);
                return List(db.HashGetAll(args[0]).SelectMany(p => new[] { p.Key, p.Value }));

            case "LPUSH" or "RPUSH":
                Arity(name, args, 2);
                return Integer(db.Push(args[0], args.GetRange(1, args.Count - 1), left: name == "LPUSH"));

            case "LPOP" or "RPOP":
                Arity(name, args, 1, 1);
                return Lines(db.Pop(args[0], left: name == "LPOP") ?? string.Empty);

            case "LRANGE":
                Arity(name, args, 3, 3);
                return List(db.ListRange(args[0], ParseInt(args[1]), ParseInt(args[2])));

            case "INCR" or "DECR":
                Arity(name, args, 1, 1);
                return Integer(db.IncrementBy(args[0], name == "INCR" ? 1 : -1));

            case "FLUSHDB":
                Arity(name, args, 0, 0);
                db.FlushAll();
                return Lines(Ok);

            case "EXIT" or "QUIT":
                return new([], Exit: true);

            default:
                throw new CommandException($"ERR unknown command '{name}'");
        }
    }
}
