# IVRTOP Dialer – shared contracts

| File | What it defines |
|---|---|
| `deep-links.md` | The setup link `https://ivr.top/dialer/windows?user=…&pass=…` (also `/dialer/mac`) and the `ivrtop-dialer://` scheme (identical on every platform) |
| `test-vectors/*.json` | Expected results for setup links, activation links, phone numbers, log redaction, the incoming-call policy (block list, DND), contact import / export (CSV, vCard) and T9 name search. Run by the Windows tests (`SharedVectorsTests.cs`) and the Mac tests (`mac/Packages/IVRTOPCore`): a parsing or policy change must pass on both |
| `local-api.schema.json` | The Windows-only local integration protocol (named pipe) for CRMs and desktop tools |

There is no backend. If one is added in the future, its API contract will live here before any code is written.
