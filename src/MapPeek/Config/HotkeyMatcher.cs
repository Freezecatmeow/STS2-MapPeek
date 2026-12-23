using Godot;

namespace MapPeek.Config;

/// <summary>
/// Parses and matches keyboard binding strings recorded by RitsuLib's ModSettingsKeyBindingControl
/// (e.g. "F8", "Ctrl+M", "Alt+Shift+Q", or empty string when unbound).
/// </summary>
public static class HotkeyMatcher
{
    public readonly record struct ParsedHotkey(
        Key PrimaryKey,
        bool RequireCtrl,
        bool RequireAlt,
        bool RequireShift,
        bool RequireMeta
    );

    public static bool TryParse(string? binding, out ParsedHotkey parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(binding))
            return false;

        bool ctrl = false;
        bool alt = false;
        bool shift = false;
        bool meta = false;
        Key primary = Key.None;

        string[] parts = binding.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return false;

        foreach (string rawToken in parts)
        {
            string token = rawToken.Trim();
            if (token.Length == 0)
                continue;

            if (IsCtrlToken(token))
            {
                ctrl = true;
                continue;
            }
            if (IsAltToken(token))
            {
                alt = true;
                continue;
            }
            if (IsShiftToken(token))
            {
                shift = true;
                continue;
            }
            if (IsMetaToken(token))
            {
                meta = true;
                continue;
            }

            if (primary != Key.None || !TryParseKeyToken(token, out primary))
                return false;
        }

        if (primary == Key.None)
        {
            // Allow single modifier-only binding if the user bound a bare modifier
            if (ctrl && !alt && !shift && !meta)
                primary = Key.Ctrl;
            else if (alt && !ctrl && !shift && !meta)
                primary = Key.Alt;
            else if (shift && !ctrl && !alt && !meta)
                primary = Key.Shift;
            else if (meta && !ctrl && !alt && !shift)
                primary = Key.Meta;
            else
                return false;
        }

