using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IVRTOP.Dialer.App.Services;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Phone;
using IVRTOP.Dialer.Domain;
using IVRTOP.Dialer.Infrastructure.Interchange;

namespace IVRTOP.Dialer.App.ViewModels;

public sealed partial class ContactsViewModel(IContactsRepository repo, ICallManager calls, IBlockListRepository blocks, ILocalizer loc) : ObservableObject
{
    private CancellationTokenSource? _cts;
    public ObservableCollection<Contact> Contacts { get; } = [];
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial Contact? Selected { get; set; }
    [ObservableProperty] public partial string? Status { get; set; }
    [ObservableProperty] public partial bool IsEmpty { get; set; }

    partial void OnQueryChanged(string value) => _ = LoadAsync();

    [RelayCommand]
    public async Task LoadAsync()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        try
        {
            await Task.Delay(Query.Length == 0 ? 0 : 150, cts.Token);
            var list = string.IsNullOrWhiteSpace(Query) ? await repo.GetAllAsync(cts.Token) : await repo.SearchAsync(Query, 500, cts.Token);
            Contacts.Clear();
            foreach (var c in list) Contacts.Add(c);
            IsEmpty = Contacts.Count == 0;
        }
        catch (OperationCanceledException) { }
    }

    [RelayCommand]
    private async Task CallAsync(ContactPhone phone)
    {
        try { await calls.DialAsync(phone.Number); }
        catch (Exception ex) { Status = loc[$"Error_{ex.Message}"]; }
    }

    [RelayCommand]
    private async Task CallSipAsync(Contact c)
    {
        if (c.SipUri is { Length: > 0 } uri) await calls.DialAsync(uri, displayName: c.DisplayName);
    }

    [RelayCommand]
    private async Task ToggleFavoriteAsync(Contact c)
    {
        c.IsFavorite = !c.IsFavorite;
        await repo.SaveAsync(c);
        await LoadAsync();
    }

    [RelayCommand]
    private async Task DeleteAsync(Contact c)
    {
        await repo.DeleteAsync(c.Id);
        ContactPhotoService.Delete(c.PhotoPath);
        await LoadAsync();
    }

    [RelayCommand]
    private async Task BlockAsync(ContactPhone phone)
    {
        await blocks.AddAsync(new BlockRule { Kind = BlockRuleKind.ExactNumber, Pattern = PhoneNumberNormalizer.ToMatchKey(phone.Number) });
        Status = loc["Block_Added"];
    }

    public async Task<int> ImportAsync(Stream stream, string extension)
    {
        var list = extension.Equals(".vcf", StringComparison.OrdinalIgnoreCase)
            ? await ContactInterchange.ImportVcfAsync(stream)
            : await ContactInterchange.ImportCsvAsync(stream);
        foreach (var c in list) await repo.SaveAsync(c);
        await LoadAsync();
        Status = loc.Format("Contacts_Imported", list.Count);
        return list.Count;
    }

    public async Task ExportAsync(Stream stream, string extension)
    {
        var all = await repo.GetAllAsync();
        if (extension.Equals(".vcf", StringComparison.OrdinalIgnoreCase)) await ContactInterchange.ExportVcfAsync(all, stream);
        else await ContactInterchange.ExportCsvAsync(all, stream);
        Status = loc.Format("Contacts_Exported", all.Count);
    }
}

public sealed partial class ContactEditorViewModel(IContactsRepository repo) : ObservableObject
{
    public ObservableCollection<ContactPhone> Phones { get; } = [];
    public static IReadOnlyList<PhoneLabel> LabelValues { get; } = Enum.GetValues<PhoneLabel>();

