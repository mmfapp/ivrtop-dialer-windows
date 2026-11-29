using System.Globalization;
using System.Text.Json;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Phone;
using IVRTOP.Dialer.Domain;
using Microsoft.Data.Sqlite;

namespace IVRTOP.Dialer.Infrastructure.Data;

/// <summary>
/// Contacts with an in-memory read cache (loaded lazily, invalidated on writes) so T9 / incremental
/// search and caller-ID lookups are instant even with tens of thousands of contacts.
/// </summary>
public sealed class ContactsRepository(Database db, ISettingsStore settings) : IContactsRepository
{
    private volatile IReadOnlyList<Contact>? _cache;
    private volatile Dictionary<string, Contact>? _byNumber;
    private readonly SemaphoreSlim _loadGate = new(1, 1);

    public async Task<IReadOnlyList<Contact>> GetAllAsync(CancellationToken ct = default) => await LoadAsync(ct);

    public async Task<IReadOnlyList<Contact>> SearchAsync(string query, int limit = 50, CancellationToken ct = default)
    {
        var all = await LoadAsync(ct);
        if (string.IsNullOrWhiteSpace(query)) return all.Take(limit).ToArray();
        var q = query.Trim();
        var digits = PhoneNumberNormalizer.ToMatchKey(q, settings.Current.DefaultCountryCode);
        return all.Where(c =>
                c.FullName.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
                (c.Company?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false) ||
                (c.Email?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                c.Tags.Any(t => t.Contains(q, StringComparison.CurrentCultureIgnoreCase)) ||
                (digits.Length >= 2 && c.Phones.Any(p => p.NormalizedNumber.Contains(digits, StringComparison.Ordinal))))
            .Take(limit).ToArray();
    }

    public async Task<IReadOnlyList<Contact>> SearchT9Async(string digits, int limit = 20, CancellationToken ct = default)
    {
        if (digits.Length == 0) return [];
        var all = await LoadAsync(ct);
        return all.Where(c => T9.Matches(T9.Encode(c.DisplayName), digits) || c.Phones.Any(p => p.NormalizedNumber.Contains(digits, StringComparison.Ordinal)))
            .OrderByDescending(c => c.IsFavorite)
            .Take(limit).ToArray();
    }

    public async Task<Contact?> GetAsync(long id, CancellationToken ct = default) => (await LoadAsync(ct)).FirstOrDefault(c => c.Id == id);

    public async Task<Contact?> FindByNumberAsync(string number, CancellationToken ct = default)
    {
        await LoadAsync(ct);
        var key = PhoneNumberNormalizer.ToMatchKey(number, settings.Current.DefaultCountryCode);
        if (key.Length == 0) return null;
        var map = _byNumber!;
        if (map.TryGetValue(key, out var c)) return c;
        // Fallback: suffix match on the last 9 digits (handles +972 / 0 / extension prefix variations).
        if (key.Length >= 9)
        {
            var tail = key[^9..];
            return map.FirstOrDefault(kv => kv.Key.Length >= 9 && kv.Key.EndsWith(tail, StringComparison.Ordinal)).Value;
        }
        return null;
    }

    public async Task<IReadOnlyList<Contact>> GetFavoritesAsync(CancellationToken ct = default) =>
        (await LoadAsync(ct)).Where(c => c.IsFavorite).OrderBy(c => c.FavoriteOrder).ThenBy(c => c.DisplayName).ToArray();

    public async Task<long> SaveAsync(Contact contact, CancellationToken ct = default)
    {
        var cc = settings.Current.DefaultCountryCode;
        await using var c = await db.OpenAsync(ct);
        await using var tx = c.BeginTransaction();
        await using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = contact.Id == 0
                ? """
                  INSERT INTO contacts(first_name,last_name,company,job_title,email,sip_uri,notes,photo_path,is_favorite,favorite_order,groups_json,tags_json,t9,external_id,source,updated_at)
                  VALUES($fn,$ln,$co,$jt,$em,$sip,$no,$ph,$fav,$fo,$gr,$tg,$t9,$ext,$src,$up); SELECT last_insert_rowid();
                  """
                : """
                  UPDATE contacts SET first_name=$fn,last_name=$ln,company=$co,job_title=$jt,email=$em,sip_uri=$sip,notes=$no,photo_path=$ph,
                  is_favorite=$fav,favorite_order=$fo,groups_json=$gr,tags_json=$tg,t9=$t9,external_id=$ext,source=$src,updated_at=$up WHERE id=$id; SELECT $id;
                  """;
            cmd.Parameters.AddWithValue("$id", contact.Id);
            cmd.Parameters.AddWithValue("$fn", contact.FirstName);
            cmd.Parameters.AddWithValue("$ln", contact.LastName);
            cmd.Parameters.AddWithValue("$co", (object?)contact.Company ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$jt", (object?)contact.JobTitle ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$em", (object?)contact.Email ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$sip", (object?)contact.SipUri ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$no", (object?)contact.Notes ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$ph", (object?)contact.PhotoPath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$fav", contact.IsFavorite ? 1 : 0);
            cmd.Parameters.AddWithValue("$fo", contact.FavoriteOrder);
            cmd.Parameters.AddWithValue("$gr", JsonSerializer.Serialize(contact.Groups));
            cmd.Parameters.AddWithValue("$tg", JsonSerializer.Serialize(contact.Tags));
            cmd.Parameters.AddWithValue("$t9", T9.Encode(contact.DisplayName));
            cmd.Parameters.AddWithValue("$ext", (object?)contact.ExternalId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$src", contact.Source);
            cmd.Parameters.AddWithValue("$up", DateTimeOffset.UtcNow.ToString("O"));
            contact.Id = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
        }
        await using (var del = c.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM contact_phones WHERE contact_id=$id";
            del.Parameters.AddWithValue("$id", contact.Id);
            await del.ExecuteNonQueryAsync(ct);
        }
        foreach (var p in contact.Phones.Where(p => !string.IsNullOrWhiteSpace(p.Number)))
        {
            await using var ins = c.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = "INSERT INTO contact_phones(contact_id,number,normalized,label) VALUES($c,$n,$k,$l)";
            ins.Parameters.AddWithValue("$c", contact.Id);
            ins.Parameters.AddWithValue("$n", p.Number.Trim());
            ins.Parameters.AddWithValue("$k", PhoneNumberNormalizer.ToMatchKey(p.Number, cc));
            ins.Parameters.AddWithValue("$l", (int)p.Label);
            await ins.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        Invalidate();
        return contact.Id;
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM contacts WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct);
        Invalidate();
    }

    private void Invalidate() { _cache = null; _byNumber = null; }

    private async Task<IReadOnlyList<Contact>> LoadAsync(CancellationToken ct)
    {
        if (_cache is { } cached) return cached;
        await _loadGate.WaitAsync(ct);
        try
        {
            if (_cache is { } again) return again;
            var map = new Dictionary<long, Contact>();
            await using var c = await db.OpenAsync(ct);
            await using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT id,first_name,last_name,company,job_title,email,sip_uri,notes,photo_path,is_favorite,favorite_order,groups_json,tags_json,external_id,source,updated_at FROM contacts";
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    var contact = new Contact
                    {
                        Id = r.GetInt64(0), FirstName = r.GetString(1), LastName = r.GetString(2), Company = Str(r, 3), JobTitle = Str(r, 4),
                        Email = Str(r, 5), SipUri = Str(r, 6), Notes = Str(r, 7), PhotoPath = Str(r, 8), IsFavorite = r.GetInt32(9) != 0,
                        FavoriteOrder = r.GetInt32(10),
                        Groups = JsonSerializer.Deserialize<List<string>>(r.GetString(11)) ?? [],
                        Tags = JsonSerializer.Deserialize<List<string>>(r.GetString(12)) ?? [],
                        ExternalId = Str(r, 13), Source = r.GetString(14),
                        UpdatedAt = DateTimeOffset.Parse(r.GetString(15), CultureInfo.InvariantCulture),
                    };
                    map[contact.Id] = contact;
                }
            }
            await using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT id,contact_id,number,normalized,label FROM contact_phones";
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    if (map.TryGetValue(r.GetInt64(1), out var owner))
                        owner.Phones.Add(new ContactPhone { Id = r.GetInt64(0), ContactId = owner.Id, Number = r.GetString(2), NormalizedNumber = r.GetString(3), Label = (PhoneLabel)r.GetInt32(4) });
                }
            }
            var list = map.Values.OrderBy(x => x.DisplayName, StringComparer.CurrentCulture).ToArray();
            var byNumber = new Dictionary<string, Contact>();
            foreach (var ct2 in list)
                foreach (var p in ct2.Phones)
                    byNumber.TryAdd(p.NormalizedNumber, ct2);
            _byNumber = byNumber;
            _cache = list;
            return list;
        }
        finally { _loadGate.Release(); }
    }

    private static string? Str(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
}
