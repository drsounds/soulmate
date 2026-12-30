using System.Text.Json.Nodes;
using Soulmate.Core;

namespace Soulmate;

/// <summary>A key binding in the format of keybindings.json: one or two strokes, a command, and a condition.</summary>
public sealed record KeyBinding(IReadOnlyList<Keys> Strokes, string Command, string? When, JsonNode? Arguments);

/// <summary>The key bindings of the application, of extensions, and of the user. Later ones win.</summary>
public sealed class KeyBindings
{
    private static readonly Dictionary<string, Keys> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["enter"] = Keys.Enter, ["escape"] = Keys.Escape, ["tab"] = Keys.Tab, ["space"] = Keys.Space, ["backspace"] = Keys.Back,
        ["delete"] = Keys.Delete, ["insert"] = Keys.Insert, ["home"] = Keys.Home, ["end"] = Keys.End, ["pageup"] = Keys.PageUp,
        ["pagedown"] = Keys.PageDown, ["left"] = Keys.Left, ["right"] = Keys.Right, ["up"] = Keys.Up, ["down"] = Keys.Down,
        ["`"] = Keys.Oemtilde, ["-"] = Keys.OemMinus, ["="] = Keys.Oemplus, ["["] = Keys.OemOpenBrackets, ["]"] = Keys.OemCloseBrackets,
        ["\\"] = Keys.OemPipe, [";"] = Keys.OemSemicolon, ["'"] = Keys.OemQuotes, [","] = Keys.Oemcomma, ["."] = Keys.OemPeriod, ["/"] = Keys.OemQuestion,
        ["numpad_add"] = Keys.Add, ["numpad_subtract"] = Keys.Subtract, ["numpad_multiply"] = Keys.Multiply, ["numpad_divide"] = Keys.Divide,
        ["pausebreak"] = Keys.Pause
    };

    private readonly List<KeyBinding> bindings = [];
    private Keys pending;

    /// <summary>Whether the first stroke of a chord such as Ctrl+K Ctrl+O has been pressed.</summary>
    public bool IsWaiting => pending != Keys.None;

    public void Clear() => bindings.Clear();

    public void Add(string? key, string? command, string? when = null, JsonNode? arguments = null)
    {
        if (string.IsNullOrEmpty(command))
            return;
        // "-command" in keybindings.json removes a binding.
        if (command.StartsWith('-'))
        {
            IReadOnlyList<Keys>? removed = Parse(key);
            bindings.RemoveAll(binding => binding.Command == command[1..] && (removed is null || binding.Strokes.SequenceEqual(removed)));
        }
        else if (Parse(key) is { } strokes)
            bindings.Add(new KeyBinding(strokes, command, when, arguments));
    }

    /// <summary>Finds the command for a key.</summary>
    /// <returns>Whether the key is used. The binding is null for the first stroke of a chord, or for a chord that does not exist.</returns>
    public bool Process(Keys keys, Func<string, object?> context, out KeyBinding? found)
    {
        found = null;
        if ((keys & Keys.KeyCode) is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin)
            return false;
        Keys first = pending;
        pending = Keys.None;
        if (first != Keys.None)
        {
            found = Find(binding => binding.Strokes is [var a, var b] && a == first && b == keys);
            return true;
        }
        KeyBinding? single = Find(binding => binding.Strokes is [var only] && only == keys);
        if (single is null && Find(binding => binding.Strokes is [var a, _] && a == keys) is not null)
        {
            pending = keys;
            return true;
        }
        found = single;
        return found is not null;

        KeyBinding? Find(Func<KeyBinding, bool> predicate) =>
            bindings.LastOrDefault(binding => predicate(binding) && WhenClause.Evaluate(binding.When, context));
    }

    /// <summary>The text for a menu, such as Ctrl+Shift+P.</summary>
    public string GetText(string command) => bindings.LastOrDefault(binding => binding.Command == command) is { } binding
        ? string.Join(" ", binding.Strokes.Select(Format)) : "";

    public static string Format(Keys keys)
    {
        Keys code = keys & Keys.KeyCode;
        string name = Names.FirstOrDefault(entry => entry.Value == code).Key is { } known
            ? known switch { "pageup" => "PgUp", "pagedown" => "PgDn", "delete" => "Del", "escape" => "Esc", _ => char.ToUpperInvariant(known[0]) + known[1..] }
            : code is >= Keys.D0 and <= Keys.D9 ? ((char)code).ToString() : code.ToString();
        return (keys.HasFlag(Keys.Control) ? "Ctrl+" : "") + (keys.HasFlag(Keys.Shift) ? "Shift+" : "") + (keys.HasFlag(Keys.Alt) ? "Alt+" : "") + name;
    }

    public static IReadOnlyList<Keys>? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        List<Keys> result = [];
        foreach (string stroke in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            Keys keys = Keys.None;
            string rest = stroke.ToLowerInvariant();
            while (true)
            {
                if (rest.StartsWith("ctrl+") || rest.StartsWith("cmd+"))
                    keys |= Keys.Control;
                else if (rest.StartsWith("shift+"))
                    keys |= Keys.Shift;
                else if (rest.StartsWith("alt+"))
                    keys |= Keys.Alt;
                else
                    break;
                rest = rest[(rest.IndexOf('+') + 1)..];
            }
            if (Names.TryGetValue(rest, out Keys named))
                keys |= named;
            else if (rest.Length == 1 && char.IsAsciiLetterOrDigit(rest[0]))
                keys |= (Keys)char.ToUpperInvariant(rest[0]);
            else if (rest.Length is 2 or 3 && rest[0] == 'f' && int.TryParse(rest[1..], out int number) && number is >= 1 and <= 24)
                keys |= Keys.F1 + (number - 1);
            else if (rest.StartsWith("numpad") && int.TryParse(rest[6..], out int digit) && digit is >= 0 and <= 9)
                keys |= Keys.NumPad0 + digit;
            else
                return null;
            result.Add(keys);
        }
        return result.Count is 1 or 2 ? result : null;
    }
}
