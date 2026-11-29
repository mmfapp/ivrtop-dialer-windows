using System.Globalization;
using IVRTOP.Dialer.Domain;

namespace IVRTOP.Dialer.Infrastructure.Data;

public sealed class LocalApiClientRepository(Database db)
{
    public async Task<IReadOnlyList<LocalApiClient>> GetAllAsync()
    {
        var list = new List<LocalApiClient>();
        await using var c = await db.OpenAsync();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT client_id,display_name,token_hash,allow_autodial,allow_events,approved_at,last_seen_at FROM local_api_clients";
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            list.Add(new LocalApiClient
            {
                ClientId = r.GetString(0), DisplayName = r.GetString(1), TokenHash = r.GetString(2),
                AllowAutoDial = r.GetInt32(3) != 0, AllowEvents = r.GetInt32(4) != 0,
                ApprovedAt = DateTimeOffset.Parse(r.GetString(5), CultureInfo.InvariantCulture),
                LastSeenAt = r.IsDBNull(6) ? null : DateTimeOffset.Parse(r.GetString(6), CultureInfo.InvariantCulture),
            });
        }
        return list;
    }

    public async Task UpsertAsync(LocalApiClient client)
    {
        await using var c = await db.OpenAsync();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO local_api_clients(client_id,display_name,token_hash,allow_autodial,allow_events,approved_at,last_seen_at)
            VALUES($id,$n,$h,$ad,$ev,$ap,$ls)
            ON CONFLICT(client_id) DO UPDATE SET display_name=$n, token_hash=$h, allow_autodial=$ad, allow_events=$ev, last_seen_at=$ls
            """;
        cmd.Parameters.AddWithValue("$id", client.ClientId);
        cmd.Parameters.AddWithValue("$n", client.DisplayName);
        cmd.Parameters.AddWithValue("$h", client.TokenHash);
        cmd.Parameters.AddWithValue("$ad", client.AllowAutoDial ? 1 : 0);
        cmd.Parameters.AddWithValue("$ev", client.AllowEvents ? 1 : 0);
        cmd.Parameters.AddWithValue("$ap", client.ApprovedAt.ToString("O"));
        cmd.Parameters.AddWithValue("$ls", (object?)client.LastSeenAt?.ToString("O") ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task RemoveAsync(string clientId)
    {
        await using var c = await db.OpenAsync();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM local_api_clients WHERE client_id=$id";
        cmd.Parameters.AddWithValue("$id", clientId);
        await cmd.ExecuteNonQueryAsync();
    }
}
