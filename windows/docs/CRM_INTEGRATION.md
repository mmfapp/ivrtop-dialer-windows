# CRM integration

Settings → Integrations → CRM and Webhooks. Code: `Integrations/Crm/CrmIntegration.cs`, `Core/Integrations/UrlTemplate.cs`.

## Screen-pop (opening a customer card)
- Trigger: never / while ringing / on answer.
- Template: `https://crm.example.com/search?phone={caller}&callid={callId}`
- Variables: `{caller}` `{callee}` `{remote}` `{name}` `{callId}` `{account}` `{accountUser}` `{direction}` `{timestamp}`. Every value is URL-encoded.
- **Security:** https only, the host must be on the "Allowed hosts" list (wildcards like `*.example.com` allowed), no user:password in the URL,
  unknown variables are rejected when saving, and secrets are never available as variables.

## Webhooks
POST JSON on call start (incoming/answered) and/or call end (ended/missed/failed):
```http
POST /hooks/ivrtop HTTP/1.1
Content-Type: application/json
X-IVRTOP-Event: call.ended
X-IVRTOP-Timestamp: 1764148323
X-IVRTOP-Signature: sha256=<hex HMAC-SHA256(secret, timestamp + "." + body)>

{"event":"call.ended","at":"…","data":{"callId":"…","direction":"in","remote":"0501234567","durationSec":"94",…}}
```
Receiver checks: compute the HMAC with the same secret (stored on the client in DPAPI) and reject timestamps older than 5 minutes (replay).
5 s timeout, fire-and-forget: a slow CRM never delays call handling.

## Recording links
With server-side recording (Asterisk MixMonitor), the link to the recording should come from the CRM / PBX via `PbxCallId` / `X-IVRTOP-CallId`,
not from the client.

## Local API
For desktop apps that want deeper integration (two-way control): LOCAL_API.md.
