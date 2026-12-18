using IVRTOP.Dialer.Domain;

namespace IVRTOP.Dialer.Core.Input;

/// <summary>Rules for the global hotkeys: which combinations are allowed, how they are shown, and the clean-up of
/// the list read from settings.json (hand-edited files are external input).</summary>
public static class HotkeyRules
{
    public const uint Alt = 0x0001, Ctrl = 0x0002, Shift = 0x0004, Win = 0x0008;
    public const uint AllModifiers = Alt | Ctrl | Shift | Win;

    /// <summary>The actions, in the order the editor shows them. ActivationRouter handles "hotkey:" + action.</summary>
    public static readonly IReadOnlyList<string> Actions =
        ["open-dialer", "dial-clipboard", "answer", "hangup", "toggle-mute", "toggle-dnd"];

    public static List<HotkeyBinding> Defaults() => HotkeyBinding.Defaults();

    /// <summary>Keys a hotkey may end with: letters, digits, F1-F24, the numeric keypad digits and a few navigation keys.</summary>
    public static bool IsAllowedKey(uint vk) =>
        vk is >= 0x41 and <= 0x5A      // A-Z
           or >= 0x30 and <= 0x39      // 0-9
           or >= 0x70 and <= 0x87      // F1-F24
           or >= 0x60 and <= 0x69      // NumPad 0-9
           or 0x20                     // Space
           or >= 0x21 and <= 0x24      // PageUp, PageDown, End, Home
           or 0x2D or 0x2E;            // Insert, Delete

    /// <summary>A valid hotkey needs Ctrl or Alt (Shift or Win alone would swallow ordinary typing or
    /// shell shortcuts), no unknown modifier bits and an allowed key.</summary>
    public static bool IsValid(uint modifiers, uint vk) =>
        (modifiers & ~AllModifiers) == 0 && (modifiers & (Ctrl | Alt)) != 0 && IsAllowedKey(vk);

    /// <summary>"Ctrl+Shift+D". Key names are the same in every language (shown LTR).</summary>
    public static string Format(uint modifiers, uint vk)
    {
        var parts = new List<string>(5);
        if ((modifiers & Win) != 0) parts.Add("Win");
        if ((modifiers & Ctrl) != 0) parts.Add("Ctrl");
        if ((modifiers & Alt) != 0) parts.Add("Alt");
        if ((modifiers & Shift) != 0) parts.Add("Shift");
        parts.Add(KeyName(vk));
        return string.Join("+", parts);
    }

    public static string KeyName(uint vk) => vk switch
    {
        >= 0x41 and <= 0x5A or >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        >= 0x70 and <= 0x87 => "F" + (vk - 0x6F),
        >= 0x60 and <= 0x69 => "Num " + (vk - 0x60),
        0x20 => "Space",
        0x21 => "PageUp",
        0x22 => "PageDown",
        0x23 => "End",
        0x24 => "Home",
        0x2D => "Insert",
        0x2E => "Delete",
        _ => "?",
    };

    /// <summary>The action of another enabled binding that already uses this combination, or null.</summary>
    public static string? ConflictWith(IEnumerable<HotkeyBinding> bindings, string action, uint modifiers, uint vk) =>
        bindings.FirstOrDefault(b => b.Enabled && b.Action != action && b.Modifiers == modifiers && b.VirtualKey == vk)?.Action;

    /// <summary>One binding per known action, in <see cref="Actions"/> order. Unknown actions and repeated entries are
    /// dropped, missing actions get their default, an invalid combination falls back to the default (disabled), and
    /// a combination already taken by an earlier enabled binding is disabled.</summary>
    public static List<HotkeyBinding> Sanitize(IEnumerable<HotkeyBinding?>? bindings)
    {
        var given = new Dictionary<string, HotkeyBinding>(StringComparer.Ordinal);
        foreach (var b in bindings ?? [])
            if (b is not null && Actions.Contains(b.Action) && !given.ContainsKey(b.Action)) given[b.Action] = b;

        var result = new List<HotkeyBinding>(Actions.Count);
        foreach (var d in Defaults())
        {
            var b = given.TryGetValue(d.Action, out var g)
                ? new HotkeyBinding { Action = d.Action, Modifiers = g.Modifiers, VirtualKey = g.VirtualKey, Enabled = g.Enabled }
                : d;
            if (!IsValid(b.Modifiers, b.VirtualKey))
                b = new HotkeyBinding { Action = d.Action, Modifiers = d.Modifiers, VirtualKey = d.VirtualKey, Enabled = false };
            if (b.Enabled && ConflictWith(result, b.Action, b.Modifiers, b.VirtualKey) is not null) b.Enabled = false;
            result.Add(b);
        }
        return result;
    }
}
