namespace DZA.Core.Input;

[Flags]
public enum KeyModifiers
{
    None = 0,
    Alt = 1,
    Control = 2,
    Shift = 4,
    Win = 8,
}

/// <summary>
/// A keyboard shortcut such as "Ctrl+Alt+Space". Parsed from user-editable configuration, so the
/// parser is strict: unknown tokens fail instead of being guessed.
/// </summary>
public readonly record struct KeyChord(KeyModifiers Modifiers, string Key, int VirtualKey)
{
    public override string ToString() => Format();

    public string Format()
    {
        var parts = new List<string>(5);
        if (Modifiers.HasFlag(KeyModifiers.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(KeyModifiers.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(KeyModifiers.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(KeyModifiers.Win)) parts.Add("Win");
        parts.Add(Key);
        return string.Join('+', parts);
    }

    public static bool TryParse(string? text, out KeyChord chord)
    {
        chord = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var modifiers = KeyModifiers.None;
        string? key = null;
        foreach (var raw in text.Split('+', StringSplitOptions.TrimEntries))
        {
            if (raw.Length == 0)
            {
                return false;
            }

            switch (raw.ToUpperInvariant())
            {
                case "CTRL" or "CONTROL":
                    modifiers |= KeyModifiers.Control;
                    break;
                case "ALT" or "OPTION":
                    modifiers |= KeyModifiers.Alt;
                    break;
                case "SHIFT":
                    modifiers |= KeyModifiers.Shift;
                    break;
                case "WIN" or "WINDOWS" or "SUPER":
                    modifiers |= KeyModifiers.Win;
                    break;
                default:
                    if (key is not null)
                    {
                        return false; // two non-modifier keys
                    }
                    key = raw;
                    break;
            }
        }

        if (key is null || !TryResolveKey(key, out var canonical, out var vk))
        {
            return false;
        }

        // A bare key (or Shift+key) would capture ordinary typing system-wide. Refuse it.
        if ((modifiers & (KeyModifiers.Alt | KeyModifiers.Control | KeyModifiers.Win)) == 0)
        {
            return false;
        }

        chord = new KeyChord(modifiers, canonical, vk);
        return true;
    }

    private static bool TryResolveKey(string key, out string canonical, out int vk)
    {
        canonical = string.Empty;
        vk = 0;
        var upper = key.ToUpperInvariant();

        if (upper.Length == 1)
        {
            var c = upper[0];
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                canonical = upper;
                vk = c;
                return true;
            }
        }

        if (upper[0] == 'F' && int.TryParse(upper.AsSpan(1), out var f) && f is >= 1 and <= 24)
        {
            canonical = "F" + f;
            vk = 0x70 + (f - 1);
            return true;
        }

        (string name, int code)? named = upper switch
        {
            "SPACE" => ("Space", 0x20),
            "ESC" or "ESCAPE" => ("Esc", 0x1B),
            "ENTER" or "RETURN" => ("Enter", 0x0D),
            "TAB" => ("Tab", 0x09),
            "HOME" => ("Home", 0x24),
            "END" => ("End", 0x23),
            "PAGEUP" => ("PageUp", 0x21),
            "PAGEDOWN" => ("PageDown", 0x22),
            "LEFT" => ("Left", 0x25),
            "UP" => ("Up", 0x26),
            "RIGHT" => ("Right", 0x27),
            "DOWN" => ("Down", 0x28),
            "INSERT" => ("Insert", 0x2D),
            "DELETE" => ("Delete", 0x2E),
            _ => null,
        };
        if (named is { } n)
        {
            canonical = n.name;
            vk = n.code;
            return true;
        }
        return false;
    }
}
