/*
 * ivr_sysroots_win.c - load the Windows "ROOT" certificate store into libre's OpenSSL context.
 * Spike only: lets the baresip engine be tested on Windows with real certificate verification (CLAUDE.md rule 5).
 */
#include <re.h>          /* first: pulls in winsock2.h */
#include <windows.h>
#include <wincrypt.h>
#include <stdlib.h>

int ivr_load_system_roots(struct tls *tls)
{
    HCERTSTORE store;
    PCCERT_CONTEXT cert = NULL;
    int added = 0;

    store = CertOpenSystemStoreW(0, L"ROOT");
    if (!store) return ENOENT;

    while ((cert = CertEnumCertificatesInStore(store, cert)) != NULL) {
        size_t b64len = (cert->cbCertEncoded + 2) / 3 * 4 + 1;
        size_t pemlen = b64len + b64len / 64 + 64;
        char *b64 = malloc(b64len), *pem = malloc(pemlen);
        if (b64 && pem && 0 == base64_encode(cert->pbCertEncoded, cert->cbCertEncoded, b64, &b64len)) {
            size_t o = 0;
            o += (size_t)re_snprintf(pem + o, pemlen - o, "-----BEGIN CERTIFICATE-----\n");
            for (size_t i = 0; i < b64len; i += 64)
                o += (size_t)re_snprintf(pem + o, pemlen - o, "%b\n", b64 + i, b64len - i < 64 ? b64len - i : 64);
            re_snprintf(pem + o, pemlen - o, "-----END CERTIFICATE-----\n");
            if (0 == tls_add_capem(tls, pem)) added++;
        }
        free(b64);
        free(pem);
    }
    CertCloseStore(store, 0);
    return added > 0 ? 0 : ENOENT;
}
