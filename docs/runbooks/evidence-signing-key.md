# Runbook — evidence signing key (M18, SDC-17)

Evidence packs (PDF PAdES-B-B signature and `manifest.sig`) and the daily audit anchors are signed with the tenant's evidence key through
`IEvidenceSigner`. The signer's certificate is published at `GET /api/v1/evidence/signing-certificate` (PEM) and copied into every pack as
`signer.pem`.

## Where the key lives
- **SaaS / dedicated:** a KMS or OpenBao Transit key per tenant (register the KMS-backed `IEvidenceSigner`). The private key never leaves the KMS.
- **Dev / air-gapped on-prem:** the software signer keeps an ECDSA P-384 key per tenant in `aud.signing_key`, wrapped with the tenant DEK
  (kernel keyring, itself wrapped by the master key from the vault). One row per tenant has `retired_at IS NULL`.

## Rotate (yearly, or at once on suspected compromise)
1. Publish the current certificate's fingerprint list (keep every old certificate: old packs stay verifiable with them).
2. Retire the current key: `UPDATE aud.signing_key SET retired_at = now() WHERE tenant_id = '<tenant>' AND retired_at IS NULL;`
   (as `epms_migrator`, with `app.tenant_id` set). The next signature creates a new key and certificate.
3. Export the new certificate (`GET /api/v1/evidence/signing-certificate`) and add it to the published list.
4. Tell auditors: packs made before the rotation verify with `epms-verify pack.zip --cert old.pem`, newer ones with the new certificate.
5. On compromise: also record an incident, regenerate any pack an auditor still relies on, and list the compromised fingerprint as revoked.

Never delete retired rows: they document which certificate signed which period.
