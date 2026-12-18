using System.Globalization;
using System.Text;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Phone;
using IVRTOP.Dialer.Domain;
using Microsoft.Data.Sqlite;

namespace IVRTOP.Dialer.Infrastructure.Data;

public sealed class CallHistoryRepository(Database db, ISettingsStore settings) : ICallHistoryRepository
{
    public event EventHandler? Changed;

    public async Task<long> AddAsync(CallRecord r, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO call_history(sip_call_id,pbx_unique_id,account_id,direction,outcome,remote_number,remote_normalized,remote_name,contact_id,
                                     started_at,answered_at,ended_at,sip_status,end_reason,seen,source)
            VALUES($cid,$pbx,$acc,$dir,$out,$num,$norm,$name,$contact,$start,$ans,$end,$st,$reason,$seen,$src)
            ON CONFLICT DO NOTHING
            RETURNING id;
            """;
        Bind(cmd, r);
        // RETURNING yields no row when the unique Call-ID index rejected a duplicate.
        var id = await cmd.ExecuteScalarAsync(ct);
        r.Id = id is null or DBNull ? 0 : Convert.ToInt64(id, CultureInfo.InvariantCulture);
        Changed?.Invoke(this, EventArgs.Empty);
        return r.Id;
    }

    public async Task UpdateAsync(CallRecord r, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            UPDATE call_history SET sip_call_id=COALESCE($cid,sip_call_id), pbx_unique_id=COALESCE($pbx,pbx_unique_id), outcome=$out, remote_name=$name,
                contact_id=$contact, answered_at=$ans, ended_at=$end, sip_status=$st, end_reason=$reason, seen=$seen
            WHERE id=$id
            """;
        Bind(cmd, r);
        cmd.Parameters.AddWithValue("$id", r.Id);
        await cmd.ExecuteNonQueryAsync(ct);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task<IReadOnlyList<CallRecord>> QueryAsync(CallHistoryFilter f, CancellationToken ct = default)
    {
        var sql = new StringBuilder("SELECT id,sip_call_id,pbx_unique_id,account_id,direction,outcome,remote_number,remote_name,contact_id,started_at,answered_at,ended_at,sip_status,end_reason,seen,source FROM call_history WHERE 1=1");
        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        if (f.Direction is { } d) { sql.Append(" AND direction=$dir"); cmd.Parameters.AddWithValue("$dir", (int)d); }
        if (f.Outcome is { } o) { sql.Append(" AND outcome=$out"); cmd.Parameters.AddWithValue("$out", (int)o); }
        if (f.AccountId is { } a) { sql.Append(" AND account_id=$acc"); cmd.Parameters.AddWithValue("$acc", a.ToString()); }
        if (f.From is { } from) { sql.Append(" AND started_at >= $from"); cmd.Parameters.AddWithValue("$from", from.UtcDateTime.ToString("O")); }
        if (f.To is { } to) { sql.Append(" AND started_at < $to"); cmd.Parameters.AddWithValue("$to", to.UtcDateTime.ToString("O")); }
        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            var digits = PhoneNumberNormalizer.ToMatchKey(f.Search, settings.Current.DefaultCountryCode);
            sql.Append(" AND (remote_name LIKE $q ESCAPE '\\'" + (digits.Length > 0 ? " OR remote_normalized LIKE $d ESCAPE '\\'" : "") + ")");
            cmd.Parameters.AddWithValue("$q", "%" + EscapeLike(f.Search.Trim()) + "%");
            if (digits.Length > 0) cmd.Parameters.AddWithValue("$d", "%" + EscapeLike(digits) + "%");
        }
        sql.Append(" ORDER BY started_at DESC LIMIT $lim OFFSET $off");
        cmd.Parameters.AddWithValue("$lim", Math.Clamp(f.Limit, 1, 5000));
        cmd.Parameters.AddWithValue("$off", Math.Max(0, f.Offset));
        cmd.CommandText = sql.ToString();

        var list = new List<CallRecord>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(Read(r));
        return list;
    }

    public async Task<CallRecord?> GetLastOutgoingAsync(CancellationToken ct = default) =>
        (await QueryAsync(new CallHistoryFilter(Direction: CallDirection.Outgoing, Limit: 1), ct)) is [var first, ..] ? first : null;

    public async Task<int> CountUnseenMissedAsync(CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM call_history WHERE outcome=$m AND seen=0";
        cmd.Parameters.AddWithValue("$m", (int)CallOutcome.Missed);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
    }

