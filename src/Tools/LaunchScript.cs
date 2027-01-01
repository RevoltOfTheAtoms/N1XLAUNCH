using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace N1XLaunch;

/// <summary>Finds and changes the network address and port in the text of a launch script.</summary>
public static class LaunchScript
{
    const RegexOptions I = RegexOptions.IgnoreCase;
    /// <summary>
    /// For searching text that anyone can have written. The launcher reads it before it opens, and with this, no text can
    /// make a search take forever.
    /// </summary>
    public const RegexOptions Safe = I | RegexOptions.NonBacktracking;

    // Between an option and its value: a comma, an equals sign or spaces, also over a line that continues with ^ or `.
    const string Gap = @"(?:[\s\^`]*[,=][\s\^`]*|[\s\^`]+)";
    const string Address = @"(?:localhost\b|\d{1,3}(?:\.\d{1,3}){3}\b|\[[0-9a-f:.]+\]|[0-9a-f]{0,4}(?::[0-9a-f]{0,4}){2,7}(?:\.\d{1,3}){0,3})";
    /// <summary>An option with an address written out. That means the same in every program.</summary>
    static readonly Regex HostArg = new($@"--(?:host|listen)['""]?{Gap}['""]?({Address}(?:,[\w.:]+)*)", Safe);
    /// <summary>The same options with any value or none: name, quote, separator, value. Only for programs known to use them this way.</summary>
    static readonly Regex AnyHostArg = new(@"(--(?:host|listen))(?![\w-])(['""]?)(?:(\s*[,=]\s*|(?:[ \t]|[\^`]\r?\n)+|(?<=['""])\s+(?=['""]))(?!%\*|[$@]args\b)" +
        @"(""(?!-)[^""\r\n]*""|'(?!-)[^'\r\n]*'|[^\s'""\-,=;&|<>()^`#](?:[^\s'"";&|<>()^`]*[^\s'"";&|<>()^`,])?)|=(?=\s|$))?", I);
    static readonly Regex PortArg = new($@"(?:\$Port\s*=\s*|--port['""]?{Gap}['""]?)(\d{{2,5}})\b", Safe);
    static readonly Regex VllmConfig = new(@"\bserve\b.*--config(?:\s+|=)(""[^""\r\n]+""|[^\s""']+)", Safe);
    static readonly Regex MainPy = new(@"\bmain\.py\b", Safe);
    // The first is a command. The second also matches lines such as "if exist ComfyUI\main.py", so it is only the fallback.
    static readonly Regex[] ComfyCommands = [new(@"\b(?:python[\w.]*|py|uv)\b.*\bmain\.py\b['""]?", Safe), new(@"ComfyUI\\main\.py\b['""]?", Safe)];

