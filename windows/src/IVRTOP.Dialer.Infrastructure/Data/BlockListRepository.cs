using System.Globalization;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Domain;

namespace IVRTOP.Dialer.Infrastructure.Data;

public sealed class BlockListRepository(Database db) : IBlockListRepository
{
    private volatile IReadOnlyList<BlockRule>? _cache;

    public async Task<IReadOnlyList<BlockRule>> GetAllAsync(CancellationToken ct = default)
    {
        if (_cache is { } c0) return c0;
        var list = new List<BlockRule>();
        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id,kind,pattern,note,is_allow,scope,created_at FROM block_rules ORDER BY created_at DESC";
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new BlockRule
            {
                Id = r.GetInt64(0), Kind = (BlockRuleKind)r.GetInt32(1), Pattern = r.GetString(2), Note = r.IsDBNull(3) ? null : r.GetString(3),
                IsAllow = r.GetInt32(4) != 0, Scope = r.GetString(5), CreatedAt = DateTimeOffset.Parse(r.GetString(6), CultureInfo.InvariantCulture),
            });
        }
        _cache = list;
        return list;
    }

    public async Task<long> AddAsync(BlockRule rule, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO block_rules(kind,pattern,note,is_allow,scope,created_at) VALUES($k,$p,$n,$a,$s,$t); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$k", (int)rule.Kind);
        cmd.Parameters.AddWithValue("$p", rule.Pattern);
        cmd.Parameters.AddWithValue("$n", (object?)rule.Note ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$a", rule.IsAllow ? 1 : 0);
        cmd.Parameters.AddWithValue("$s", rule.Scope);
        cmd.Parameters.AddWithValue("$t", rule.CreatedAt.ToString("O"));
        rule.Id = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
        _cache = null;
        return rule.Id;
    }

    public async Task RemoveAsync(long id, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM block_rules WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct);
        _cache = null;
    }

    public async Task LogBlockedAsync(string number, Guid accountId, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO blocked_calls(number,account_id,at) VALUES($n,$a,$t)";
        cmd.Parameters.AddWithValue("$n", number);
        cmd.Parameters.AddWithValue("$a", accountId.ToString());
        cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
