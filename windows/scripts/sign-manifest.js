'use strict';

/**
 * Signs an arbitrary JSON document as an envelope (used by CI to sign the update feed manifest:
 * windows/releases/<channel>/feed-manifest.signed.json).
 *   SIGNING_KEY_PEM="$(cat key.pem)" SIGNING_KEY_ID=ivrtop-2026-01 node windows/scripts/sign-manifest.js input.json > output.signed.json
 * Runs without a database / full server config.
 */
const crypto = require('crypto');
const fs = require('fs');

const pem = process.env.SIGNING_KEY_PEM;
const kid = process.env.SIGNING_KEY_ID || 'ivrtop-2026-01';
if (!pem || !process.argv[2]) { console.error('usage: SIGNING_KEY_PEM=... node sign-manifest.js <file.json>'); process.exit(1); }

const payload = Buffer.from(JSON.stringify(JSON.parse(fs.readFileSync(process.argv[2], 'utf8'))), 'utf8');
const sig = crypto.sign('sha256', payload, { key: pem, dsaEncoding: 'ieee-p1363' });
process.stdout.write(JSON.stringify({ kid, payload: payload.toString('base64url'), sig: sig.toString('base64') }));
