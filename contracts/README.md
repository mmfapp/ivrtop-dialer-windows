# IVRTOP Dialer – shared contracts

| File | What it defines |
|---|---|
| `deep-links.md` | The setup link `https://ivr.top/dialer/windows?user=…&pass=…` and the `ivrtop-dialer://` scheme (identical on every platform) |
| `local-api.schema.json` | The Windows-only local integration protocol (named pipe) for CRMs and desktop tools |

There is no backend. If one is added in the future, its API contract will live here before any code is written.
