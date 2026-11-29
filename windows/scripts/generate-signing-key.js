'use strict';

/**
 * Generates the ECDSA P-256 key pair used to sign the update-feed manifest.
 *  - PRIVATE key → GitHub secret FEED_SIGNING_KEY_PEM. Never commit it.
 *  - PUBLIC SPKI (base64) → paste into windows/src/IVRTOP.Dialer.Security/SignatureVerifier.cs (TrustedKeys)
 *
 */
const crypto = require('crypto');

const { privateKey, publicKey } = crypto.generateKeyPairSync('ec', { namedCurve: 'P-256' });
const kid = process.argv[2] || `ivrtop-${new Date().toISOString().slice(0, 7)}`;

console.log(`# Key id: ${kid}\n`);
console.log('# SIGNING_KEY_PEM (secret!):');
console.log(privateKey.export({ type: 'pkcs8', format: 'pem' }));
console.log('# Public key SPKI base64 (embed in apps):');
console.log(publicKey.export({ type: 'spki', format: 'der' }).toString('base64'));
