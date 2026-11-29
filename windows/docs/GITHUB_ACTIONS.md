# GitHub Actions

> The workflows have not run yet: there is no Git repository or GitHub remote connected.

## windows-ci.yml (push to main / PR touching windows/**)
| Job | Runner | Steps |
|---|---|---|
| build (matrix x64, ARM64) | windows-2025 | checkout → setup-dotnet (global.json) → **pjproject cache** (key: version + config_site.h + script) → build-pjsip (cache miss only) → build.ps1 (native + .NET + tests on x64) → vulnerable-package check → upload TRX |

## windows-release.yml (tag `v*` or manual)
- `v1.2.3` → stable; `v1.3.0-beta.1` → beta.
- `environment: production-signing` → **manual approval** before signing.
- Azure Trusted Signing via OIDC (`vars.AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`, `AZURE_TRUSTED_SIGNING_DLIB`) + `installer/trusted-signing.json`.
- `release.ps1` → Velopack Setup + feed, MSIX, SHA256SUMS.
- Feed manifest signing with `secrets.FEED_SIGNING_KEY_PEM` (skipped if missing).
- Artifacts + GitHub Release (prerelease for beta).

## Required secrets and variables
| Name | Type | Contents |
|---|---|---|
| `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID` | vars | Federated identity for Trusted Signing |
| `AZURE_TRUSTED_SIGNING_DLIB` | vars | Path to `Azure.CodeSigning.Dlib.dll` on the runner (install it in a step if needed) |
| `FEED_SIGNING_KEY_PEM` | secret | ECDSA private key |
| `FEED_SIGNING_KEY_ID` | vars | e.g. `ivrtop-2026-01` |

No passwords, PFX files or private keys belong in the repository.

## Uploading to the server
The feed (`artifacts/feed/<channel>/`) and the installers are uploaded to `ivr.top/dialer/windows/` (`releases/`, `downloads/`) (rsync/scp from a release step, or manually).
That step isn't automated yet (TODO) because it needs server access.
