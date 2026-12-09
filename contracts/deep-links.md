# Setup and dial links (all platforms)

## Account setup
| Link | Where it opens |
|---|---|
| `https://ivr.top/dialer/windows?user=101&pass=SECRET` | MSIX: directly in the app. Otherwise: the static page, which forwards to the link below |
| `https://ivr.top/dialer/mac?user=101&pass=SECRET` | Same parameters. Mac: the static page `web1/dialer/mac/index.html` (in the repository; on the live site after owner approval) forwards to the link below; Universal Links later. Both apps accept both paths when a link is pasted |
| `ivrtop-dialer://setup?user=101&pass=SECRET` | The app (registered scheme) |

Parameters: `user`/`u` (required), `pass`/`p` (required), `domain`/`d` (default `sip.ivr.top`), `name`/`n`, `auth`/`a`,
`transport`/`t` (`auto`/`tls`/`tcp`/`udp`), `port`, `proxy`.
Several accounts: suffix 2…10 (`user2`, `pass2`, `domain2`, …). Extra accounts without a domain inherit the first one's.
Every link **adds** accounts. An existing user@domain is **updated**. Nothing is saved without the user's confirmation in the app.

## Dialing
| Link | Action |
|---|---|
| `ivrtop-dialer://call?number=0501234567[&account=<uuid>]` | Fills in the number. **Never dials on its own** |
| `tel:` · `sip:` · `sips:` · `callto:` | Same |
| `ivrtop-dialer://contact?number=…` / `ivrtop-dialer://open` | Contact search / open the app |

## Rejected
- Links over 2048 characters (4096 for a pasted setup link).
- A password on any action other than setup.
- An https link to another host or path.
- Invalid fields: host, user containing `<>"@:;`, port, transport.

## Test vectors
`test-vectors/*.json` hold the expected results (accounts, error codes, dial numbers, redaction). Windows and Mac tests both run them.
Change a rule here, in the vectors, and in both parsers together.
