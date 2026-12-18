using IVRTOP.Dialer.Core.Input;
using IVRTOP.Dialer.Domain;
using Xunit;

namespace IVRTOP.Dialer.Tests;

public class HotkeyRulesTests
{
    private const uint CtrlShift = HotkeyRules.Ctrl | HotkeyRules.Shift;

    [Theory]
    [InlineData(HotkeyRules.Ctrl | HotkeyRules.Shift, 0x44u, "Ctrl+Shift+D")]
    [InlineData(HotkeyRules.Alt, 0x70u, "Alt+F1")]
    [InlineData(HotkeyRules.Win | HotkeyRules.Ctrl | HotkeyRules.Alt | HotkeyRules.Shift, 0x35u, "Win+Ctrl+Alt+Shift+5")]
    [InlineData(HotkeyRules.Ctrl, 0x87u, "Ctrl+F24")]
    [InlineData(HotkeyRules.Ctrl, 0x63u, "Ctrl+Num 3")]
    [InlineData(HotkeyRules.Ctrl, 0x2Eu, "Ctrl+Delete")]
    public void Formats_combinations(uint mods, uint vk, string expected) => Assert.Equal(expected, HotkeyRules.Format(mods, vk));

    [Theory]
    [InlineData(HotkeyRules.Ctrl, 0x41u, true)]
    [InlineData(HotkeyRules.Alt | HotkeyRules.Shift, 0x7Bu, true)]
    [InlineData(HotkeyRules.Ctrl | HotkeyRules.Win, 0x20u, true)]
    [InlineData(0u, 0x41u, false)]                      // no modifier: would swallow typing
    [InlineData(HotkeyRules.Shift, 0x41u, false)]       // Shift alone: capital letters
    [InlineData(HotkeyRules.Win, 0x44u, false)]         // Win alone: shell shortcuts
    [InlineData(HotkeyRules.Ctrl, 0x0Du, false)]        // Enter
    [InlineData(HotkeyRules.Ctrl, 0x11u, false)]        // a modifier as the key
    [InlineData(HotkeyRules.Ctrl, 0u, false)]
    [InlineData(HotkeyRules.Ctrl | 0x4000u, 0x41u, false)] // MOD_NOREPEAT or unknown bits from a hand-edited file
    public void Validates_combinations(uint mods, uint vk, bool valid) => Assert.Equal(valid, HotkeyRules.IsValid(mods, vk));

    [Fact]
    public void Defaults_are_valid_distinct_and_cover_every_action()
    {
        var d = HotkeyRules.Defaults();
        Assert.Equal(HotkeyRules.Actions, d.Select(b => b.Action));
        Assert.All(d, b => Assert.True(HotkeyRules.IsValid(b.Modifiers, b.VirtualKey)));
        Assert.Equal(d.Count, d.Select(b => (b.Modifiers, b.VirtualKey)).Distinct().Count());
        Assert.Equal(HotkeyRules.Sanitize(d).Select(Key), d.Select(Key));
    }

    [Fact]
    public void Conflict_finds_another_enabled_binding_only()
    {
        var list = new List<HotkeyBinding>
        {
            new() { Action = "open-dialer", Modifiers = CtrlShift, VirtualKey = 0x44, Enabled = true },
            new() { Action = "answer", Modifiers = CtrlShift, VirtualKey = 0x41, Enabled = false },
        };
        Assert.Equal("open-dialer", HotkeyRules.ConflictWith(list, "hangup", CtrlShift, 0x44));
        Assert.Null(HotkeyRules.ConflictWith(list, "open-dialer", CtrlShift, 0x44));   // itself
        Assert.Null(HotkeyRules.ConflictWith(list, "hangup", CtrlShift, 0x41));        // disabled one
    }

    [Fact]
    public void Sanitize_cleans_a_hand_edited_list()
    {
        var input = new List<HotkeyBinding?>
        {
            null,
            new() { Action = "format-disk", Modifiers = HotkeyRules.Ctrl, VirtualKey = 0x46, Enabled = true },   // unknown action
            new() { Action = "hangup", Modifiers = HotkeyRules.Alt, VirtualKey = 0x48, Enabled = true },
            new() { Action = "hangup", Modifiers = HotkeyRules.Ctrl, VirtualKey = 0x51, Enabled = true },        // repeated: first wins
            new() { Action = "answer", Modifiers = 0, VirtualKey = 0x41, Enabled = true },                       // invalid
            new() { Action = "toggle-mute", Modifiers = HotkeyRules.Alt, VirtualKey = 0x48, Enabled = true },    // same as hangup
        };
        var r = HotkeyRules.Sanitize(input);

        Assert.Equal(HotkeyRules.Actions, r.Select(b => b.Action));
        var hangup = r.Single(b => b.Action == "hangup");
        Assert.Equal((HotkeyRules.Alt, 0x48u, true), (hangup.Modifiers, hangup.VirtualKey, hangup.Enabled));
        var answer = r.Single(b => b.Action == "answer");
        Assert.Equal((CtrlShift, 0x41u, false), (answer.Modifiers, answer.VirtualKey, answer.Enabled));   // default, off
        Assert.False(r.Single(b => b.Action == "toggle-mute").Enabled);                                    // clash: off
        Assert.True(r.Single(b => b.Action == "open-dialer").Enabled);                                     // missing: default
    }

    [Fact]
    public void Sanitize_handles_null_and_does_not_share_input_objects()
    {
        Assert.Equal(HotkeyRules.Defaults().Select(Key), HotkeyRules.Sanitize(null).Select(Key));
        var b = new HotkeyBinding { Action = "hangup", Modifiers = HotkeyRules.Alt, VirtualKey = 0x48, Enabled = true };
        var r = HotkeyRules.Sanitize([b]);
        b.Enabled = false;
        Assert.True(r.Single(x => x.Action == "hangup").Enabled);
    }

    private static (string, uint, uint, bool) Key(HotkeyBinding b) => (b.Action, b.Modifiers, b.VirtualKey, b.Enabled);
}
