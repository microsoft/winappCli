<!-- mslearn: true -->
<!-- ms.topic: troubleshooting-general -->
<!-- description: Fix common errors when you sign, install, or run a Windows app, with the exact error text and the WinApp CLI command that resolves each one. -->
# Troubleshoot MSIX signing, install, and run errors

When a signing, install, or launch step fails, Windows, SignTool, or WinApp CLI prints an error message. Find your message below. Each section shows the message as it's printed, explains why it happens, and gives the `winapp` command that fixes it.

## 0x8007000B: SignerSign() failed when signing a package

SignTool prints:

```text
SignTool Error: An unexpected internal error has occurred.
Error information: "Error: SignerSign() failed." (-2147024885/0x8007000b)
```

SignTool doesn't say why. When you sign an MSIX package, the usual reason is that the `Publisher` attribute of the `Identity` element in the package manifest doesn't exactly match the subject of the signing certificate. [`winapp sign`](usage.md#sign) prints the reason Windows reports:

```text
Failed to sign file: The app manifest publisher name (CN=Contoso) must match the subject name of the signing certificate (CN=Fabrikam).
```

[`winapp pack`](usage.md#pack) checks the publisher before it signs:

```text
Failed to create MSIX package: Publisher in C:\src\MyApp\Package.appxmanifest (CN=Contoso) does not match the publisher in the certificate C:\src\MyApp\devcert.pfx (CN=Fabrikam). Regenerate the certificate with 'winapp cert generate --manifest "C:\src\MyApp\Package.appxmanifest"' or update the manifest Identity Publisher to match the certificate subject.
```

To sign with a development certificate, create one whose subject matches your manifest. Add `--if-exists overwrite` to replace an existing `devcert.pfx`, which `cert generate` otherwise refuses to overwrite:

```powershell
winapp cert generate --manifest .\Package.appxmanifest --if-exists overwrite
# If SignTool or winapp sign failed, sign the package again:
winapp sign .\MyApp.msix .\devcert.pfx
# If winapp pack failed, it didn't create the package, so package again:
winapp pack .\build --cert .\devcert.pfx
```

To sign with a certificate you were given, such as one from your company, print its subject. Set the manifest's `Publisher` to exactly that value, then package again, because the manifest is inside the package:

```powershell
winapp cert info .\company.pfx --password <password>
winapp pack .\build --cert .\company.pfx --cert-password <password>
```

## 0x80096005: SignerSign() failed while timestamping

SignTool prints:

```text
SignTool Error: An unexpected internal error has occurred.
Error information: "Error: SignerSign() failed." (-2146869243/0x80096005)
```

The timestamp server didn't return a timestamp that SignTool could verify. This happens when SignTool asks for a SHA-1 timestamp: with `/td sha1`, or with `/tr` and no `/td` in older SignTool versions.

Sign with [`winapp sign`](usage.md#sign) and pass the timestamp server. It always asks for a SHA-256 timestamp:

```powershell
winapp sign .\MyApp.msix .\mycert.pfx --password <password> --timestamp http://timestamp.digicert.com
```

If you run SignTool yourself, add `/td sha256` after `/tr <url>`. If signing still fails, use a different timestamp server.

## 0x800B010A or 0x800B0109: the publisher certificate could not be verified

App Installer shows this when you open the package:

```text
This app package’s publisher certificate could not be verified. Contact your system administrator or the app developer to obtain a new app package with verified certificates. The root certificate and all immediate certificates of the signature in the app package must be verified (0x800B010A)
```

`Add-AppxPackage` prints:

```text
Deployment failed with HRESULT: 0x800B0109, A certificate chain processed, but terminated in a root certificate which is not trusted by the trust provider.

error 0x800B0109: The root certificate of the signature in the app package or bundle must be trusted.
```

The package is signed with a certificate this machine doesn't trust, such as a development certificate from `winapp cert generate` or Visual Studio. A development certificate isn't trusted anywhere until someone adds it to a machine's trusted certificates.

Only trust a certificate that you created, or one from someone you'd let install software on this machine. Windows then accepts every package that certificate signs, for every user. If someone else sent you the package, ask them for one signed with a certificate your machine already trusts.

To trust your certificate, run this in a terminal opened as administrator, then install the package again:

```powershell
winapp cert install .\devcert.pfx
```

Without administrator rights, it fails with `Failed to install certificate: Access is denied.`

On another test machine, trust the public `.cer` file instead of the `.pfx`, so that machine can't sign packages as you. To learn what trusting a certificate allows, see [What `winapp cert install` grants](security.md#what-winapp-cert-install-grants). To ship your app to other people, sign it with a certificate they already trust. See [Signing for production](security.md#signing-for-production).

## 0x80073CF3: the package depends on a framework that could not be found

`Add-AppxPackage` prints:

```text
Deployment failed with HRESULT: 0x80073CF3, Package failed updates, dependency or conflict validation.

Windows cannot install package Contoso.MyApp_1.0.0.0_x64__xjc22cdt3aty6 because this package depends on a framework that could not be found. Provide the framework "Microsoft.WindowsAppRuntime.1.8" published by "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US", with neutral or x64 processor architecture and minimum version 8000.994.2142.0, along with this package to install.
```

The package manifest depends on a framework package that isn't installed on this machine, most often the Windows App Runtime.

On your development machine, register and start the app with [`winapp run`](usage.md#run). Before it registers the app, it installs the Windows App Runtime version your project uses: the one from its Windows App SDK NuGet package, or the one pinned in `winapp.yaml`. It also installs other framework packages your build references, such as the debug C++ runtime (`Microsoft.VCLibs.140.00.Debug.UWPDesktop`) that a C++ Debug build needs:

```powershell
winapp run .
```

To install your package on other machines that don't have the Windows App Runtime, include the runtime in the package instead:

```powershell
winapp pack .\MyApp.csproj --self-contained --cert .\devcert.pfx
```

WinApp CLI installs only these frameworks. If the message names a different framework, install that framework package, then try again.

## 0x80073CFB: the package is already installed

`Add-AppxPackage` prints:

```text
Deployment failed with HRESULT: 0x80073CFB, The provided package is already installed, and reinstallation of the package was blocked. Check the AppXDeployment-Server event log for details.
```

Windows already has a package with this identity, so it won't put a different build in its place. The fix depends on what you were doing.

**You ran `winapp run`, then installed your `.msix`.** The development registration that `winapp run` created is in the way. Remove it with the same input you passed to `winapp run`, then install the package again:

```powershell
winapp unregister .
```

**You installed a rebuilt `.msix` over an earlier install.** The new package has the same version but different contents. Increase the `Version` in your `Package.appxmanifest`, run `winapp pack` again, and install the new package. Updating this way keeps the app's data.

**`winapp run` stopped before it registered your app,** with an error that includes:

```text
A package with the same identity ('Contoso.MyApp_1.0.0.0_x64__xjc22cdt3aty6') is already installed as a non-development-mode package at 'C:\Program Files\WindowsApps\Contoso.MyApp_1.0.0.0_x64__xjc22cdt3aty6'.
```

A copy of the app installed from an `.msix` file or the Microsoft Store has the same identity as your build. To keep that copy, register your build under its own identity. WinApp CLI derives a separate package name from your project's path:

```powershell
winapp run . --unique-identity
```

This works for packaged apps with one application that don't register protocols, file types, COM servers, or other extensions. For details, see [Unique identity for parallel checkouts](usage.md#unique-identity-for-parallel-checkouts). To replace the installed copy instead, uninstall it from **Settings > Apps > Installed apps**, then run `winapp run .` again. Uninstalling it deletes that copy's app data.

## Developer Mode is not enabled on this machine

`winapp run` and `winapp create-debug-identity` stop with an error that includes:

```text
Developer Mode is not enabled on this machine. Please enable Developer Mode and try again.
```

Both commands register your app from a folder on disk instead of installing a signed package. Windows allows that only when Developer Mode is on.

Turn on Developer Mode, then run the command again. This command opens the setting on any version of Windows:

```powershell
start ms-settings:developers
```

On Windows 11 25H2 and later, Developer Mode is in the **For developers** section of **Settings > System > Advanced**. On earlier versions, it's on the **For developers** page in Settings.

When you set up a project, [`winapp init`](usage.md#init) asks whether to turn it on, unless you pass `--use-defaults`. Turning it on requires administrator approval. To learn what Developer Mode changes on your machine, see [Developer Mode](security.md#developer-mode).

## 0x80040154: Class not registered when a Windows App SDK app starts

The app closes as soon as it starts. The Application log in Event Viewer shows this exception, and Visual Studio stops on the same exception when you debug:

```text
System.Runtime.InteropServices.COMException (0x80040154): Class not registered (0x80040154 (REGDB_E_CLASSNOTREG))
   at System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(Int32 errorCode)
   at WinRT.ActivationFactory.Get(String typeName)
   at Microsoft.Windows.ApplicationModel.WindowsAppRuntime.DeploymentInitializeOptions.get__objRef_global__Microsoft_Windows_ApplicationModel_WindowsAppRuntime_DeploymentInitializeOptions()
   at Microsoft.Windows.ApplicationModel.WindowsAppRuntime.DeploymentInitializeOptions..ctor()
   at Microsoft.Windows.ApplicationModel.WindowsAppRuntime.DeploymentManagerCS.AutoInitialize.get_Options()
   at Microsoft.Windows.ApplicationModel.WindowsAppRuntime.DeploymentManagerCS.AutoInitialize.AccessWindowsAppSDK()
```

The project builds a packaged app, but its `.exe` was started directly instead of through its package, so Windows can't find the Windows App SDK classes. This happens when you start the `.exe` from the `bin` folder or a terminal, or from a Visual Studio launch profile whose `commandName` is `Project`.

Run the app packaged. In [project mode](usage.md#project-mode-net-sdk-projects), `winapp run` builds the project, installs the Windows App Runtime if it's missing, registers the build output, and starts the app through its package:

```powershell
winapp run .
```

Or run the app unpackaged. WinApp CLI builds it with `WindowsPackageType=None` and installs the Windows App Runtime it needs before it starts the `.exe`:

```powershell
winapp run . -p WindowsPackageType=None
```

To build the app unpackaged every time, set `<WindowsPackageType>None</WindowsPackageType>` in the project file. A .NET MAUI project targets several platforms, so add its Windows target framework to either command, for example `winapp run . -f net10.0-windows10.0.19041.0`.

## If your error isn't listed

- Run the command again with `--verbose` to see each step and the full error.
- If your app starts and then crashes, run it with `winapp run --debug-output` to capture the exception and stack trace. See [Debugging with package identity](debugging.md#scenario-e-capture-debug-output-and-crash-diagnostics).
- For other install and registration errors, see [Troubleshooting packaging, deployment, and query of Windows apps](https://learn.microsoft.com/windows/win32/appxpkg/troubleshooting).
- To report a problem with WinApp CLI, [open an issue on GitHub](https://github.com/microsoft/WinAppCli/issues).
