// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using Microsoft.Extensions.Logging;
using Spectre.Console.Testing;
using WinApp.Cli.ConsoleTasks;
using WinApp.Cli.Helpers;
using WinApp.Cli.Services;

namespace WinApp.Cli.Tests;

/// <summary>
/// Direct service-level tests for <see cref="CertificateService"/>. These exercise the
/// real certificate-generation flow plus the install / sign / publisher-inference paths,
/// injecting the OS-boundary seams (machine-store add/check, AppxPackaging event-log read)
/// so success and error branches that would otherwise require administrator privileges or a
/// real signing failure are covered without touching real elevation or SDK tools.
/// </summary>
[TestClass]
public class CertificateServiceTests : BaseCommandTests
{
    // ── helpers ─────────────────────────────────────────────────────────

    private (CertificateService svc, ConfigurableBuildToolsService bt, FakeGitignoreService gi) NewService(string? cwd = null)
    {
        var bt = new ConfigurableBuildToolsService();
        var gi = new FakeGitignoreService();
        var dir = cwd ?? _tempDirectory.FullName;
        var svc = new CertificateService(bt, gi, new CurrentDirectoryProvider(dir));
        // Load the install PFX in-memory only so no test ever persists a machine key container.
        // Production keeps the default MachineKeySet|PersistKeySet (see InstallKeyStorageFlags).
        svc.InstallKeyStorageFlags = X509KeyStorageFlags.EphemeralKeySet;
        // Keep generated certificates out of the developer's CurrentUser\My store.
        svc.PersistToCurrentUserStore = false;
        return (svc, bt, gi);
    }

    private static X509Certificate2Collection FindInCurrentUserStore(X509FindType findType, string value)
    {
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        return store.Certificates.Find(findType, value, validOnly: false);
    }