        parsed = new ParsedHotkey(primary, ctrl, alt, shift, meta);
        return true;
    }

    public static bool Matches(InputEventKey? keyEvent, string? binding)
    {
        if (keyEvent == null || !keyEvent.Pressed || keyEvent.Echo)
            return false;

        if (!TryParse(binding, out ParsedHotkey target))
            return false;

        Key eventKey = keyEvent.Keycode != Key.None ? keyEvent.Keycode : keyEvent.PhysicalKeycode;
        return MatchesCore(
            eventKey,
            keyEvent.CtrlPressed,
            keyEvent.AltPressed,
            keyEvent.ShiftPressed,
            keyEvent.MetaPressed,
            target);
    }

    internal static bool MatchesCore(
        Key pressedKey,
        bool ctrlPressed,
        bool altPressed,
        bool shiftPressed,
        bool metaPressed,
        ParsedHotkey target)
    {
        if (pressedKey != target.PrimaryKey)
            return false;

        // When primary key itself is a modifier key, don't reject on that modifier's own pressed flag
        bool ctrlOk = target.PrimaryKey == Key.Ctrl || ctrlPressed == target.RequireCtrl;
        bool altOk = target.PrimaryKey == Key.Alt || altPressed == target.RequireAlt;
        bool shiftOk = target.PrimaryKey == Key.Shift || shiftPressed == target.RequireShift;
        bool metaOk = target.PrimaryKey == Key.Meta || metaPressed == target.RequireMeta;
        return ctrlOk && altOk && shiftOk && metaOk;
    }

    public static string FormatButtonSuffix(bool hotkeysEnabled, string? binding)
    {
        if (!hotkeysEnabled || !TryParse(binding, out _))
            return string.Empty;
        return $" [{binding!.Trim()}]";
    }

    private static bool IsCtrlToken(string token) =>
        token.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)
        || token.Equals("Control", StringComparison.OrdinalIgnoreCase)
        || token.Equals("LCtrl", StringComparison.OrdinalIgnoreCase)
        || token.Equals("RCtrl", StringComparison.OrdinalIgnoreCase)
        || token.Equals("LeftCtrl", StringComparison.OrdinalIgnoreCase)
        || token.Equals("RightCtrl", StringComparison.OrdinalIgnoreCase)
        || token.Equals("CtrlLeft", StringComparison.OrdinalIgnoreCase)
        || token.Equals("CtrlRight", StringComparison.OrdinalIgnoreCase);

    private static bool IsAltToken(string token) =>
        token.Equals("Alt", StringComparison.OrdinalIgnoreCase)
        || token.Equals("LAlt", StringComparison.OrdinalIgnoreCase)
        || token.Equals("RAlt", StringComparison.OrdinalIgnoreCase)
        || token.Equals("LeftAlt", StringComparison.OrdinalIgnoreCase)
        || token.Equals("RightAlt", StringComparison.OrdinalIgnoreCase)
        || token.Equals("AltLeft", StringComparison.OrdinalIgnoreCase)
        || token.Equals("AltRight", StringComparison.OrdinalIgnoreCase);

    private static bool IsShiftToken(string token) =>
        token.Equals("Shift", StringComparison.OrdinalIgnoreCase)
        || token.Equals("LShift", StringComparison.OrdinalIgnoreCase)
        || token.Equals("RShift", StringComparison.OrdinalIgnoreCase)
        || token.Equals("LeftShift", StringComparison.OrdinalIgnoreCase)
        || token.Equals("RightShift", StringComparison.OrdinalIgnoreCase)
        || token.Equals("ShiftLeft", StringComparison.OrdinalIgnoreCase)
        || token.Equals("ShiftRight", StringComparison.OrdinalIgnoreCase);

    private static bool IsMetaToken(string token) =>
        token.Equals("Meta", StringComparison.OrdinalIgnoreCase)
        || token.Equals("Cmd", StringComparison.OrdinalIgnoreCase)
        || token.Equals("Command", StringComparison.OrdinalIgnoreCase)
        || token.Equals("LMeta", StringComparison.OrdinalIgnoreCase)
        || token.Equals("RMeta", StringComparison.OrdinalIgnoreCase)
        || token.Equals("LeftMeta", StringComparison.OrdinalIgnoreCase)
        || token.Equals("RightMeta", StringComparison.OrdinalIgnoreCase)
        || token.Equals("MetaLeft", StringComparison.OrdinalIgnoreCase)
        || token.Equals("MetaRight", StringComparison.OrdinalIgnoreCase);

    private static bool TryParseKeyToken(string token, out Key key)
    {
        if (token.Length == 1 && token[0] is >= '0' and <= '9')
        {
            key = (Key)((int)Key.Key0 + (token[0] - '0'));
            return true;
        }

        string normalized = token.Replace(" ", string.Empty).Replace("_", string.Empty);

        switch (normalized.ToUpperInvariant())
        {
            case "ESC":
                key = Key.Escape;
                return true;
            case "RETURN":
                key = Key.Enter;
                return true;
            case "DEL":
                key = Key.Delete;
                return true;
            case "INS":
                key = Key.Insert;
                return true;
            case "PGUP":
                key = Key.Pageup;
                return true;
            case "PGDN":
            case "PGDOWN":
                key = Key.Pagedown;
                return true;
            case "BACK":
                key = Key.Backspace;
                return true;
            case "`":
            case "GRAVE":
            case "TILDE":
                key = Key.Quoteleft;
                return true;
            case "-":
                key = Key.Minus;
                return true;
            case "=":
                key = Key.Equal;
                return true;
            case "[":
                key = Key.Bracketleft;
                return true;
            case "]":
                key = Key.Bracketright;
                return true;
            case "\\":
                key = Key.Backslash;
                return true;
            case ";":
                key = Key.Semicolon;
                return true;
            case "'":
                key = Key.Apostrophe;
                return true;
            case ",":
                key = Key.Comma;
                return true;
            case ".":
                key = Key.Period;
                return true;
            case "/":
                key = Key.Slash;
                return true;
        }

        if (Enum.TryParse<Key>(normalized, ignoreCase: true, out Key parsed) && parsed != Key.None)
        {
            key = parsed;
            return true;
        }

        key = Key.None;
        return false;
    }
}