    /// <summary>PowerShell reads a script differently from cmd, and Windows needs help to run one.</summary>
    public static bool IsPowerShell(string file) => file.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase);

    // ---- What a script does ----

    static readonly string[] PortPatterns =
    [
        @"\$Port\s*=\s*(\d{2,5})(?!\d)",
        @"--port['"" ,=]+(\d{2,5})(?!\d)",
        @"https?://(?:127\.0\.0\.1|localhost|0\.0\.0\.0):(\d{2,5})(?!\d)",
    ];

    /// <summary>The port in a script or README, by the pattern that says it most clearly.</summary>
    public static int? FindPort(string text)
    {
        foreach (var p in PortPatterns)
            if (Tool.ParsePort(Regex.Match(text, p, I).Groups[1].Value) is { } port) return port;
        return null;
    }

    /// <summary>
    /// The script with comments and messages blanked out, because an option that is only mentioned there does nothing.
    /// Everything else keeps its place, so that what is found here can be changed in the script itself.
    /// </summary>
    public static string Code(string text, bool ps)
    {
        var code = text.ToCharArray();
        void Blank(int from, int to) { for (; from < to && from < code.Length; from++) if (code[from] is not ('\r' or '\n')) code[from] = ' '; }
        int Find(string mark, int from) => from < text.Length && text.IndexOf(mark, from, StringComparison.Ordinal) is >= 0 and var at ? at : text.Length;

        // A text can have code in it, "$(Get-Item "a # b")", with texts of its own. Each level keeps its count of open brackets.
        var outer = new Stack<int>();
        bool inText = false;
        for (int i = 0, brackets = 0; ps && i < text.Length; i++)
        {
            char c = text[i], before = i > 0 ? text[i - 1] : '\n';
            if (c == '`') i++;
            else if (inText)
            {
                if (c == '"') inText = false;
                else if (c == '$' && i + 1 < text.Length && text[i + 1] == '$') i++; // $$ is a variable, so a bracket after it is text
                else if (c == '$' && i + 1 < text.Length && text[i + 1] == '(')
                {
                    // Code starts here. The text goes on after the bracket that ends it.
                    outer.Push(brackets);
                    brackets = 0;
                    inText = false;
                    i++;
                }
            }
            else if (c is '\'' or '"' && before == '@') i = Find($"\n{c}@", i) + 2;
            else if (c == '\'') i = Find("'", i + 1);
            else if (c == '"') inText = true;
            else if (c == '(') brackets++;
            else if (c == ')' && brackets > 0) brackets--;
            else if (c == ')' && outer.Count > 0) { brackets = outer.Pop(); inText = true; }
            else if (c == '#' && before == '<') { int end = Find("#>", i) + 2; Blank(i - 1, end); i = end - 1; }
            else if (c == '#' && (char.IsWhiteSpace(before) || ";(){}|&,".Contains(before))) { int end = Find("\n", i); Blank(i, end); i = end; }
        }
        for (int from = 0, to; from < text.Length; from = to + 1)
        {
            to = Find("\n", from);
            var line = new string(code, from, to - from);
            if (ps ? Regex.IsMatch(line, @"^\s*(?:Write-(?:Host|Output|Warning|Information|Verbose)|echo)\b[^|>;&]*$", I)
                : Regex.IsMatch(line, @"^\s*(?:#|::|@?rem\b|@?(?:echo|title)\b[^|>&]*$)", I)) Blank(from, to);
            else if (!ps && Regex.Match(line, @"&\s*(?:rem\b|::)", I) is { Success: true } m) Blank(from + m.Index, to);
        }
        return new string(code);
    }

    /// <summary>Which programs with known network options a script runs.</summary>
    public static (bool Comfy, bool Vllm) ProgramIn(string code) => (MainPy.IsMatch(code), VllmConfig.IsMatch(code));

    public static bool NamesAddress(string code) => Options(code, default).Count > 0;
    public static bool NamesPort(string code) => PortArg.IsMatch(code);
    /// <summary>The settings file that a script gives to vLLM.</summary>
    public static string? VllmFile(string code) => VllmConfig.Match(code) is { Success: true } m ? m.Groups[1].Value.Trim('"') : null;

    /// <summary>Whether the script opens a server to other computers. Null when it names no address.</summary>
    public static bool? Shares(string code, (bool Comfy, bool Vllm) program)
    {
        var options = Options(code, program);
        bool shared = false, last = false;
        int end = 0;
        foreach (var o in options)
        {
            // Programs use the last address they are given. Another line is taken to be another program.
            if (Regex.IsMatch(code[end..o.At], @"(?<![\^`\r])\r?\n")) shared |= last;
            last = o.Shared; end = o.At;
        }
        return options.Count == 0 ? null : shared || last;
    }

    /// <summary>One address option: the part to replace, what goes around a new address, and what it says now.</summary>
    readonly record struct Option(int At, int Length, string Before, string After, bool Shared, bool Local);

    static List<Option> Options(string code, (bool Comfy, bool Vllm) program)
    {
        var found = new List<Option>();
        var seen = new HashSet<int>();
        if (program != default)
            foreach (Match m in AnyHostArg.Matches(code))
            {
                bool listen = m.Groups[1].Value.Equals("--listen", StringComparison.OrdinalIgnoreCase), given = m.Groups[4].Success;
                if (!(listen ? program.Comfy : program.Vllm && given)) continue;
                seen.Add(m.Index);
                var value = m.Groups[4].Value;
                var quote = given && value[0] is '"' or '\'' ? value[..1] : m.Groups[3].Value.Contains(',') ? "'" : "";
                // ComfyUI listens on every address when --listen has none.
                found.Add(given ? new(m.Groups[4].Index, value.Length, quote, quote, IsShared(value), IsLocal(value))
                    : new(m.Index, m.Length, m.Groups[1].Value + "=", m.Groups[2].Value, true, false));
            }
        foreach (Match m in HostArg.Matches(code))
            if (seen.Add(m.Index) && m.Groups[1] is var g && (IsShared(g.Value) || IsLocal(g.Value)))
                found.Add(new(g.Index, g.Length, "", "", IsShared(g.Value), IsLocal(g.Value)));
        return [.. found.OrderBy(o => o.At)];
    }

    static IEnumerable<string> Parts(string address) => address.Trim('"', '\'').Split(',').Select(a => a.Trim().Trim('[', ']'));
    /// <summary>Whether an address, or one in a list of them, can be reached from other computers. Names and variables count as not.</summary>
    public static bool IsShared(string address) => Parts(address).Any(a => IPAddress.TryParse(a, out var ip) && !IPAddress.IsLoopback(ip));
    /// <summary>Whether an address certainly belongs to this computer only.</summary>
    public static bool IsLocal(string address) => Parts(address).All(a =>
        a.Equals("localhost", StringComparison.OrdinalIgnoreCase) || IPAddress.TryParse(a, out var ip) && IPAddress.IsLoopback(ip));

    // ---- Changing it ----

    public static string Host(bool lan) => lan ? "0.0.0.0" : "127.0.0.1";

    /// <summary>Changes the addresses in a script or in start options. Null when there are none.</summary>
    public static string? SetAddress(string text, bool ps, (bool Comfy, bool Vllm) program, bool lan)
    {
        var code = Code(text, ps);
        var options = Options(code, program);
        if (options.Count == 0) return null;
        // A script that already shares keeps the rest as it is: it may run a second server that is meant to stay private.
        if (lan && Shares(code, program) == true) return text;
        return Edit(text, options.Where(o => lan ? !o.Shared : !o.Local).Select(o => (o.At, o.Length, o.Before + Host(lan) + o.After)));
    }

    /// <summary>The script with its network address set. Null when the launcher cannot tell where it belongs.</summary>
    public static string? SetHost(string text, bool ps, bool lan)
    {
        var program = ProgramIn(Code(text, ps));
        return SetAddress(text, ps, program, lan)
            ?? (program.Comfy && !program.Vllm && !lan ? text : Add(text, ps, "--host", "--listen", Host(lan))); // ComfyUI is local by itself
    }

    /// <summary>The script with one port changed. Other ports belong to other programs in it.</summary>
    public static string? SetPort(string text, bool ps, int from, int to)
    {
        var ports = PortArg.Matches(Code(text, ps)).Select(m => m.Groups[1]).ToList();
        if (ports.Any(p => p.Value == from.ToString())) ports.RemoveAll(p => p.Value != from.ToString());
        return ports.Count > 0 ? Edit(text, ports.Select(p => (p.Index, p.Length, to.ToString()))) : Add(text, ps, "--port", "--port", to.ToString());
    }

    /// <summary>Adds an option behind the command that starts vLLM or ComfyUI.</summary>
    static string? Add(string text, bool ps, string vllm, string comfy, string value)
    {
        var code = Code(text, ps);
        foreach (var (command, option) in ComfyCommands.Select(c => (c, comfy)).Prepend((VllmConfig, vllm)))
            if (command.Matches(code) is { Count: > 0 } found)
                return Edit(text, found.Select(m =>
                {
                    int end = m.Index + m.Length;
                    // In a PowerShell list, every part is an item of its own.
                    bool list = ps && code[end - 1] is '"' or '\'' && Regex.IsMatch(code.AsSpan(end), @"^\s*[,)]");
                    return (end, 0, list ? $", '{option}', '{value}'" : $" {option} {value}");
                }));
        return null;
    }

    static string Edit(string text, IEnumerable<(int At, int Length, string With)> changes)
    {
        var result = new StringBuilder();
        int done = 0;
        foreach (var (at, length, with) in changes)
        {
            if (at < done) continue; // inside a value that was just replaced
            result.Append(text, done, at - done).Append(with);
            done = at + length;
        }
        return result.Append(text, done, text.Length - done).ToString();
    }
}
