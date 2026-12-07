using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.Json;
using Atoll.Core.Localization;

namespace Atoll.Core.Plugins;

/// <summary>
/// The signature of a plugin catalog (docs/SECURITY.md, S4): <c>index.json.sig</c> next to <c>index.json</c>
/// holds an ECDSA P-256 / SHA-256 signature of the index's exact bytes, made with the catalog owner's private
/// key; the IDE knows the public keys it trusts (<see cref="TrustedKeys"/>). Whoever changes the catalog on
/// GitHub (a stolen account, a forged response) cannot make a valid signature without the key, which never
/// leaves the owner's computer. ECDSA P-256 rather than Ed25519: .NET 10 has no Ed25519, and no third-party
/// cryptography is wanted for this.
/// </summary>
public static class CatalogSignature
{
    public const string Algorithm = "ECDSA-P256-SHA256";

    /// <summary>The signature file is the index's address with this added.</summary>
    public const string Suffix = ".sig";

    /// <summary>A signature file is small; anything bigger is not one.</summary>
    public const int MaxSignatureBytes = 16 * 1024;

    /// <summary>
    /// Public keys (SubjectPublicKeyInfo, base64) whose signatures the IDE accepts for remote catalogs: the
    /// official catalog's key. A new key is added here before the old one stops being used, so IDEs already
    /// out keep working through the change.
    /// </summary>
    public static IReadOnlyList<string> TrustedKeys { get; } =
    [
        // The official catalog atoll-ide/plugins, key a4233806eeb6e0f2 (made 07.12.2026, tools/CatalogSigner).
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE1mOXWQIqodu1uZxUBT3lHNtAgH+CzUaEr727iB/+/19Lq5A4oNMio0RQhPNGwDi5yGzqInyBSHMm0zjw1LjXXA==",
    ];

    private sealed record SignatureFile(int Format, string Algorithm, string KeyId, string Signature);

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    /// <summary>A short name of a public key: the first 16 hex characters of the SHA-256 of its bytes.</summary>
    public static string KeyId(byte[] subjectPublicKeyInfo) => Convert.ToHexStringLower(SHA256.HashData(subjectPublicKeyInfo))[..16];

    /// <summary>The text of <c>index.json.sig</c> for <paramref name="index"/>, signed with <paramref name="key"/>.</summary>
    public static string Create(byte[] index, ECDsa key)
    {
        var signature = key.SignData(index, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var file = new SignatureFile(1, Algorithm, KeyId(key.ExportSubjectPublicKeyInfo()), Convert.ToBase64String(signature));
        return JsonSerializer.Serialize(file, Json) + "\n";
    }

    /// <summary>
    /// Checks that <paramref name="signatureText"/> is a signature of exactly <paramref name="index"/> by one of
    /// <paramref name="trustedKeys"/>. Returns null when it is, otherwise why not (for the user).
    /// </summary>
    public static string? Verify(byte[] index, string signatureText, IReadOnlyList<string> trustedKeys)
    {
        SignatureFile? file;
        try
        {
            file = JsonSerializer.Deserialize<SignatureFile>(signatureText, Json);
        }
        catch (JsonException)
        {
            return L.T("signature.damaged", "the signature file is damaged");
        }

        if (file is null || file.Format != 1 || file.Algorithm != Algorithm || string.IsNullOrEmpty(file.Signature))
        {
            return L.T("signature.unknownFormat", "the signature file has an unknown format");
        }

        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(file.Signature);
        }
        catch (FormatException)
        {
            return L.T("signature.damaged", "the signature file is damaged");
        }

        foreach (var trusted in trustedKeys)
        {
            byte[] spki;
            try
            {
                spki = Convert.FromBase64String(trusted);
            }
            catch (FormatException)
            {
                continue;
            }

            if (!string.Equals(KeyId(spki), file.KeyId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            using var key = ECDsa.Create();
            try
            {
                key.ImportSubjectPublicKeyInfo(spki, out _);
            }
            catch (CryptographicException)
            {
                continue;
            }

            return key.VerifyData(index, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
                ? null
                : L.T("signature.mismatch", "the signature does not match: the plugin list was changed after signing");
        }

        return trustedKeys.Count == 0
            ? L.T("signature.noKey", "this IDE build has no catalog key")
            : L.T("signature.unknownKey", "the catalog is signed with an unknown key");
    }

    /// <summary>The public key of <paramref name="key"/> as it goes into <see cref="TrustedKeys"/>.</summary>
    public static string PublicKeyText(ECDsa key) => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());

    /// <summary>A catalog fetched from the network must be signed; one in a folder on this computer may be unsigned (for testing plugins).</summary>
    public static bool IsRemote(string indexUrl) =>
        Uri.TryCreate(indexUrl, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http";
}