    [ObservableProperty] public partial long Id { get; set; }
    [ObservableProperty] public partial string FirstName { get; set; } = "";
    [ObservableProperty] public partial string LastName { get; set; } = "";
    [ObservableProperty] public partial string? Company { get; set; }
    [ObservableProperty] public partial string? JobTitle { get; set; }
    [ObservableProperty] public partial string? Email { get; set; }
    [ObservableProperty] public partial string? SipUri { get; set; }
    [ObservableProperty] public partial string? Notes { get; set; }
    [ObservableProperty] public partial string Groups { get; set; } = "";
    [ObservableProperty] public partial string Tags { get; set; } = "";
    [ObservableProperty] public partial bool IsFavorite { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPhoto))] public partial string? PhotoPath { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    public bool HasPhoto => PhotoPath is not null;
    /// <summary>The photo the contact had when the editor opened: deleted only once a new one is saved.</summary>
    private string? _savedPhoto;

    /// <summary>A new photo was picked (ContactPhotoService.ImportAsync). A previous unsaved pick is deleted.</summary>
    public void SetPhoto(string path)
    {
        if (PhotoPath != _savedPhoto) ContactPhotoService.Delete(PhotoPath);
        PhotoPath = path;
        Error = null;
    }

    [RelayCommand]
    private void RemovePhoto()
    {
        if (PhotoPath != _savedPhoto) ContactPhotoService.Delete(PhotoPath);
        PhotoPath = null;
    }

    /// <summary>The editor closed without saving: a photo picked in it is deleted, the saved one stays.</summary>
    public void Discard()
    {
        if (PhotoPath != _savedPhoto) ContactPhotoService.Delete(PhotoPath);
        PhotoPath = _savedPhoto;
    }

    public void Load(Contact? c, string? presetNumber = null)
    {
        _savedPhoto = c?.PhotoPath;
        Id = c?.Id ?? 0;
        FirstName = c?.FirstName ?? ""; LastName = c?.LastName ?? ""; Company = c?.Company; JobTitle = c?.JobTitle;
        Email = c?.Email; SipUri = c?.SipUri; Notes = c?.Notes; IsFavorite = c?.IsFavorite ?? false; PhotoPath = c?.PhotoPath;
        Groups = string.Join(", ", c?.Groups ?? []); Tags = string.Join(", ", c?.Tags ?? []);
        Phones.Clear();
        foreach (var p in c?.Phones ?? []) Phones.Add(new ContactPhone { Number = p.Number, Label = p.Label });
        if (presetNumber is not null) Phones.Add(new ContactPhone { Number = presetNumber, Label = PhoneLabel.Mobile });
        if (Phones.Count == 0) Phones.Add(new ContactPhone { Label = PhoneLabel.Mobile });
    }

    [RelayCommand] private void AddPhone() => Phones.Add(new ContactPhone { Label = PhoneLabel.Work });
    [RelayCommand] private void RemovePhone(ContactPhone p) => Phones.Remove(p);

    public async Task<bool> SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(FirstName) && string.IsNullOrWhiteSpace(LastName) && string.IsNullOrWhiteSpace(Company)) { Error = "name-required"; return false; }
        if (!string.IsNullOrWhiteSpace(SipUri) && PhoneNumberNormalizer.Parse(SipUri).Kind != DialTargetKind.SipUri) { Error = "sip-invalid"; return false; }
        var c = new Contact
        {
            Id = Id, FirstName = FirstName.Trim(), LastName = LastName.Trim(), Company = Company?.Trim(), JobTitle = JobTitle?.Trim(),
            Email = Email?.Trim(), SipUri = SipUri?.Trim(), Notes = Notes, IsFavorite = IsFavorite, PhotoPath = PhotoPath,
            Groups = Split(Groups), Tags = Split(Tags),
            Phones = Phones.Where(p => !string.IsNullOrWhiteSpace(p.Number)).ToList(),
        };
        Id = await repo.SaveAsync(c);
        if (_savedPhoto != PhotoPath) ContactPhotoService.Delete(_savedPhoto);
        _savedPhoto = PhotoPath;
        return true;
    }

    private static List<string> Split(string s) => s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}

public sealed partial class FavoritesViewModel(IContactsRepository repo, ICallManager calls) : ObservableObject
{
    public ObservableCollection<Contact> Favorites { get; } = [];
    [ObservableProperty] public partial bool IsEmpty { get; set; }

    [RelayCommand]
    public async Task LoadAsync()
    {
        Favorites.Clear();
        foreach (var c in await repo.GetFavoritesAsync()) Favorites.Add(c);
        IsEmpty = Favorites.Count == 0;
    }

    [RelayCommand]
    private async Task CallAsync(Contact c)
    {
        var target = c.Phones.FirstOrDefault()?.Number ?? c.SipUri;
        if (target is not null) await calls.DialAsync(target, displayName: c.DisplayName);
    }
}
