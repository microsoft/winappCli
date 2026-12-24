// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.Extensions.Logging;
using Spectre.Console;
using System.Text.RegularExpressions;
using WinApp.Cli.Helpers;

namespace WinApp.Cli.Commands;

internal partial class NewCommand
{
    /// <summary>The one template winapp ships itself. It needs Rust, and neither the .NET SDK nor the WinUI template pack.</summary>
    internal static readonly WinUiTemplateEntry RustReactorTemplate =
        new("Rust Reactor App (Experimental)", ["rust-reactor"], "Rust", "project", "Windows/WinUI/Desktop/Reactor/Experimental");

    private const string RustReactorCargoToml = """
        [package]
        name = "{name}"
        version = "0.1.0"
        edition = "2024"

        [dependencies]
        windows-reactor = "0.101"

        """;

    private const string RustReactorMain = """
        // Keep println! output visible in debug builds, and open no console window in release builds.
        #![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

        use windows_reactor::*;

        #[derive(Clone, Copy)]
        enum Message {
            Increment,
            Reset,
        }

        struct Counter {
            count: i32,
        }

        impl Component for Counter {
            type Input = ();
            type Message = Message;

            fn create(_input: &(), _context: &ComponentContext<Self>) -> Self {
                Self { count: 0 }
            }

            fn update(&mut self, message: Message, _context: &ComponentContext<Self>) {
                match message {
                    Message::Increment => self.count += 1,
                    Message::Reset => self.count = 0,
                }
            }

            fn view(&self, _input: &(), context: &mut ViewContext<Self>) -> View {
                let content = StackPanel::new().spacing(12.0).margin(24.0).children((
                    TextBlock::new()
                        .text(format!("Count: {}", self.count))
                        .font_size(28.0)
                        .automation_id("CountText"),
                    Button::new()
                        .automation_id("IncrementButton")
                        .on_click(context.message(Message::Increment))
                        .content("Increment"),
                    Button::new()
                        .automation_id("ResetButton")
                        .on_click(context.message(Message::Reset))
                        .content("Reset"),
                ));
                context.window_frame("{name}", content)
            }
        }

        fn main() {
            App::run_component::<Counter>(()).unwrap();
        }

        """;

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]*$")]
    private static partial Regex CargoPackageName();

    public partial class Handler
    {
        private int CreateRustReactorApp(string? name, DirectoryInfo? output, DirectoryInfo currentDir, bool force, bool isJson, bool quiet, InvocationTelemetry tel)
        {
            tel.Template = RustReactorTemplate.ShortName;
            name ??= output?.Name ?? "ReactorApp";
            var outputDir = output ?? new DirectoryInfo(Path.Join(currentDir.FullName, name));

            int Fail(int exitCode, string error)
            {
                if (isJson)
                {
                    PrintJson(false, RustReactorTemplate.ShortName, name, outputDir.FullName, error, experimental: true);
                }
                else
                {
                    logger.LogError("{Error} {Detail}", UiSymbols.Error, error);
                }
                return exitCode;
            }

            if (!CargoPackageName().IsMatch(name))
            {
                return Fail(ExitInvalidArgs, $"Invalid name '{name}'. A Rust app name starts with a letter and holds only letters, digits, '-' and '_'.");
            }
            try
            {
                if (outputDir.Exists && !force && outputDir.EnumerateFileSystemInfos().Any())
                {
                    return Fail(ExitInvalidArgs, $"Output directory '{outputDir.FullName}' is not empty. Use --force to scaffold into it anyway.");
                }
                Directory.CreateDirectory(Path.Join(outputDir.FullName, "src"));
                File.WriteAllText(Path.Join(outputDir.FullName, "Cargo.toml"), RustReactorCargoToml.Replace("{name}", name));
                File.WriteAllText(Path.Join(outputDir.FullName, ".gitignore"), "/target\n");
                File.WriteAllText(Path.Join(outputDir.FullName, "src", "main.rs"), RustReactorMain.Replace("{name}", name));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Fail(ExitScaffoldFailed, $"Could not create '{outputDir.FullName}': {ex.Message}");
            }

            if (isJson)
            {
                PrintJson(true, RustReactorTemplate.ShortName, name, outputDir.FullName, null, experimental: true);
            }
            else if (!quiet)
            {
                WriteSuccess(RustReactorTemplate, name, outputDir, currentDir);
            }
            return ExitSuccess;
        }
    }
}