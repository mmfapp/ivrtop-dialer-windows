/*
 * ivr_sysroots_apple.c - load the macOS system trust anchors into libre's OpenSSL context.
 * NOT YET BUILT OR TESTED (needs a Mac). Link with -framework Security -framework CoreFoundation.
 * TODO(spike): compare with verifying the server chain through SecTrustEvaluateWithError instead,
 * which would also honour user-installed and MDM trust settings.
 */
#include <Security/Security.h>
#include <stdlib.h>
#include <re.h>

int ivr_load_system_roots(struct tls *tls)
{
    CFArrayRef anchors = NULL;
    int added = 0;

    if (SecTrustCopyAnchorCertificates(&anchors) != errSecSuccess || !anchors) return ENOENT;

    for (CFIndex i = 0; i < CFArrayGetCount(anchors); i++) {
        SecCertificateRef c = (SecCertificateRef)CFArrayGetValueAtIndex(anchors, i);
        CFDataRef der = SecCertificateCopyData(c);
        if (!der) continue;
        const uint8_t *p = CFDataGetBytePtr(der);
        size_t n = (size_t)CFDataGetLength(der);
        size_t b64len = (n + 2) / 3 * 4 + 1, pemlen = b64len + b64len / 64 + 64;
        char *b64 = malloc(b64len), *pem = malloc(pemlen);
        if (b64 && pem && 0 == base64_encode(p, n, b64, &b64len)) {
            size_t o = 0;
            o += (size_t)re_snprintf(pem + o, pemlen - o, "-----BEGIN CERTIFICATE-----\n");
            for (size_t k = 0; k < b64len; k += 64)
                o += (size_t)re_snprintf(pem + o, pemlen - o, "%b\n", b64 + k, b64len - k < 64 ? b64len - k : 64);
            re_snprintf(pem + o, pemlen - o, "-----END CERTIFICATE-----\n");
            if (0 == tls_add_capem(tls, pem)) added++;
        }
        free(b64);
        free(pem);
        CFRelease(der);
    }
    CFRelease(anchors);
    return added > 0 ? 0 : ENOENT;
}
