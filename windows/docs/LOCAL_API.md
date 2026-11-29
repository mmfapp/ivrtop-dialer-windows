# Local API (for CRMs and desktop tools)

Off by default. Enable it in Settings → Integrations → "Local API for other apps".

## Transport
Windows named pipe: `\\.\pipe\ivrtop-dialer-<user SID>`
- ACL: the current user only (+ `PipeOptions.CurrentUserOnly`), with an explicit NETWORK deny. No TCP port, so no browser access, CSRF or DNS rebinding.
- UTF-8 JSON, **one message per line**. 64 KB per message max, 20 requests/second per connection, 8 concurrent connections.

## Pairing
```jsonc
→ {"id":1,"method":"hello","params":{"clientId":"acme-crm","name":"Acme CRM"}}
   // the dialer shows the user an approval dialog: app name, id, process path, "allow auto-dial" (off by default)
← {"id":1,"result":{"authenticated":true,"token":"<save this>","allowAutoDial":false}}
// later connections:
→ {"id":1,"method":"hello","params":{"clientId":"acme-crm","name":"Acme CRM","token":"<saved>"}}
← {"id":1,"result":{"authenticated":true,"allowAutoDial":false}}
```
The token is returned **once** and stored in the dialer only as SHA-256. Revoke under Settings → Local API → "Revoke".

## Methods
| Method | params | Result |
|---|---|---|
| `dialer.open` | — | Opens the dialer |
| `dialer.prefill` | `number`, `accountId?` | Fills in the number (the user presses Call) |
| `call.make` | `number`, `accountId?` | With auto-dial permission: `{placed:true, callId}`; otherwise fills in only → `{placed:false, reason:"user_confirmation_required"}` |
| `call.hangup` | `callId` | Requires auto-dial permission |
| `accounts.status` | — | `[{accountId,name,number,state,isDefault}]` (never passwords) |
| `calls.list` | — | Active calls |
| `contact.show` | `number` | Opens contacts filtered by the number |
| `events.subscribe` | — | Starts receiving events |

## Events
```json
{"event":"call.incoming","at":"2026-11-26T09:12:03Z","data":{"callId":"…","sipCallId":"…","direction":"in","remote":"0501234567","name":"Moshe","accountId":"…","account":"Office","accountUser":"101","outcome":"Unknown","durationSec":"0"}}
```
`call.incoming` `call.ringing` `call.answered` `call.ended` `call.missed` `call.failed` `account.registered` `account.disconnected` `dnd.changed`

## Errors
`unauthorized` `forbidden` `denied` `pairing_limit` `bad_json` `bad_client_id` `bad_number` `bad_call_id` `unknown_method` `rate_limited` `internal_error`

## PowerShell example
```powershell
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$p = New-Object IO.Pipes.NamedPipeClientStream('.', "ivrtop-dialer-$sid", 'InOut')
$p.Connect(2000); $w = New-Object IO.StreamWriter($p); $r = New-Object IO.StreamReader($p); $w.AutoFlush = $true
$w.WriteLine('{"id":1,"method":"hello","params":{"clientId":"ps-test","name":"PowerShell"}}'); $r.ReadLine()
$w.WriteLine('{"id":2,"method":"dialer.prefill","params":{"number":"0501234567"}}'); $r.ReadLine()
```

## Local HTTP API
Not implemented, deliberately: it increases the attack surface (browsers). If a real need arises, it must listen on loopback only,
validate `Host` (DNS rebinding), require a token in a header (not a cookie), and send no CORS headers.
