# Code signing

## Requirements
- **Authenticode certificate** for the organisation (Ahavat Israel):
  - **Azure Artifact Signing** (formerly Trusted Signing, ~$9.99/month). Microsoft's docs (checked 2026-11-26) list only the USA,
    Canada, EU and UK, but on 2026-11-27 the portal accepted a Public identity validation for the Israeli organisation
    (account `ahavat-israel`, status *In Progress*). If it completes, this is the path; if it's rejected, fall back to OV below.
    A certificate profile can be created only after the validation is *Completed*.
  - **Current path: an OV certificate from a CA** (DigiCert, Sectigo, SSL.com …, ~$150–300/year, worldwide). Since June 2023 the key
    must live on a hardware token or a cloud HSM, so there is no PFX. Prefer the CA's cloud signing service for CI.
  - EV costs more and no longer bypasses SmartScreen (since 2024). With any certificate, new files may show SmartScreen until reputation builds.
  - Microsoft Store re-signs **MSIX** packages for free. That doesn't cover the EXE installers (Velopack/Inno), which still need our own certificate.
- MSIX: `Publisher` in `Package.appxmanifest` **and** `installer/IVRTOP-Dialer.appinstaller.template` must equal the certificate
  Subject exactly. Today: `CN=Ahavat Israel, O=Ahavat Israel, L=Zefat, C=IL` (matches the test certificate below). When the real
  certificate arrives, copy its Subject verbatim into both files.
- `AuthenticodeVerifier.ExpectedPublisherCn` must equal the certificate CN (today: `Ahavat Israel`).

## Test certificate (internal testing only – NOT for customers)
Self-signed, created 2026-11-26 in `certs/` (the whole folder is git-ignored):
- `ivrtop-test-codesign.pfx` + `ivrtop-test-codesign.pfx.password.txt` – for signing (also in `Cert:\CurrentUser\My`,
  thumbprint `851D4F8F1830431DCE8A69E66700E683D2D380A4`, valid until 2028-11-26).
- `ivrtop-test-codesign.cer` – public part. On each **test** machine import it (as admin) so signed builds/MSIX are trusted:
  `Import-Certificate -FilePath ivrtop-test-codesign.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople`
- Signing locally: set `SIGN_PFX_PATH` / `SIGN_PFX_PASSWORD` for `release.ps1`, or `signtool sign /fd SHA256 /sha1 <thumbprint> …`.
- Customers would still see "Unknown publisher"/SmartScreen – a CA-issued certificate or Azure Trusted Signing is required for release.

## What gets signed
`IVRTOP.Dialer.exe`, `ivrtop_sip.dll`, the Velopack Setup.exe and the packages, MSIX, and the Inno uninstaller (`SignedUninstaller=yes`).
Timestamps: `http://timestamp.acs.microsoft.com` (Trusted Signing) / DigiCert (PFX).

## Data signing (separate from Authenticode)
ECDSA P-256 key for signing the update feed manifest:
```bash
node windows/scripts/generate-signing-key.js ivrtop-2026-01
```
- Private key → `FEED_SIGNING_KEY_PEM` in GitHub Secrets (never in the repository).
- Public key (SPKI base64) → `SignatureVerifier.TrustedKeys`.
- Rotation: add a new `kid`, keep both for one version cycle, then remove the old one.

## CI
`windows-release.yml` runs in a `production-signing` environment with manual approval. Azure login via OIDC (`id-token: write`).
`release.ps1` **refuses** to produce an unsigned Production release.