    public async Task MarkMissedSeenAsync(CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE call_history SET seen=1 WHERE seen=0";
        await cmd.ExecuteNonQueryAsync(ct);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task DeleteAsync(IEnumerable<long> ids, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        await using var tx = c.BeginTransaction();
        foreach (var id in ids)
        {
            await using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM call_history WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task ClearAsync(CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM call_history";
        await cmd.ExecuteNonQueryAsync(ct);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// CDR merge: if a local row with the same SIP Call-ID or PBX unique id exists, enrich it
    /// (PBX timing is authoritative); otherwise insert as source='cdr'. Never creates duplicates.
    /// </summary>
    public async Task<bool> UpsertFromCdrAsync(CallRecord r, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        await using (var find = c.CreateCommand())
        {
            find.CommandText = "SELECT id FROM call_history WHERE (sip_call_id IS NOT NULL AND sip_call_id=$cid) OR (pbx_unique_id IS NOT NULL AND pbx_unique_id=$pbx) LIMIT 1";
            find.Parameters.AddWithValue("$cid", (object?)r.SipCallId ?? DBNull.Value);
            find.Parameters.AddWithValue("$pbx", (object?)r.PbxUniqueId ?? DBNull.Value);
            var existing = await find.ExecuteScalarAsync(ct);
            if (existing is long id)
            {
                await using var upd = c.CreateCommand();
                upd.CommandText = "UPDATE call_history SET pbx_unique_id=COALESCE(pbx_unique_id,$pbx), answered_at=COALESCE($ans,answered_at), ended_at=COALESCE($end,ended_at) WHERE id=$id";
                upd.Parameters.AddWithValue("$pbx", (object?)r.PbxUniqueId ?? DBNull.Value);
                upd.Parameters.AddWithValue("$ans", (object?)r.AnsweredAt?.UtcDateTime.ToString("O") ?? DBNull.Value);
                upd.Parameters.AddWithValue("$end", (object?)r.EndedAt?.UtcDateTime.ToString("O") ?? DBNull.Value);
                upd.Parameters.AddWithValue("$id", id);
                await upd.ExecuteNonQueryAsync(ct);
                return false;
            }
        }
        r.Source = "cdr";
        r.Seen = true;
        await AddAsync(r, ct);
        return true;
    }

    private void Bind(SqliteCommand cmd, CallRecord r)
    {
        cmd.Parameters.AddWithValue("$cid", (object?)r.SipCallId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$pbx", (object?)r.PbxUniqueId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$acc", r.AccountId.ToString());
        cmd.Parameters.AddWithValue("$dir", (int)r.Direction);
        cmd.Parameters.AddWithValue("$out", (int)r.Outcome);
        cmd.Parameters.AddWithValue("$num", r.RemoteNumber);
        cmd.Parameters.AddWithValue("$norm", PhoneNumberNormalizer.ToMatchKey(r.RemoteNumber, settings.Current.DefaultCountryCode));
        cmd.Parameters.AddWithValue("$name", (object?)r.RemoteDisplayName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$contact", (object?)r.ContactId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$start", r.StartedAt.UtcDateTime.ToString("O"));
        cmd.Parameters.AddWithValue("$ans", (object?)r.AnsweredAt?.UtcDateTime.ToString("O") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$end", (object?)r.EndedAt?.UtcDateTime.ToString("O") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$st", r.SipStatusCode);
        cmd.Parameters.AddWithValue("$reason", (object?)r.EndReason ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$seen", r.Seen ? 1 : 0);
        cmd.Parameters.AddWithValue("$src", r.Source);
    }

    private static CallRecord Read(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        SipCallId = r.IsDBNull(1) ? null : r.GetString(1),
        PbxUniqueId = r.IsDBNull(2) ? null : r.GetString(2),
        AccountId = Guid.Parse(r.GetString(3)),
        Direction = (CallDirection)r.GetInt32(4),
        Outcome = (CallOutcome)r.GetInt32(5),
        RemoteNumber = r.GetString(6),
        RemoteDisplayName = r.IsDBNull(7) ? null : r.GetString(7),
        ContactId = r.IsDBNull(8) ? null : r.GetInt64(8),
        StartedAt = Date(r.GetString(9)),
        AnsweredAt = r.IsDBNull(10) ? null : Date(r.GetString(10)),
        EndedAt = r.IsDBNull(11) ? null : Date(r.GetString(11)),
        SipStatusCode = r.GetInt32(12),
        EndReason = r.IsDBNull(13) ? null : r.GetString(13),
        Seen = r.GetInt32(14) != 0,
        Source = r.GetString(15),
    };

    private static DateTimeOffset Date(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
    private static string EscapeLike(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
