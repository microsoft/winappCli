// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Security.Cryptography;
using System.Text;

namespace WinAppMigration.Enforcement;

internal static class DevelopmentLaunchSeal
{
    // Preserve the key identity used by existing development launch records.
    private const string KeyName = "WinAppMigration.StateClosure.v1";
    private static readonly Lock KeyLock = new();

    internal static (string Seal, string PublicKey) SignDocument(string domain, string payload)
    {
        try
        {
            using var key = OpenKey();
            using var signer = new ECDsaCng(key);
            return (
                Convert.ToBase64String(signer.SignData(
                    Encoding.UTF8.GetBytes(domain + "\n" + payload), HashAlgorithmName.SHA256)),
                Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo()));
        }
        catch (CryptographicException exception)
        {
            throw new InvalidDataException(
                "The Windows user development-launch signing key could not be created or used.", exception);
        }
    }

    internal static bool VerifyDocument(string domain, string payload, string? seal, string? publicKey)
    {
        if (string.IsNullOrEmpty(seal) || string.IsNullOrEmpty(publicKey))
        {
            return false;
        }

        try
        {
            using var key = CngKey.Open(KeyName);
            using var verifier = new ECDsaCng(key);
            if (!CryptographicOperations.FixedTimeEquals(
                    verifier.ExportSubjectPublicKeyInfo(), Convert.FromBase64String(publicKey)))
            {
                return false;
            }

            return verifier.VerifyData(Encoding.UTF8.GetBytes(domain + "\n" + payload),
                Convert.FromBase64String(seal), HashAlgorithmName.SHA256);
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
            return false;
        }
    }

    private static CngKey OpenKey()
    {
        lock (KeyLock)
        {
            if (CngKey.Exists(KeyName))
            {
                return CngKey.Open(KeyName);
            }

            try
            {
                return CngKey.Create(CngAlgorithm.ECDsaP256, KeyName, new CngKeyCreationParameters
                {
                    ExportPolicy = CngExportPolicies.None,
                    KeyUsage = CngKeyUsages.Signing
                });
            }
            catch (CryptographicException) when (CngKey.Exists(KeyName))
            {
                return CngKey.Open(KeyName);
            }
        }
    }
}
