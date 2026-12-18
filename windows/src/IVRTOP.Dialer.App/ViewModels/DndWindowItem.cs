using CommunityToolkit.Mvvm.ComponentModel;
using IVRTOP.Dialer.Domain;

namespace IVRTOP.Dialer.App.ViewModels;

/// <summary>One row of the weekly DND schedule editor. <paramref name="changed"/> saves the whole schedule.
/// An end time earlier than the start runs into the next day (IncomingCallPolicy.IsInSchedule).</summary>
public sealed partial class DndWindowItem(Action changed) : ObservableObject
{
    /// <summary>0 = Sunday … 6 = Saturday (DayOfWeek), the ComboBox order.</summary>
    [ObservableProperty] public partial int DayIndex { get; set; }
    [ObservableProperty] public partial TimeSpan From { get; set; }
    [ObservableProperty] public partial TimeSpan To { get; set; }

    partial void OnDayIndexChanged(int value) => changed();
    partial void OnFromChanged(TimeSpan value) => changed();
    partial void OnToChanged(TimeSpan value) => changed();

    public DndWindow ToWindow() => new(
        (DayOfWeek)Math.Clamp(DayIndex, 0, 6),
        TimeOnly.FromTimeSpan(Clamp(From)),
        TimeOnly.FromTimeSpan(Clamp(To)));

    /// <summary>Whole minutes within one day (TimePicker gives that; settings.json may not).</summary>
    private static TimeSpan Clamp(TimeSpan t) =>
        t < TimeSpan.Zero || t >= TimeSpan.FromDays(1) ? TimeSpan.Zero : new TimeSpan(t.Hours, t.Minutes, 0);
}
