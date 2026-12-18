using CommunityToolkit.Mvvm.ComponentModel;
using IVRTOP.Dialer.Core.Input;
using IVRTOP.Dialer.Domain;

namespace IVRTOP.Dialer.App.ViewModels;

/// <summary>One row of the keyboard shortcut editor. <paramref name="enabledChanged"/> lets the settings page check
/// for a clash and save.</summary>
public sealed partial class HotkeyItem(string action, string label, Action<HotkeyItem> enabledChanged) : ObservableObject
{
    private bool _quiet;

    public string Action { get; } = action;
    public string Label { get; } = label;
    public uint Modifiers { get; private set; }
    public uint VirtualKey { get; private set; }

    [ObservableProperty] public partial bool Enabled { get; set; }
    /// <summary>The combination ("Ctrl+Shift+D"), or the "press the keys" prompt while recording.</summary>
    [ObservableProperty] public partial string Display { get; set; } = "";
    /// <summary>Why the shortcut does not work (taken by another app, clash, invalid); empty when it is fine.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasStatus))] public partial string Status { get; set; } = "";
    public bool HasStatus => Status.Length > 0;
    [ObservableProperty] public partial bool IsRecording { get; set; }

    partial void OnEnabledChanged(bool value) { if (!_quiet) enabledChanged(this); }

    public void Set(uint modifiers, uint vk)
    {
        Modifiers = modifiers; VirtualKey = vk;
        Display = HotkeyRules.Format(modifiers, vk);
    }

    /// <summary>Changes <see cref="Enabled"/> without the callback (loading, undoing a clash).</summary>
    public void SetEnabledQuietly(bool value) { _quiet = true; try { Enabled = value; } finally { _quiet = false; } }

    public HotkeyBinding ToBinding() => new() { Action = Action, Modifiers = Modifiers, VirtualKey = VirtualKey, Enabled = Enabled };
}
