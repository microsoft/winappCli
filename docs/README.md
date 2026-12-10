<!-- mslearn: true -->
<!-- ms.topic: overview -->
<!-- description: Use WinApp CLI to create, run, debug, test, and package WinUI apps, and to add Windows APIs, identity, and MSIX to apps on any framework. -->
# Windows App Development CLI (WinApp CLI)

> [!IMPORTANT]
> The Windows App Development CLI is currently in **public preview**. Features and commands may change before the final release. Share your feedback by [creating an issue](https://github.com/microsoft/WinAppCli/issues).

The Windows App Development CLI (WinApp CLI) is a command-line tool for building Windows apps with the framework you choose. It works from a terminal, the editor you prefer, or an AI coding agent.

- **WinUI apps:** create, run, debug, test, and package [WinUI](https://learn.microsoft.com/windows/apps/winui/winui3/) apps without opening Visual Studio.
- **Cross-platform and other frameworks:** bring Windows features to your existing Electron, Flutter, Tauri, Rust, .NET, or C++ app without changing frameworks. WinApp CLI sets up the [Windows App SDK](https://learn.microsoft.com/windows/apps/windows-app-sdk/) and Windows SDK, gives your app package identity so you can call APIs like notifications and on-device AI, and packages it as MSIX for the Microsoft Store or your own distribution.

## Key benefits of WinApp CLI

**Create and run WinUI apps from the terminal**

`winapp new` creates a WinUI app from the official templates, including blank, NavigationView, TabView, and MVVM starters. `winapp run` builds the project, installs the matching Windows App Runtime, and launches the app, whether it's packaged or unpackaged. [Build your first WinUI app](https://learn.microsoft.com/windows/apps/get-started/start-here)

**Debug with package identity and crash diagnostics**

Run your app with package identity so you can test notifications, on-device AI, and other APIs that require identity. Add `--debug-output` to capture debug messages and crash dumps. For WinUI crashes, WinApp CLI decodes stowed exceptions to point you at the XAML event handler that failed. [Debugging with package identity](debugging.md)

**Ground AI coding agents in real WinUI code**

`winapp find-ui` returns working XAML and C# from the WinUI 3 Gallery and the Windows Community Toolkit. `winapp find-api` inspects the Windows Runtime APIs your project references. Agents use them to generate code from real samples and metadata instead of guessing. [Use WinApp CLI with AI agents](#use-winapp-cli-with-ai-agents)

**Automate and test your app's UI**

`winapp ui` inspects and interacts with running apps through UI Automation, and captures screenshots and recordings. Run your app in Windows Sandbox to test it in a clean environment. [UI automation](ui-automation.md)

**Package, sign, and ship**

`winapp pack` builds your project, packages it as MSIX, and signs it in one step. Generate development certificates locally, sign release builds with Azure Trusted Signing, and install WinApp CLI on GitHub Actions or Azure DevOps runners. [Package your app](usage.md#pack)

**Bring Windows features to any framework**

Add the Windows SDK and Windows App SDK, package identity, and MSIX packaging to apps built with .NET, C++, Electron, Flutter, Rust, or Tauri, without changing your build system. [See supported frameworks](#supported-frameworks)

## Get started with WinUI

After you [install WinApp CLI](#installation) and the [.NET SDK](https://dotnet.microsoft.com/download), create and run a WinUI app:

```powershell
winapp new --name MyWinUIApp --template winui-navview --use-defaults
cd MyWinUIApp
winapp run
```

When you're ready to test a package locally, generate a development certificate and create a signed MSIX package:

```powershell
winapp cert generate --manifest ./Package.appxmanifest
winapp pack ./MyWinUIApp.csproj -c Release --cert ./devcert.pfx
```

The development certificate uses a default password and is for local testing only. Before you distribute your app, sign it with a trusted certificate, for example with [`winapp az-sign`](usage.md#az-sign). For more information, see [Security](security.md#the-default-password).

For a step-by-step walkthrough that includes setup and your first UI change, see [Build your first WinUI app](https://learn.microsoft.com/windows/apps/get-started/start-here). To see all available templates, run `winapp new --list`. For the complete workflow, including debugging, UI automation, and packaging, see [Using WinApp CLI with WinUI](guides/winui.md).

## Installation

### WinGet

The easiest way to install the CLI is via WinGet (Windows Package Manager):

```powershell
winget install Microsoft.winappcli --source winget
```

If you use the WinGet PowerShell module, run `Install-WinGetPackage Microsoft.winappcli` instead.

### NPM

For Electron projects, install via NPM:

```powershell
npm install @microsoft/winappcli --save-dev
```

### Python (Preview)

For Python projects, install the preview package from PyPI once published (or follow the [Python guide](guides/python.md) to install a local wheel):

```powershell
python -m pip install --upgrade microsoft-winappcli
```

### GitHub Actions / Azure DevOps

For CI/CD pipelines, use the [`setup-WinAppCli`](https://github.com/microsoft/setup-WinAppCli) action to automatically install the CLI on your runners/agents.

### Manual download

Download the latest build from [GitHub Releases](https://github.com/microsoft/WinAppCli/releases/latest).

## Verify installation

Once installed, verify the installation by calling the CLI:

```bash
winapp --help
```

Or if using Electron/Node.js:

```bash
npx winapp --help
```

## Use WinApp CLI with AI agents

WinApp CLI is designed to work well with AI coding agents. Commands such as `find-ui` and `find-api` return machine-readable output with `--json`, so an agent can look up real WinUI samples and Windows Runtime APIs before it writes code.

Install the agent plugins to give your agent skills for WinApp CLI and WinUI:

- `winappcli`: an agent and skills for WinApp CLI commands, workflows, and troubleshooting.
- `winui`: skills for building, packaging, and testing WinUI 3 apps.

```powershell
# GitHub Copilot CLI
copilot plugin marketplace add microsoft/WinAppCli
copilot plugin install winappcli@winappcli
copilot plugin install winui@winappcli

# Claude Code
claude plugin marketplace add microsoft/WinAppCli
claude plugin install winappcli@winappcli
claude plugin install winui@winappcli

# OpenAI Codex
codex plugin marketplace add microsoft/WinAppCli
codex plugin add winappcli@winappcli
codex plugin add winui@winappcli
```

If you work in Visual Studio Code, the [WinApp VS Code extension](https://learn.microsoft.com/windows/apps/develop/ai-assisted/vs-code-tools#winapp-vs-code-extension) runs WinApp CLI commands from the editor and launches your app with package identity when you press **F5**. Install it from the [Visual Studio Marketplace](https://marketplace.visualstudio.com/items?itemName=Microsoft-WinAppCLI.winapp).

## Supported frameworks

WinApp CLI works with WinUI and other app frameworks:

| Framework | Guide |
|-----------|-------|
| WinUI | [Get started with WinUI](guides/winui.md) |
| .NET / WPF / WinForms | [Get started with .NET](guides/dotnet.md) |
| .NET MAUI | [Get started with .NET MAUI](guides/maui.md) |
| C++ (CMake) | [Get started with C++](guides/cpp.md) |
| Electron | [Get started with Electron](guides/electron/index.md) |
| Rust | [Get started with Rust](guides/rust.md) |
| Tauri | [Get started with Tauri](guides/tauri.md) |
| Flutter | [Get started with Flutter](guides/flutter.md) |
| Python (Preview) | [Get started with Python](guides/python.md) |

Additional guides:
- [Packaging an EXE/CLI](guides/packaging-cli.md): step-by-step guide for packaging an existing EXE/CLI as MSIX
- [.NET file-based apps](guides/dotnet-file-based.md): run a single `.cs` file with package identity, no project file or manifest required
- [Sparse packaging](guides/sparse.md): give an unpackaged app package identity with an identity-only (sparse) MSIX and external content
- [Shell Completion](guides/shell-completion.md): enable tab completion for commands, options, and values in PowerShell, bash, zsh, and fish
- [DevTools](guides/devtools.md): inspect a running WinUI 3 app, try live property changes, and leave comments for an agent ([advanced](guides/devtools-advanced.md), [Reactor apps](guides/devtools-reactor.md))
- [Security guidance](security.md): what development certificates and Developer Mode change on your machine, how to handle `devcert.pfx`, and how to sign for production

## Commands overview

| Category | Commands |
|----------|----------|
| **Create & set up** | [new](usage.md#new), [init](usage.md#init), [restore](usage.md#restore), [update](usage.md#update) |
| **Run & debug** | [run](usage.md#run), [create-debug-identity](usage.md#create-debug-identity), [embed-identity](usage.md#embed-identity), [unregister](usage.md#unregister) |
| **Packaging** | [pack](usage.md#pack) |
| **Manifests** | [manifest generate](usage.md#manifest-generate), [manifest update-assets](usage.md#manifest-update-assets), [manifest add-alias](usage.md#manifest-add-alias) |
| **Certificates & Signing** | [cert generate](usage.md#cert-generate), [cert install](usage.md#cert-install), [sign](usage.md#sign), [az-sign](usage.md#az-sign), [create-external-catalog](usage.md#create-external-catalog) |
| **Code search for agents** | [find-ui](usage.md#find-ui), [find-api](usage.md#find-api) |
| **UI automation & Sandbox** | [ui](usage.md#ui), [devtools](usage.md#devtools), [target](usage.md#target) |
| **Utilities** | [tool](usage.md#tool), [store](usage.md#store), [get-winapp-path](usage.md#get-winapp-path), [config](usage.md#config), [complete](usage.md#shell-completion) |
| **Node.js/Electron** | [node create-addon](usage.md#node-create-addon), [node generate-bindings](usage.md#node-generate-bindings), [node add-electron-debug-identity](usage.md#node-add-electron-debug-identity), [node clear-electron-debug-identity](usage.md#node-clear-electron-debug-identity) |

For the full CLI reference, see [CLI reference](usage.md).

## Samples

The [samples folder](https://github.com/microsoft/WinAppCli/tree/main/samples) on GitHub has a runnable project for each supported framework:

| Sample | Description |
|--------|-------------|
| [WinUI app](https://github.com/microsoft/WinAppCli/tree/main/samples/winui-app) | Packaged WinUI app registered and launched with `winapp run` |
| [WinUI unpackaged app](https://github.com/microsoft/WinAppCli/tree/main/samples/winui-unpackaged-app) | Unpackaged WinUI app launched with `winapp run` |
| [WinUI solution](https://github.com/microsoft/WinAppCli/tree/main/samples/winui-solution) | Multi-project solution (app and test project) that shows how `winapp run` selects the app project |
| [C++ WinUI app](https://github.com/microsoft/WinAppCli/tree/main/samples/cpp-app-winui) | WinUI window built in C++ with CMake, without XAML or MSBuild |
| [WPF app](https://github.com/microsoft/WinAppCli/tree/main/samples/wpf-app) | WPF desktop app |
| [.NET MAUI app](https://github.com/microsoft/WinAppCli/tree/main/samples/maui-app) | .NET MAUI Windows project packaged and signed with WinApp CLI |
| [C++ app](https://github.com/microsoft/WinAppCli/tree/main/samples/cpp-app) | Native C++ Win32 app built with CMake |
| [Electron](https://github.com/microsoft/WinAppCli/tree/main/samples/electron) | Electron Forge app with a manifest, assets, and native C++ and C# addons |
| [Rust app](https://github.com/microsoft/WinAppCli/tree/main/samples/rust-app) | Rust app that calls Windows APIs |
| [Tauri app](https://github.com/microsoft/WinAppCli/tree/main/samples/tauri-app) | Tauri app with a Rust backend |
| [Flutter app](https://github.com/microsoft/WinAppCli/tree/main/samples/flutter-app) | Flutter desktop app with package identity and the Windows App SDK |
| [Python identity](https://github.com/microsoft/WinAppCli/tree/main/samples/python-identity) | Python console app with DynWinRT bindings and development package identity (Preview) |
| [Sparse app](https://github.com/microsoft/WinAppCli/tree/main/samples/sparse-app) | WPF app with sparse packaging (identity-only MSIX) and an installer |

## Why package identity?

Many Windows APIs require your app to have package identity. With identity, your app gains access to features like notifications, OS integration, and on-device AI. WinUI app templates include a package manifest, so `winapp run` gives them identity by default. For a full list of what package identity unlocks and help choosing the right packaging model, see [Packaging overview](https://learn.microsoft.com/windows/apps/package-and-deploy/packaging/).

## Open source

WinApp CLI is open source. You can find the source code, file issues, and contribute on [GitHub](https://github.com/microsoft/WinAppCli). For help, see [Support](https://github.com/microsoft/WinAppCli/blob/main/SUPPORT.md).

## Related topics

- [Build your first WinUI app](https://learn.microsoft.com/windows/apps/get-started/start-here)
- [WinUI overview](https://learn.microsoft.com/windows/apps/winui/winui3/)
- [CLI reference](usage.md)
- [Debugging with package identity](debugging.md)
- [Security guidance](security.md)
- [UI automation](ui-automation.md)
- [Windows Sandbox execution](sandbox-execution.md)
- [NPM programmatic API](npm-usage.md)
- [Framework guides](guides/dotnet.md)
- [Windows App SDK documentation](/windows/apps/windows-app-sdk/)
- [MSIX packaging documentation](/windows/msix/)