    /// <summary>
    /// Removes exactly the certificates matching <paramref name="thumbprint"/> from CurrentUser\My
    /// and deletes their persisted keys. Keyed by thumbprint so it can never touch real developer state.
    /// </summary>
    private static void RemoveFromCurrentUserStore(string thumbprint)
    {
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        foreach (var cert in store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false))
        {
            using (cert)
            {
                if (cert.GetRSAPrivateKey() is RSACng rsa)
                {
                    using (rsa)
                    {
                        rsa.Key.Delete();
                    }
                }
                store.Remove(cert);
            }
        }
    }

    private static TaskContext MakeContext(LogLevel minLevel, out CapturingLogger<TaskContext> logger)
    {
        var console = new TestConsole();
        logger = new CapturingLogger<TaskContext> { MinLevel = minLevel };
        return new TaskContext(new GroupableTask("cert-test", null), null, console, logger, new Lock());
    }

    private static FileInfo CreatePfx(string dir, string fileName, string subject, string password)
    {
        var path = Path.Join(dir, fileName);
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(2));
        File.WriteAllBytes(path, cert.Export(X509ContentType.Pfx, password));
        return new FileInfo(path);
    }

    private static FileInfo CreateCer(string dir, string fileName, string subject)
    {
        var path = Path.Join(dir, fileName);
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(2));
        // Export the public certificate only (DER), matching `cert generate --export-cer` output.
        File.WriteAllBytes(path, cert.Export(X509ContentType.Cert));
        return new FileInfo(path);
    }

    private static FileInfo CreateManifest(string dir, string fileName, string publisher)
    {
        var path = Path.Join(dir, fileName);
        var xml = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10">
              <Identity Name="Test.App" Publisher="{publisher}" Version="1.0.0.0" />
              <Applications>
                <Application Id="App" />
              </Applications>
            </Package>
            """;
        File.WriteAllText(path, xml);
        return new FileInfo(path);
    }

    // ── GenerateDevCertificateAsync ─────────────────────────────────────

    [TestMethod]
    public async Task GenerateDevCertificateAsync_Success_WritesPfxAndCer()
    {
        var (svc, _, _) = NewService();
        var pfx = new FileInfo(Path.Combine(_tempDirectory.FullName, "gen", "cert.pfx"));

        var result = await svc.GenerateDevCertificateAsync(
            "CN=GenDirectTest", pfx, TestTaskContext, password: "pw", validDays: 5, exportCer: true,
            cancellationToken: TestContext.CancellationToken);

        Assert.IsTrue(File.Exists(pfx.FullName), "PFX should be written");
        Assert.IsNotNull(result.PublicCertificatePath);
        Assert.IsTrue(File.Exists(result.PublicCertificatePath!.FullName), "CER should be written");
        Assert.AreEqual("pw", result.Password);
        Assert.Contains("GenDirectTest", result.SubjectName);
        Assert.IsFalse(result.UpdatedGitignore);

        using var generated = X509CertificateLoader.LoadPkcs12FromFile(pfx.FullName, "pw", X509KeyStorageFlags.EphemeralKeySet);
        Assert.IsTrue(generated.HasPrivateKey, "PFX should carry the private key");
        Assert.IsEmpty(
            FindInCurrentUserStore(X509FindType.FindByThumbprint, generated.Thumbprint),
            "With persistence disabled the certificate must not be added to CurrentUser\\My");
    }

    [TestMethod]
    public async Task GenerateDevCertificateAsync_Default_AddsCertificateToCurrentUserStore()
    {
        var (svc, _, _) = NewService();
        svc.PersistToCurrentUserStore = true;
        var pfx = new FileInfo(Path.Join(_tempDirectory.FullName, "persist.pfx"));

        await svc.GenerateDevCertificateAsync(
            $"CN=WinappPersistTest-{Guid.NewGuid():N}", pfx, TestTaskContext, password: "pw", validDays: 1,
            cancellationToken: TestContext.CancellationToken);

        using var generated = X509CertificateLoader.LoadPkcs12FromFile(pfx.FullName, "pw", X509KeyStorageFlags.EphemeralKeySet);
        try
        {
            var inStore = FindInCurrentUserStore(X509FindType.FindByThumbprint, generated.Thumbprint);
            Assert.HasCount(1, inStore, "The certificate should be added to CurrentUser\\My");
            Assert.IsTrue(inStore[0].HasPrivateKey, "The store entry should be linked to its persisted private key");
        }
        finally
        {
            RemoveFromCurrentUserStore(generated.Thumbprint);
        }
    }

    [TestMethod]
    public async Task GenerateDevCertificateAsync_WriteFailure_ThrowsInvalidOperation()
    {
        var (svc, _, _) = NewService();
        // Persist so the test proves a failed write does not leave an orphaned store entry.
        svc.PersistToCurrentUserStore = true;
        var subject = $"WinappWriteFail-{Guid.NewGuid():N}";
        // Point the output at the temp directory itself: writing bytes to a directory fails.
        var badOutput = new DirectoryInfo(_tempDirectory.FullName);
        var outputAsFile = new FileInfo(badOutput.FullName);

        try
        {
            var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                svc.GenerateDevCertificateAsync($"CN={subject}", outputAsFile, TestTaskContext,
                    cancellationToken: TestContext.CancellationToken));

            Assert.Contains("Failed to generate development certificate", ex.Message);
            Assert.IsEmpty(
                FindInCurrentUserStore(X509FindType.FindBySubjectName, subject),
                "A failed generation must not leave a certificate in CurrentUser\\My");
        }
        finally
        {
            foreach (var leaked in FindInCurrentUserStore(X509FindType.FindBySubjectName, subject))
            {
                RemoveFromCurrentUserStore(leaked.Thumbprint);
            }
        }
    }

    [TestMethod]
    public async Task GenerateDevCertificateAsync_FailureAfterStoreAdd_RestoresExistingFilesAndStore()
    {
        var (svc, _, _) = NewService();
        svc.PersistToCurrentUserStore = true;
        var subject = $"WinappOverwriteFail-{Guid.NewGuid():N}";
        var dir = _tempDirectory.CreateSubdirectory("overwrite");
        var pfx = new FileInfo(Path.Join(dir.FullName, "devcert.pfx"));
        var cer = Path.Join(dir.FullName, "devcert.cer");
        byte[] originalPfx = [1, 2, 3, 4];
        byte[] originalCer = [5, 6, 7, 8];
        await File.WriteAllBytesAsync(pfx.FullName, originalPfx, TestContext.CancellationToken);
        await File.WriteAllBytesAsync(cer, originalCer, TestContext.CancellationToken);

        try
        {
            // Holding the existing .cer open makes replacing it fail after the .pfx was already
            // replaced and the certificate added to the store, so every rollback step must run.
            using (new FileStream(cer, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                    svc.GenerateDevCertificateAsync($"CN={subject}", pfx, TestTaskContext, exportCer: true,
                        cancellationToken: TestContext.CancellationToken));
            }

            Assert.AreSequenceEqual(originalPfx, await File.ReadAllBytesAsync(pfx.FullName, TestContext.CancellationToken),
                "A failed generation must restore the user's existing PFX");
            Assert.AreSequenceEqual(originalCer, await File.ReadAllBytesAsync(cer, TestContext.CancellationToken),
                "A failed generation must leave the user's existing CER untouched");
            Assert.IsEmpty(dir.GetFiles("*.tmp"), "Staged and backup files must be cleaned up");
            Assert.IsEmpty(
                FindInCurrentUserStore(X509FindType.FindBySubjectName, subject),
                "A failed generation must remove the certificate it added to CurrentUser\\My");
        }
        finally
        {
            foreach (var leaked in FindInCurrentUserStore(X509FindType.FindBySubjectName, subject))
            {
                RemoveFromCurrentUserStore(leaked.Thumbprint);
            }
        }
    }

    [TestMethod]
    public async Task GenerateDevCertificateAsync_Overwrite_PreservesExistingFileAcl()
    {
        var (svc, _, _) = NewService();
        var dir = _tempDirectory.CreateSubdirectory("acl");
        var pfx = new FileInfo(Path.Join(dir.FullName, "devcert.pfx"));
        await File.WriteAllBytesAsync(pfx.FullName, [1, 2, 3], TestContext.CancellationToken);

        // Lock the existing PFX down to the current user only, with no inherited entries.
        var restricted = new FileSecurity();
        restricted.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        restricted.AddAccessRule(new FileSystemAccessRule(
            WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl, AccessControlType.Allow));
        pfx.SetAccessControl(restricted);
        var expected = pfx.GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);

        await svc.GenerateDevCertificateAsync("CN=AclTest", pfx, TestTaskContext, password: "pw",
            cancellationToken: TestContext.CancellationToken);

        pfx.Refresh();
        Assert.AreEqual(expected, pfx.GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access),
            "Overwriting must keep the existing PFX's access control list");
        using var generated = X509CertificateLoader.LoadPkcs12FromFile(pfx.FullName, "pw", X509KeyStorageFlags.EphemeralKeySet);
        Assert.Contains("AclTest", generated.Subject);
        Assert.IsEmpty(dir.GetFiles("*.tmp"), "Backup files must be cleaned up");
    }

    // ── InstallCertificate ──────────────────────────────────────────────

    [TestMethod]
    public void InstallCertificate_FileNotFound_Throws()
    {
        var (svc, _, _) = NewService();
        var missing = new FileInfo(Path.Combine(_tempDirectory.FullName, "does-not-exist.pfx"));

        Assert.ThrowsExactly<FileNotFoundException>(() =>
            svc.InstallCertificate(missing, "pw", force: false, TestTaskContext));
    }

    [TestMethod]
    public void InstallCertificate_AlreadyInstalled_ReturnsFalse()
    {
        var (svc, _, _) = NewService();
        var pfx = CreatePfx(_tempDirectory.FullName, "already.pfx", "CN=Already", "pw");
        svc.IsCertificateInstalledImpl = _ => true;

        var result = svc.InstallCertificate(pfx, "pw", force: false, TestTaskContext);

        Assert.IsFalse(result, "Already-installed certificate should return false");
    }

    [TestMethod]
    public void InstallCertificate_NotInstalled_InstallsAndReturnsTrue()
    {
        var (svc, _, _) = NewService();
        var pfx = CreatePfx(_tempDirectory.FullName, "install.pfx", "CN=Install", "pw");
        svc.IsCertificateInstalledImpl = _ => false;
        var added = false;
        svc.AddCertificateToStoreImpl = _ => added = true;

        var result = svc.InstallCertificate(pfx, "pw", force: false, TestTaskContext);

        Assert.IsTrue(result, "Fresh install should return true");
        Assert.IsTrue(added, "Certificate should have been added to the store");
    }

    [TestMethod]
    public void InstallCertificate_PublicCer_InstallsAndReturnsTrue()
    {
        var (svc, _, _) = NewService();
        // A public-only .cer (as produced by `cert generate --export-cer`) has no private key
        // and is not PKCS#12, so it must load via the certificate-only fallback path.
        var cer = CreateCer(_tempDirectory.FullName, "public.cer", "CN=PublicCer");
        svc.IsCertificateInstalledImpl = _ => false;
        var addedCount = 0;
        bool? hadPrivateKey = null;
        svc.AddCertificateToStoreImpl = c =>
        {
            addedCount++;
            // Inspect the certificate inside the callback, before InstallCertificate disposes it.
            hadPrivateKey = c.HasPrivateKey;
        };

        var result = svc.InstallCertificate(cer, "unused-password", force: false, TestTaskContext);

        Assert.IsTrue(result, "Installing a public .cer should return true");
        Assert.AreEqual(1, addedCount, "Certificate should have been added to the store");
        Assert.IsFalse(hadPrivateKey, "A public .cer carries no private key");
    }

    [TestMethod]
    public void InstallCertificate_PublicCer_AlreadyInstalled_ReturnsFalse()
    {
        var (svc, _, _) = NewService();
        var cer = CreateCer(_tempDirectory.FullName, "already-public.cer", "CN=AlreadyPublicCer");
        svc.IsCertificateInstalledImpl = _ => true;

        var result = svc.InstallCertificate(cer, "unused-password", force: false, TestTaskContext);

        Assert.IsFalse(result, "Already-installed public .cer should return false");
    }

    [TestMethod]
    public void InstallCertificate_WrongPfxPassword_SurfacesPasswordError()
    {
        var (svc, _, _) = NewService();
        var pfx = CreatePfx(_tempDirectory.FullName, "wrongpw.pfx", "CN=WrongPw", "correct-pw");
        svc.AddCertificateToStoreImpl = _ => { };

        // A genuine PFX with the wrong password must surface the PFX loader's password error,
        // not be misreported as an unreadable certificate file.
        var ex = Assert.ThrowsExactly<InvalidOperationException>(() =>
            svc.InstallCertificate(pfx, "wrong-pw", force: true, TestTaskContext));

        Assert.Contains("password", ex.Message);
    }

    [TestMethod]
    public void InstallCertificate_Force_SkipsInstalledCheck()
    {
        var (svc, _, _) = NewService();
        var pfx = CreatePfx(_tempDirectory.FullName, "force.pfx", "CN=Force", "pw");
        // If the check were consulted it would throw; force must skip it entirely.
        svc.IsCertificateInstalledImpl = _ => throw new InvalidOperationException("check must not run when force=true");
        svc.AddCertificateToStoreImpl = _ => { };

        var result = svc.InstallCertificate(pfx, "pw", force: true, TestTaskContext);

        Assert.IsTrue(result);
    }

    [TestMethod]
    public void InstallCertificate_CheckThrows_ContinuesAndInstalls()
    {
        var (svc, _, _) = NewService();
        var pfx = CreatePfx(_tempDirectory.FullName, "checkthrow.pfx", "CN=CheckThrow", "pw");
        svc.IsCertificateInstalledImpl = _ => throw new CryptographicException("boom during check");
        svc.AddCertificateToStoreImpl = _ => { };

        // A failing "already installed?" check must not abort installation.
        var result = svc.InstallCertificate(pfx, "pw", force: false, TestTaskContext);

        Assert.IsTrue(result);
    }

    [TestMethod]
    public void InstallCertificate_AccessDenied_ThrowsAdminError()
    {
        var (svc, _, _) = NewService();
        var pfx = CreatePfx(_tempDirectory.FullName, "denied.pfx", "CN=Denied", "pw");
        svc.IsCertificateInstalledImpl = _ => false;
        svc.AddCertificateToStoreImpl = _ => throw new CryptographicException("Access is denied.");

        var ex = Assert.ThrowsExactly<InvalidOperationException>(() =>
            svc.InstallCertificate(pfx, "pw", force: false, TestTaskContext));

        Assert.Contains("Administrator", ex.Message);
    }

    // NOTE: There is deliberately no un-seamed "real default" install test. The admin-error
    // path is already covered deterministically by InstallCertificate_AccessDenied_ThrowsAdminError
    // (via the AddCertificateToStoreImpl seam). Exercising the real DefaultIsCertificateInstalled
    // read + DefaultAddCertificateToStore write requires the real InstallCertificate flow, which
    // persists a machine key container and — on an elevated runner — would add a *trusted*
    // certificate to LocalMachine\TrustedPeople. That machine-state mutation must never happen in
    // a unit test, so those LocalMachine cert-store operations are the documented admin/OS-boundary
    // ceiling for this service.

    // ── SignFileAsync ───────────────────────────────────────────────────

    [TestMethod]
    public async Task SignFileAsync_Success_InvokesSigntool()
    {
        var (svc, bt, _) = NewService();
        var file = new FileInfo(Path.Combine(_tempDirectory.FullName, "app.exe"));
        await File.WriteAllTextAsync(file.FullName, "MZ");
        var cert = CreatePfx(_tempDirectory.FullName, "sign.pfx", "CN=Sign", "pw");

        await svc.SignFileAsync(file, cert, TestTaskContext, password: "pw",
            cancellationToken: TestContext.CancellationToken);

        Assert.HasCount(1, bt.Invocations);
        Assert.AreEqual("signtool.exe", bt.Invocations[0].Tool);
        Assert.Contains("sign /f", bt.Invocations[0].Arguments);
        Assert.Contains(".sst", bt.Invocations[0].Arguments);
        Assert.Contains("/fd SHA256", bt.Invocations[0].Arguments);
        Assert.DoesNotContain("/p ", bt.Invocations[0].Arguments, "the PFX password must not be passed to signtool");
        Assert.DoesNotContain(cert.FullName, bt.Invocations[0].Arguments, "signtool must not import the PFX itself");
    }

    [TestMethod]
    public async Task SignFileAsync_Sha384Package_SignsWithPackageDigest()
    {
        var (svc, bt, _) = NewService();
        var package = PackageDigestAlgorithmTests.CreatePackage(
            Path.Join(_tempDirectory.FullName, "sha384.msix"), PackageDigestAlgorithmTests.Sha384);
        var cert = CreatePfx(_tempDirectory.FullName, "sign384.pfx", "CN=Sign384", "pw");

        await svc.SignFileAsync(package, cert, TestTaskContext, password: "pw",
            cancellationToken: TestContext.CancellationToken);

        Assert.Contains("/fd SHA384", bt.Invocations[0].Arguments);
    }

    [TestMethod]
    public async Task SignFileAsync_WrongPfxPassword_ReportsReadableError()
    {
        var (svc, bt, _) = NewService();
        var file = new FileInfo(Path.Join(_tempDirectory.FullName, "app-badpw.exe"));
        await File.WriteAllTextAsync(file.FullName, "MZ");
        var cert = CreatePfx(_tempDirectory.FullName, "sign-badpw.pfx", "CN=BadPw", "pw");
        var signtoolRan = false;
        bt.RunBuildToolHandler = (_, _, _) => { signtoolRan = true; return ("", ""); };

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            svc.SignFileAsync(file, cert, TestTaskContext, password: "wrong", cancellationToken: TestContext.CancellationToken));

        // Asserting our own text, not .NET's: the published CLI replaces framework messages with resource keys.
        Assert.AreEqual($"Failed to sign file: Could not open certificate '{cert.FullName}'. Check that the password is correct.", ex.Message);
        Assert.IsFalse(signtoolRan, "signtool must not run when the PFX cannot be opened");
    }

    [TestMethod]
    [DataRow(false, DisplayName = "signing succeeds")]
    [DataRow(true, DisplayName = "signing fails")]
    public async Task SignFileAsync_DeletesTemporaryKeyAndStore(bool signtoolFails)
    {
        var (svc, bt, _) = NewService();
        var file = new FileInfo(Path.Join(_tempDirectory.FullName, "app-key.exe"));
        await File.WriteAllTextAsync(file.FullName, "MZ");
        var cert = CreatePfx(_tempDirectory.FullName, "sign-key.pfx", "CN=SignKey", "pw");

        string? storePath = null;
        string? keyName = null;
        bt.RunBuildToolHandler = (_, args, _) =>
        {
            storePath = WindowsCommandLine.SplitArguments(args)[2];
            Assert.IsTrue(File.Exists(storePath), "the signing store must exist while signtool runs");

            var signer = LoadSerializedStore(storePath).Single(c => c.HasPrivateKey);
            using var key = (RSACng)signer.GetRSAPrivateKey()!;
            keyName = key.Key.KeyName!;
            Assert.IsTrue(CngKey.Exists(keyName), "the signing key must be persisted so signtool can open it");

            if (signtoolFails)
            {
                throw new BuildToolsService.InvalidBuildToolException(4321, "signing failed", "", "signtool failed");
            }
            return ("", "");
        };

        var sign = svc.SignFileAsync(file, cert, TestTaskContext, password: "pw", cancellationToken: TestContext.CancellationToken);
        if (signtoolFails)
        {
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => sign);
        }
        else
        {
            await sign;
        }

        Assert.IsNotNull(storePath);
        Assert.IsNotNull(keyName);
        Assert.IsFalse(File.Exists(storePath), "the temporary signing store must be deleted");
        Assert.IsFalse(CngKey.Exists(keyName), "the temporary signing key container must be deleted");
    }

    [TestMethod]
    public async Task SignFileAsync_StoreIncludesBundledChainCertificates()
    {
        var (svc, bt, _) = NewService();
        var file = new FileInfo(Path.Join(_tempDirectory.FullName, "app-chain.exe"));
        await File.WriteAllTextAsync(file.FullName, "MZ");

        using var caKey = RSA.Create(2048);
        var caReq = new CertificateRequest("CN=ChainCA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var ca = caReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(5));
        using var leafKey = RSA.Create(2048);
        var leafReq = new CertificateRequest("CN=ChainLeaf", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var leafPublic = leafReq.Create(ca, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(2), [1, 2, 3, 4]);
        using var leaf = leafPublic.CopyWithPrivateKey(leafKey);
        using var caPublic = X509CertificateLoader.LoadCertificate(ca.RawData);
        var pfx = new FileInfo(Path.Join(_tempDirectory.FullName, "chain.pfx"));
        await File.WriteAllBytesAsync(pfx.FullName, new X509Certificate2Collection { leaf, caPublic }.Export(X509ContentType.Pfx, "pw")!);

        string[]? subjects = null;
        bt.RunBuildToolHandler = (_, args, _) =>
        {
            subjects = [.. LoadSerializedStore(WindowsCommandLine.SplitArguments(args)[2]).Select(c => c.Subject).Order()];
            return ("", "");
        };

        await svc.SignFileAsync(file, pfx, TestTaskContext, password: "pw", cancellationToken: TestContext.CancellationToken);

        Assert.IsNotNull(subjects);
        Assert.AreEqual("CN=ChainCA|CN=ChainLeaf", string.Join("|", subjects));
    }

    private static X509Certificate2Collection LoadSerializedStore(string path)
    {
        var certificates = new X509Certificate2Collection();
#pragma warning disable SYSLIB0057 // X509CertificateLoader has no serialized-store loader.
        certificates.Import(path);
#pragma warning restore SYSLIB0057
        return certificates;
    }

    [TestMethod]
    public async Task SignFileAsync_WithTimestamp_AddsTimestampArgs()
    {
        var (svc, bt, _) = NewService();
        var file = new FileInfo(Path.Combine(_tempDirectory.FullName, "app2.exe"));
        await File.WriteAllTextAsync(file.FullName, "MZ");
        var cert = CreatePfx(_tempDirectory.FullName, "sign2.pfx", "CN=Sign2", "pw");

        await svc.SignFileAsync(file, cert, TestTaskContext, password: "pw",
            timestampUrl: "http://timestamp.example/rfc3161",
            cancellationToken: TestContext.CancellationToken);

        Assert.Contains("/tr http://timestamp.example/rfc3161", bt.Invocations[0].Arguments);
        Assert.Contains("/td SHA256", bt.Invocations[0].Arguments);
    }

    [TestMethod]
    public async Task SignFileAsync_InvalidTimestampUrl_Throws()
    {
        var (svc, bt, _) = NewService();
        var file = new FileInfo(Path.Combine(_tempDirectory.FullName, "app-ts.exe"));
        await File.WriteAllTextAsync(file.FullName, "MZ");
        var cert = CreatePfx(_tempDirectory.FullName, "sign-ts.pfx", "CN=SignTs", "pw");

        // A non-absolute / non-http(s) timestamp URL (e.g. from a project's
        // AppxPackageSigningTimestampServerUrl) must be rejected before signtool runs.
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => svc.SignFileAsync(
            file, cert, TestTaskContext, password: "pw", timestampUrl: "ftp://ts.example",
            cancellationToken: TestContext.CancellationToken));
        Assert.HasCount(0, bt.Invocations);
    }

    [TestMethod]
    public async Task SignFileAsync_TimestampUrlWithInjectedSwitch_Rejected()
    {
        var (svc, bt, _) = NewService();
        var file = new FileInfo(Path.Combine(_tempDirectory.FullName, "app-inj.exe"));
        await File.WriteAllTextAsync(file.FullName, "MZ");
        var cert = CreatePfx(_tempDirectory.FullName, "sign-inj.pfx", "CN=SignInj", "pw");

        // An attempt to smuggle an extra signtool switch through the timestamp URL is not a valid absolute
        // URL, so it is rejected before reaching signtool (defense in depth on top of argument escaping).
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => svc.SignFileAsync(
            file, cert, TestTaskContext, password: "pw", timestampUrl: "http://ts\" /debug /tr \"http://evil",
            cancellationToken: TestContext.CancellationToken));
        Assert.HasCount(0, bt.Invocations);
    }

    [TestMethod]
    public async Task SignFileAsync_FileMissing_Throws()
    {
        var (svc, _, _) = NewService();
        var missing = new FileInfo(Path.Combine(_tempDirectory.FullName, "nope.exe"));
        var cert = CreatePfx(_tempDirectory.FullName, "sign3.pfx", "CN=Sign3", "pw");

        var ex = await Assert.ThrowsExactlyAsync<FileNotFoundException>(() =>
            svc.SignFileAsync(missing, cert, TestTaskContext, cancellationToken: TestContext.CancellationToken));
        Assert.Contains("File not found", ex.Message);
    }

    [TestMethod]
    public async Task SignFileAsync_CertMissing_Throws()
    {
        var (svc, _, _) = NewService();
        var file = new FileInfo(Path.Combine(_tempDirectory.FullName, "app4.exe"));
        await File.WriteAllTextAsync(file.FullName, "MZ");
        var missingCert = new FileInfo(Path.Combine(_tempDirectory.FullName, "nocert.pfx"));

        var ex = await Assert.ThrowsExactlyAsync<FileNotFoundException>(() =>
            svc.SignFileAsync(file, missingCert, TestTaskContext, cancellationToken: TestContext.CancellationToken));
        Assert.Contains("Certificate file not found", ex.Message);
    }

    [TestMethod]
    public async Task SignFileAsync_GenericToolFailure_WrapsError()
    {
        var (svc, bt, _) = NewService();
        var file = new FileInfo(Path.Combine(_tempDirectory.FullName, "app5.exe"));
        await File.WriteAllTextAsync(file.FullName, "MZ");
        var cert = CreatePfx(_tempDirectory.FullName, "sign5.pfx", "CN=Sign5", "pw");
        // InvalidBuildToolException without a 0x800 stdout → the AppxPackaging filter is
        // skipped and the generic catch wraps it.
        bt.RunBuildToolHandler = (_, _, _) =>
            throw new BuildToolsService.InvalidBuildToolException(4321, "some non-appx failure", "", "tool failed");

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            svc.SignFileAsync(file, cert, TestTaskContext, password: "pw", cancellationToken: TestContext.CancellationToken));
        Assert.Contains("Failed to sign file", ex.Message);
    }

    [TestMethod]
    public async Task SignFileAsync_AppxError_NonVerbose_StripsErrorCode()
    {
        var (svc, bt, _) = NewService();
        var file = new FileInfo(Path.Combine(_tempDirectory.FullName, "app6.exe"));
        await File.WriteAllTextAsync(file.FullName, "MZ");
        var cert = CreatePfx(_tempDirectory.FullName, "sign6.pfx", "CN=Sign6", "pw");
        var ctx = MakeContext(LogLevel.Information, out _); // non-verbose

        bt.RunBuildToolHandler = (_, _, _) =>
            throw new BuildToolsService.InvalidBuildToolException(4321, "signtool 0x80080204 error", "", "signtool failed");
        svc.ReadAppxPackagingSignErrorAsync = (_, _) =>
            Task.FromResult<string?>("error 0x80080204: certificate publisher mismatch");

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            svc.SignFileAsync(file, cert, ctx, password: "pw", cancellationToken: TestContext.CancellationToken));

        Assert.Contains("certificate publisher mismatch", ex.Message);
        Assert.IsFalse(ex.Message.Contains("0x80080204"), "non-verbose output should strip the raw error code");
    }

    [TestMethod]
    public async Task SignFileAsync_AppxError_Verbose_KeepsErrorCode()
    {
        var (svc, bt, _) = NewService();
        var file = new FileInfo(Path.Combine(_tempDirectory.FullName, "app7.exe"));
        await File.WriteAllTextAsync(file.FullName, "MZ");
        var cert = CreatePfx(_tempDirectory.FullName, "sign7.pfx", "CN=Sign7", "pw");
        var ctx = MakeContext(LogLevel.Debug, out _); // verbose

        bt.RunBuildToolHandler = (_, _, _) =>
            throw new BuildToolsService.InvalidBuildToolException(4321, "signtool 0x80080204 error", "", "signtool failed");
        svc.ReadAppxPackagingSignErrorAsync = (_, _) =>
            Task.FromResult<string?>("error 0x80080204: certificate publisher mismatch");

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            svc.SignFileAsync(file, cert, ctx, password: "pw", cancellationToken: TestContext.CancellationToken));

        Assert.Contains("0x80080204", ex.Message);
    }

    [TestMethod]
    public async Task SignFileAsync_AppxError_NoEventRecord_RethrowsOriginal()
    {
        var (svc, bt, _) = NewService();
        var file = new FileInfo(Path.Combine(_tempDirectory.FullName, "app8.exe"));
        await File.WriteAllTextAsync(file.FullName, "MZ");
        var cert = CreatePfx(_tempDirectory.FullName, "sign8.pfx", "CN=Sign8", "pw");

        bt.RunBuildToolHandler = (_, _, _) =>
            throw new BuildToolsService.InvalidBuildToolException(4321, "signtool 0x80080204 error", "", "signtool failed");
        // No matching event found → original build-tool exception is rethrown unchanged.
        svc.ReadAppxPackagingSignErrorAsync = (_, _) => Task.FromResult<string?>(null);

        await Assert.ThrowsExactlyAsync<BuildToolsService.InvalidBuildToolException>(() =>
            svc.SignFileAsync(file, cert, TestTaskContext, password: "pw", cancellationToken: TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task SignFileAsync_AppxError_RealEventLogSeam_TimesOutAndRethrows()
    {
        // Exercises the real DefaultReadAppxPackagingSignErrorAsync poll loop against the
        // AppxPackaging operational log for a process id that produced no event → after the
        // timeout it returns null and the original exception is rethrown.
        var (svc, bt, _) = NewService();
        var file = new FileInfo(Path.Combine(_tempDirectory.FullName, "app9.exe"));
        await File.WriteAllTextAsync(file.FullName, "MZ");
        var cert = CreatePfx(_tempDirectory.FullName, "sign9.pfx", "CN=Sign9", "pw");

        bt.RunBuildToolHandler = (_, _, _) =>
            throw new BuildToolsService.InvalidBuildToolException(999999, "signtool 0x80080204 error", "", "signtool failed");

        await Assert.ThrowsExactlyAsync<BuildToolsService.InvalidBuildToolException>(() =>
            svc.SignFileAsync(file, cert, TestTaskContext, password: "pw", cancellationToken: TestContext.CancellationToken));
    }

    // ── GenerateDevCertificateWithInferenceAsync ────────────────────────

    [TestMethod]
    public async Task WithInference_ExplicitPublisher_NoInstall_UpdatesGitignore()
    {
        var (svc, _, gi) = NewService();
        var pfx = new FileInfo(Path.Combine(_tempDirectory.FullName, "inf-explicit.pfx"));

        var result = await svc.GenerateDevCertificateWithInferenceAsync(
            pfx, TestTaskContext, explicitPublisher: "CN=ExplicitPub", password: "custompw",
            cancellationToken: TestContext.CancellationToken);

        Assert.Contains("ExplicitPub", result.SubjectName);
        Assert.IsTrue(result.UpdatedGitignore, "gitignore should have been updated");
        Assert.HasCount(1, gi.CertificateRequests);
    }

    [TestMethod]
    public async Task WithInference_NoGitignore_ExportCer_SetsPublicPath()
    {
        var (svc, _, gi) = NewService();
        var pfx = new FileInfo(Path.Combine(_tempDirectory.FullName, "inf-cer.pfx"));

        var result = await svc.GenerateDevCertificateWithInferenceAsync(
            pfx, TestTaskContext, explicitPublisher: "CN=ExportInf", updateGitignore: false, exportCer: true,
            cancellationToken: TestContext.CancellationToken);

        Assert.IsNotNull(result.PublicCertificatePath);
        Assert.IsFalse(result.UpdatedGitignore);
        Assert.IsEmpty(gi.CertificateRequests);
    }

    [TestMethod]
    public async Task WithInference_ExistingOutput_DefaultPassword_Succeeds()
    {
        var (svc, _, _) = NewService();
        var pfx = new FileInfo(Path.Combine(_tempDirectory.FullName, "inf-exists.pfx"));
        await File.WriteAllTextAsync(pfx.FullName, "old"); // pre-existing → hits the "already exists" branch

        var result = await svc.GenerateDevCertificateWithInferenceAsync(
            pfx, TestTaskContext, explicitPublisher: "CN=ExistsInf", // default password "password"
            cancellationToken: TestContext.CancellationToken);

        Assert.IsTrue(File.Exists(result.CertificatePath.FullName));
        Assert.AreEqual("password", result.Password);
    }

    [TestMethod]
    public async Task WithInference_Install_Success_ReportsInstalled()
    {
        var (svc, _, _) = NewService();
        var pfx = new FileInfo(Path.Combine(_tempDirectory.FullName, "inf-install.pfx"));
        svc.IsCertificateInstalledImpl = _ => false;
        svc.AddCertificateToStoreImpl = _ => { };

        var result = await svc.GenerateDevCertificateWithInferenceAsync(
            pfx, TestTaskContext, explicitPublisher: "CN=InstInf", install: true,
            cancellationToken: TestContext.CancellationToken);

        Assert.IsTrue(File.Exists(result.CertificatePath.FullName));
    }

    [TestMethod]
    public async Task WithInference_Install_AlreadyInstalled_ReportsAlready()
    {
        var (svc, _, _) = NewService();
        var pfx = new FileInfo(Path.Combine(_tempDirectory.FullName, "inf-already.pfx"));
        svc.IsCertificateInstalledImpl = _ => true; // InstallCertificate returns false

        var result = await svc.GenerateDevCertificateWithInferenceAsync(
            pfx, TestTaskContext, explicitPublisher: "CN=AlreadyInf", install: true,
            cancellationToken: TestContext.CancellationToken);

        Assert.IsTrue(File.Exists(result.CertificatePath.FullName));
    }

    [TestMethod]
    public async Task WithInference_GenerationFails_LogsAndRethrows()
    {
        var (svc, _, _) = NewService();
        // Output points at the temp directory → generation write fails inside the try.
        var outputAsFile = new FileInfo(_tempDirectory.FullName);
        var ctx = MakeContext(LogLevel.Information, out var logger);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            svc.GenerateDevCertificateWithInferenceAsync(
                outputAsFile, ctx, explicitPublisher: "CN=FailInf",
                cancellationToken: TestContext.CancellationToken));

        Assert.IsTrue(logger.Has(LogLevel.Error, "Failed to generate development certificate"));
    }

    // ── InferPublisher (via WithInference) ──────────────────────────────

    [TestMethod]
    public async Task WithInference_ManifestPath_UsesManifestPublisher()
    {
        var (svc, _, _) = NewService();
        var manifest = CreateManifest(_tempDirectory.FullName, "FromManifest.appxmanifest", "CN=ManifestPub");
        var pfx = new FileInfo(Path.Combine(_tempDirectory.FullName, "inf-manifest.pfx"));

        var result = await svc.GenerateDevCertificateWithInferenceAsync(
            pfx, TestTaskContext, manifestPath: manifest, updateGitignore: false,
            cancellationToken: TestContext.CancellationToken);

        Assert.Contains("ManifestPub", result.SubjectName);
    }

    [TestMethod]
    public async Task WithInference_ManifestPathInvalid_FallsBackToDefault()
    {
        // manifestPath exists but is malformed → parse throws → falls through. Use an isolated
        // empty cwd so no project manifest is discovered and the default publisher is used.
        var isolated = _tempDirectory.CreateSubdirectory("isolated-" + Guid.NewGuid().ToString("N"));
        var (svc, _, _) = NewService(cwd: isolated.FullName);
        var badManifest = new FileInfo(Path.Combine(isolated.FullName, "Bad.appxmanifest"));
        await File.WriteAllTextAsync(badManifest.FullName, "<not-a-package/>");
        var pfx = new FileInfo(Path.Combine(isolated.FullName, "inf-bad.pfx"));

        var result = await svc.GenerateDevCertificateWithInferenceAsync(
            pfx, TestTaskContext, manifestPath: badManifest, updateGitignore: false,
            cancellationToken: TestContext.CancellationToken);

        var expected = PublisherDnHelper.Normalize(SystemDefaultsHelper.GetDefaultPublisherCN());
        Assert.AreEqual(expected, result.SubjectName);
    }

    [TestMethod]
    public async Task WithInference_ProjectManifest_UsesDiscoveredPublisher()
    {
        var projectDir = _tempDirectory.CreateSubdirectory("proj-" + Guid.NewGuid().ToString("N"));
        CreateManifest(projectDir.FullName, "Package.appxmanifest", "CN=ProjPub");
        var (svc, _, _) = NewService(cwd: projectDir.FullName);
        var pfx = new FileInfo(Path.Combine(projectDir.FullName, "inf-proj.pfx"));

        var result = await svc.GenerateDevCertificateWithInferenceAsync(
            pfx, TestTaskContext, updateGitignore: false,
            cancellationToken: TestContext.CancellationToken);

        Assert.Contains("ProjPub", result.SubjectName);
    }

    [TestMethod]
    public async Task WithInference_ProjectManifestInvalid_FallsBackToDefault()
    {
        var projectDir = _tempDirectory.CreateSubdirectory("projbad-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(Path.Combine(projectDir.FullName, "Package.appxmanifest"), "<broken/>");
        var (svc, _, _) = NewService(cwd: projectDir.FullName);
        var pfx = new FileInfo(Path.Combine(projectDir.FullName, "inf-projbad.pfx"));

        var result = await svc.GenerateDevCertificateWithInferenceAsync(
            pfx, TestTaskContext, updateGitignore: false,
            cancellationToken: TestContext.CancellationToken);

        var expected = PublisherDnHelper.Normalize(SystemDefaultsHelper.GetDefaultPublisherCN());
        Assert.AreEqual(expected, result.SubjectName);
    }

    // ── ExtractPublisherFromCertificate (static) ────────────────────────

    [TestMethod]
    public void ExtractPublisher_ValidCert_ReturnsSubject()
    {
        var pfx = CreatePfx(_tempDirectory.FullName, "extract.pfx", "CN=ExtractMe", "pw");

        var subject = CertificateService.ExtractPublisherFromCertificate(pfx, "pw");

        Assert.Contains("CN=ExtractMe", subject);
    }

    [TestMethod]
    public void ExtractPublisher_MissingFile_Throws()
    {
        var missing = new FileInfo(Path.Combine(_tempDirectory.FullName, "missing-extract.pfx"));

        Assert.ThrowsExactly<FileNotFoundException>(() =>
            CertificateService.ExtractPublisherFromCertificate(missing, "pw"));
    }

    [TestMethod]
    public void ExtractPublisher_WrongPassword_ThrowsPlainMessage()
    {
        var pfx = CreatePfx(_tempDirectory.FullName, "extract-wrongpw.pfx", "CN=WrongPw", "pw");

        var ex = Assert.ThrowsExactly<InvalidOperationException>(() =>
            CertificateService.ExtractPublisherFromCertificate(pfx, "not-the-password"));
        // `package` prints the innermost exception, so the plain message must not wrap the original.
        Assert.IsNull(ex.InnerException);
        Assert.AreEqual("The password for extract-wrongpw.pfx is wrong. Check --cert-password, or PackageCertificatePassword if the certificate comes from your project file.", ex.Message);
    }

    [TestMethod]
    public void ExtractPublisher_FileInUse_ThrowsPlainMessage()
    {
        var pfx = CreatePfx(_tempDirectory.FullName, "extract-locked.pfx", "CN=Locked", "pw");
        using var lockHandle = new FileStream(pfx.FullName, FileMode.Open, FileAccess.Read, FileShare.None);

        var ex = Assert.ThrowsExactly<InvalidOperationException>(() =>
            CertificateService.ExtractPublisherFromCertificate(pfx, "pw"));
        Assert.IsNull(ex.InnerException);
        Assert.AreEqual("extract-locked.pfx is in use by another process. Close it and retry.", ex.Message);
    }

    [TestMethod]
    public void ExtractPublisher_EmptySubject_ThrowsInvalidOperation()
    {
        var path = Path.Combine(_tempDirectory.FullName, "extract-empty.pfx");
        using (var rsa = RSA.Create(2048))
        {
            var req = new CertificateRequest("", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1));
            File.WriteAllBytes(path, cert.Export(X509ContentType.Pfx, "pw"));
        }

        var ex = Assert.ThrowsExactly<InvalidOperationException>(() =>
            CertificateService.ExtractPublisherFromCertificate(new FileInfo(path), "pw"));
        Assert.Contains("no subject", ex.Message);
    }

    // ── ValidatePublisherMatchAsync (static) ────────────────────────────

    [TestMethod]
    public async Task ValidatePublisherMatch_Matching_DoesNotThrow()
    {
        var pfx = CreatePfx(_tempDirectory.FullName, "match.pfx", "CN=MatchPub", "pw");
        var manifest = CreateManifest(_tempDirectory.FullName, "match.appxmanifest", "CN=MatchPub");

        await CertificateService.ValidatePublisherMatchAsync(pfx, "pw", manifest, TestContext.CancellationToken);
    }

    [TestMethod]
    public async Task ValidatePublisherMatch_Mismatch_Throws()
    {
        var pfx = CreatePfx(_tempDirectory.FullName, "mismatch.pfx", "CN=CertPub", "pw");
        var manifest = CreateManifest(_tempDirectory.FullName, "mismatch.appxmanifest", "CN=OtherPub");

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            CertificateService.ValidatePublisherMatchAsync(pfx, "pw", manifest, TestContext.CancellationToken));
        Assert.Contains("does not match", ex.Message);
    }

    [TestMethod]
    public async Task ValidatePublisherMatch_ExtractFails_WrapsError()
    {
        var missingCert = new FileInfo(Path.Combine(_tempDirectory.FullName, "validate-missing.pfx"));
        var manifest = CreateManifest(_tempDirectory.FullName, "validate.appxmanifest", "CN=Whatever");

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            CertificateService.ValidatePublisherMatchAsync(missingCert, "pw", manifest, TestContext.CancellationToken));
        Assert.Contains("Failed to validate publisher match", ex.Message);
    }
}
