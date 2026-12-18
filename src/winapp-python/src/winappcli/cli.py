# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

import argparse
from collections.abc import Iterator
from contextlib import ExitStack, contextmanager, redirect_stdout, suppress
import io
from importlib.metadata import version
import os
from pathlib import Path
import platform
import sys

from .config import (
    DEFAULT_PACKAGE,
    BindingsConfig,
    add_config,
    load_config,
    try_load_config,
)
from .errors import WinappError
from .generate import generate, prepare_codegen
from .identity import clear_identity, run_with_identity
from .init_workspace import (
    GLOBAL_VALUE_OPTIONS, NativeWorkspace, find_init_workspaces, resolve_native_workspace, validate_init_workspace,
)
from .metadata import load_inventory
from .native import bundled_cli
from .paths import local_path
from .progress import Workflow
from .tools import forward_native, run_tool, signed_exit_code

HELP_FLAGS = frozenset({"--help", "-h", "-?", "/?"})
OUTPUT_OPTIONS = frozenset({"--verbose", "-v", "--quiet", "-q", "--json"})
RUN_VALUE_OPTIONS = frozenset({"--project", "--manifest", "--python"})
NATIVE_RUN_VALUE_OPTIONS = GLOBAL_VALUE_OPTIONS | frozenset({
    "--manifest", "--output-appx-directory", "--managed-appx-directory",
    "--args", "--executable", "--exe", "--configuration", "-c",
    "--arch", "--runtime", "-r", "--framework", "-f",
    "--property", "-p", "--project", "--on", "--expect-sandbox",
    "--devtools", "--devtools-sources", "--guest-inspector-application",
    "--profile", "--profile-mode", "--profile-duration-sec", "--profile-max-size-mib",
})


def _root_help() -> int:
    result = forward_native(bundled_cli(), ["--help"], Path.cwd())
    if result:
        return result
    print("\nPython Extensions:")
    for syntax, description in (
        ("init --add-python-bindings", "Set up SDKs and Python bindings"),
        ("restore", "Restore pinned SDKs and bindings"),
        ("generate", "Regenerate Python bindings"),
        ("update", "Update SDKs and Python bindings"),
        ("run --identity <script>", "Run a Python script with package identity"),
        ("identity clear", "Remove development identity and its environment"),
    ):
        print(f"  {syntax:26}  {description}")
    print(
        "\nPython quick start:\n"
        "  winapp init . --use-defaults --add-python-bindings\n"
        "  python -m venv .venv  # skip if it already exists\n"
        r"  .\.venv\Scripts\python.exe -m pip install -e .\.winapp\python\winapp_bindings" "\n"
        r"  winapp run --identity .\app.py" "\n"
        '\nUse "winapp <command> --help" for command options.',
        flush=True,
    )
    return 0


def _show_run_help(run_parser: argparse.ArgumentParser) -> int:
    print("Native run modes (non-Python inputs):", flush=True)
    result = forward_native(bundled_cli(), ["run", "--help"], Path.cwd())
    if not result:
        print("\nPython run workflow:\n"
              "Python .py scripts require --identity and use a private development environment. "
              "Run ordinary scripts with your own Python interpreter or project manager. "
              "Other inputs use the native syntax above.", flush=True)
        run_parser.add_argument("-h", "--help", action="help",
                                help="Show native run help followed by Python run options.")
        run_parser.print_help()
    return result


def _boolean(value: str) -> bool:
    if value.lower() not in {"true", "false"}:
        raise argparse.ArgumentTypeError("expected true or false")
    return value.lower() == "true"


def _add_output_options(parser: argparse.ArgumentParser) -> None:
    for names, help_text in (
        (("--verbose", "-v"), "Show native CLI and codegen output."),
        (("--quiet", "-q"), "Suppress wrapper status without changing application output."),
        (("--json",), argparse.SUPPRESS),
    ):
        parser.add_argument(*names, type=_boolean, nargs="?", const=True,
                            default=argparse.SUPPRESS, help=help_text)


def build_parser() -> tuple[argparse.ArgumentParser, argparse.ArgumentParser]:
    parser = argparse.ArgumentParser(
        prog="winapp",
        add_help=False,
        allow_abbrev=False,
        description="Set up Python bindings and run scripts with package identity.",
    )
    parser.set_defaults(verbose=False, quiet=False, json=False)
    commands = parser.add_subparsers(dest="command", required=True)
    generate_help = "Regenerate Python bindings from the project's SDK metadata."
    child = commands.add_parser("generate", allow_abbrev=False, help=generate_help, description=generate_help)
    child.add_argument("--project", type=Path, default=Path.cwd(),
                       help="Project directory (default: current directory).")
    child.add_argument("--force", action="store_true", help="Regenerate even when inputs are unchanged.")
    _add_output_options(child)

    identity = commands.add_parser("identity", allow_abbrev=False, help="Manage this project's development identity.")
    _add_output_options(identity)
    identity_commands = identity.add_subparsers(dest="identity_command", required=True)
    clear = identity_commands.add_parser(
        "clear",
        allow_abbrev=False,
        help="Remove this project's development identity and private environment.",
        description="Remove this project's development identity and private environment. Application data is kept.",
    )
    clear.add_argument("--project", type=Path, default=Path.cwd(),
                       help="Project directory (default: current directory).")
    _add_output_options(clear)

    run = commands.add_parser("run", add_help=False, allow_abbrev=False,
                              help="Run a Python script with package identity.",
                              epilog="Arguments after '--' go to the script.")
    run.add_argument("--identity", action="store_true",
                     help="Run with package identity using the selected Python environment's installed packages.")
    run.add_argument("--project", type=Path, default=Path.cwd(),
                     help="Project directory (default: current directory).")
    run.add_argument("--manifest", type=Path,
                     help="Identity only: project manifest (default: auto-detect in project).")
    _add_output_options(run)
    run.add_argument("--python", type=Path,
                     help="Application interpreter (default: project .venv, otherwise the Python running winapp). "
                          "Install bindings and dependencies in that environment.")
    run.add_argument("script", type=Path, nargs="?", help="Project-local .py script to execute.")
    return parser, run


def _command_index(argv: list[str]) -> int:
    index = 0
    while index < len(argv):
        name, separator, _ = argv[index].replace(":", "=", 1).partition("=")
        if name not in OUTPUT_OPTIONS and name not in GLOBAL_VALUE_OPTIONS:
            break
        index += 1
        if not separator and index < len(argv) and (
            name in GLOBAL_VALUE_OPTIONS or argv[index].lower() in {"true", "false"}
        ):
            index += 1
    return index


def _reorder_leading_output_options(argv: list[str], command_index: int) -> list[str]:
    if command_index <= 0:
        return argv
    leading_global: list[str] = []
    leading_output: list[str] = []
    index = 0
    while index < command_index:
        token = argv[index]
        name, separator, _ = token.replace(":", "=", 1).partition("=")
        if name in OUTPUT_OPTIONS:
            leading_output.append(token)
            index += 1
            if not separator and index < command_index and argv[index].lower() in {"true", "false"}:
                leading_output.append(argv[index])
                index += 1
        else:
            leading_global.append(token)
            index += 1
            if not separator and index < command_index and name in GLOBAL_VALUE_OPTIONS:
                leading_global.append(argv[index])
                index += 1
    if not leading_output:
        return argv
    return [*leading_global, argv[command_index], *leading_output, *argv[command_index + 1:]]


def _classify_run(parsed: list[str], command_index: int) -> tuple[str, int]:
    boundary = parsed.index("--") if "--" in parsed else len(parsed)
    tokens = [*parsed[:command_index], *parsed[command_index + 1:boundary]]
    is_help = False
    has_identity = False
    has_python_option = False
    project_value: str | None = None
    positionals: list[str] = []
    index = 0
    while index < len(tokens):
        token = tokens[index]
        index += 1
        name, separator, value = token.partition("=")
        if not separator and token.startswith("-"):
            name, separator, value = token.partition(":")
        if not separator and name in HELP_FLAGS:
            is_help = True
            continue
        if name in OUTPUT_OPTIONS:
            if not separator and index < len(tokens) and tokens[index].lower() in {"true", "false"}:
                index += 1
            continue
        if name == "--identity" and not separator:
            has_identity = True
            continue
        if name in NATIVE_RUN_VALUE_OPTIONS | {"--python"}:
            if name == "--python":
                has_python_option = True
            if not separator and index < len(tokens):
                if name in {"--property", "-p"} and tokens[index].startswith("-"):
                    continue
                value = tokens[index]
                index += 1
            if name == "--project" and value:
                project_value = value
            continue
        if token.startswith("-"):
            continue
        positionals.append(token)
    if is_help:
        return "help", boundary
    base_dir = Path(project_value) if project_value else Path.cwd()
    first = positionals[0] if positionals else None
    is_py_script = (
        first is not None
        and Path(first).suffix.lower() == ".py"
        and not (base_dir / first).is_dir()
    )
    if is_py_script or has_python_option or (has_identity and not positionals):
        return "python", boundary
    return "native", boundary


def _normalize_output_options(argv: list[str], command_index: int) -> list[str]:
    command = argv[command_index]
    leading: list[str] = []
    index = 0
    while index < command_index:
        token = argv[index]
        name, separator, _ = token.replace(":", "=", 1).partition("=")
        if name in GLOBAL_VALUE_OPTIONS:
            index += 1 if separator else 2
            continue
        leading.append(token)
        index += 1
    arguments = leading + argv[command_index + 1:]
    normalized = [command]
    script = None
    extra_positionals: list[str] = []
    index = 0
    while index < len(arguments):
        argument = arguments[index]
        if argument == "--":
            break
        if command == "run" and not argument.startswith("-"):
            if script is None:
                script = argument
            else:
                extra_positionals.append(argument)
            index += 1
            continue
        name, separator, value = argument.partition("=")
        if not separator and argument.startswith("-"):
            name, separator, value = argument.partition(":")
        if command == "run" and name in RUN_VALUE_OPTIONS:
            if separator:
                normalized.append(f"{name}={value}")
                index += 1
            else:
                normalized.extend(arguments[index:index + 2])
                index += 2
            continue
        index += 1
        if name in OUTPUT_OPTIONS:
            if not separator:
                value = "true"
                if index < len(arguments) and arguments[index].lower() in {"true", "false"}:
                    value = arguments[index]
                    index += 1
            argument = f"{name}={value}"
        normalized.append(argument)
    if script is not None:
        normalized.append(script)
    normalized.extend(extra_positionals)
    return normalized + arguments[index:]


def _bindings_after_sdk(
    config: BindingsConfig, *, verbose: bool, force: bool = False, config_directory: Path | None = None,
    progress: Workflow | None = None, upgrade_codegen: bool = False,
) -> None:
    project = config.project
    inventory = load_inventory(project, config_directory)
    with ExitStack() as lifetime:
        workflow = progress or lifetime.enter_context(Workflow("Preparing Python bindings", verbose=verbose))
        executable = None
        selected = config.codegen_version
        if upgrade_codegen:
            # An explicit update must resolve the latest generator even when the old output is current.
            executable, selected = lifetime.enter_context(prepare_codegen(project, None, verbose=verbose, progress=workflow))
            config = load_config(project)
        elif selected is None:
            raise WinappError("The project has no codegen-version recorded. "
                              "Run 'winapp init . --use-defaults --add-python-bindings' or 'winapp update' to record it.")
        generate(config, executable, selected, verbose=verbose, force=force, progress=workflow, inventory=inventory)


def _require_supported_python() -> None:
    if sys.platform != "win32" or platform.python_implementation() != "CPython":
        raise WinappError("Python bindings require CPython on Windows x64 or ARM64.")
    if platform.machine().lower() not in {"amd64", "x86_64", "arm64", "aarch64"} or sys.maxsize <= 2**32:
        raise WinappError("Python bindings require a 64-bit x64 or ARM64 Python interpreter.")


def _configure_after_init(project: Path, *, reset: bool, config_only: bool, verbose: bool) -> None:
    _require_supported_python()
    existing = try_load_config(project)
    package = existing.package if existing is not None else DEFAULT_PACKAGE
    with Workflow("Setting up Python bindings", verbose=verbose) as workflow:
        with workflow.step("Configure project", "Project configured"):
            if existing is None or reset:
                add_config(project, package, reset=reset)
        if config_only:
            with prepare_codegen(project, load_config(project).codegen_version, verbose=verbose, progress=workflow):
                pass
            workflow.succeed("Bindings configured; run 'winapp restore' to generate them.")
            return
        config = load_config(project)
        _bindings_after_sdk(config, verbose=verbose, progress=workflow, upgrade_codegen=config.codegen_version is None)


def _confirmation(title: str) -> bool:
    while True:
        try:
            answer = input(f"{title} [y/n] (y): ").strip().lower()
        except EOFError as error:
            raise WinappError("Input ended during Python bindings confirmation; no bindings settings were changed.") from error
        if answer in {"", "y", "yes", "true"}:
            return True
        if answer in {"n", "no", "false"}:
            return False


@contextmanager
def _quiet_output(quiet: bool) -> Iterator[None]:
    if quiet:
        with open(os.devnull, "w", encoding="utf-8") as output, redirect_stdout(output):
            yield
    else:
        yield


def _finish_init(workspace: NativeWorkspace, *, add: bool, interactive: bool) -> int:
    quiet = "--quiet" in workspace.flags
    if workspace.skip_bindings:
        if add:
            raise WinappError("--add-python-bindings needs configured SDK metadata; this init mode skips bindings.")
        if not quiet:
            print("Python bindings were not generated: this init mode skips bindings.", flush=True)
        return 0
    project = local_path(workspace.project) if workspace.project is not None else None
    confirmed = False
    if project is None:
        if not interactive or quiet:
            raise WinappError("The bindings target cannot be confirmed. Specify a directory or use --use-defaults.")
        working_directory = Path.cwd()
        candidates = find_init_workspaces(working_directory, config_only=workspace.config_only)
        if not candidates:
            if add:
                raise WinappError(
                    "Native init completed, but no usable project-local SDK configuration was found. "
                    "Run 'winapp init <project-directory> --use-defaults --add-python-bindings'."
                )
            print(
                "Python bindings were not generated: no usable project-local SDK configuration was found.",
                flush=True,
            )
            return 0
        print("SDK artifacts identify possible bindings targets, not the project selected by native.", flush=True)
        if len(candidates) == 1:
            project = candidates[0]
        else:
            for index, candidate in enumerate(candidates, 1):
                print(f"  {index}. {candidate.relative_to(working_directory) or '.'}", flush=True)
            print("  0. Leave Python bindings unchanged", flush=True)
            while True:
                try:
                    answer = input("Select the Python bindings target (0 to skip): ").strip()
                except EOFError as error:
                    raise WinappError("Input ended during bindings target selection; no Python files were changed.") from error
                if answer.isdecimal() and 0 <= int(answer) <= len(candidates):
                    selected = int(answer)
                    if selected == 0:
                        return 0
                    project = candidates[selected - 1]
                    break
                print("Enter one of the listed numbers.", flush=True)
        confirmed = _confirmation(f"Configure Python bindings in {project}?")
        if not confirmed:
            return 0
    if any(path.suffix.lower() == ".csproj" and path.is_file() for path in project.iterdir()):
        if add or confirmed or try_load_config(project) is not None:
            raise WinappError(
                "Native init completed, but --add-python-bindings is not supported for .NET projects (.csproj). "
                "Native initialization changes have been kept; Python files were not changed. "
                "Initialize Python bindings in a separate directory."
            )
        return 0
    if workspace.config_directory is not None and local_path(workspace.config_directory) != project:
        if add:
            raise WinappError("--add-python-bindings needs project-local winapp.yaml and .winapp metadata.")
        if not quiet:
            print(
                "Python bindings were not generated: native init did not prepare "
                "project-local winapp.yaml and .winapp metadata.", flush=True,
            )
        return 0
    requested = add or confirmed
    prompt = interactive and "--use-defaults" not in workspace.flags and not requested
    reset = False
    if try_load_config(project) is not None:
        reset = prompt and _confirmation("Python bindings are already configured. Reset metadata selections to defaults?")
    elif not requested:
        if not prompt or not _confirmation("Add Python bindings to call Windows App SDK APIs directly from Python?"):
            return 0
    validate_init_workspace(project, config_only=workspace.config_only)
    with _quiet_output(quiet):
        _configure_after_init(project, reset=reset, config_only=workspace.config_only, verbose="--verbose" in workspace.flags)
    return 0


def _sdk_command(arguments: list[str], command_index: int) -> int:
    directory = Path.cwd()
    command = arguments[command_index]
    boundary = arguments.index("--") if "--" in arguments else len(arguments)
    options = arguments[:boundary]
    add = command == "init" and "--add-python-bindings" in options
    if add:
        arguments = [arg for arg in options if arg != "--add-python-bindings"] + arguments[boundary:]
    interactive = sys.stdin.isatty() and not os.environ.get("CI")
    workspace = resolve_native_workspace(arguments[:command_index] + arguments[command_index + 1:], directory,
                                         noninteractive=command != "init" or not interactive)
    info = not (HELP_FLAGS | {"--cli-schema", "--version"}).isdisjoint(options)
    if add and not info:
        if "--sparse" in workspace.flags or workspace.setup_sdks == "none":
            raise WinappError("--add-python-bindings is incompatible with --sparse or --setup-sdks none; bindings need SDK metadata.")
        if sys.stdin.isatty() and "--use-defaults" not in workspace.flags:
            raise WinappError("--add-python-bindings requires non-interactive setup. Add --use-defaults, "
                              "or omit --add-python-bindings to choose interactively.")
    native = bundled_cli()
    native_arguments = _reorder_leading_output_options(arguments, command_index)
    created_winapp = None
    if command in {"restore", "update"} and not info and not workspace.skip_bindings and workspace.project is not None:
        try:
            project_path = local_path(workspace.project)
            yaml_dir = local_path(workspace.config_directory) if workspace.config_directory is not None else project_path
            if (
                project_path.is_dir()
                and (project_path / "pyproject.toml").is_file()
                and (yaml_dir / "winapp.yaml").is_file()
                and try_load_config(project_path) is not None
            ):
                child_winapp = local_path(project_path / ".winapp", boundary=project_path)
                if not child_winapp.exists():
                    child_winapp.mkdir()
                    created_winapp = child_winapp
        except WinappError:
            pass
    result = forward_native(native, native_arguments, directory)
    if result and created_winapp is not None:
        with suppress(OSError):
            created_winapp.rmdir()
    if result or info:
        if not result and command == "init" and not HELP_FLAGS.isdisjoint(options):
            print("\nPython Options:\n  --add-python-bindings  Generate Python bindings during non-interactive setup.\n"
                  "\nExample:\n  winapp init . --use-defaults --add-python-bindings\n\nInstall application dependencies separately.\n"
                  "Without a directory, interactive init asks you to confirm the bindings target.", flush=True)
        return result
    if command == "init":
        return _finish_init(workspace, add=add, interactive=interactive)
    if workspace.skip_bindings:
        return 0
    if workspace.project is None:
        print("Native command completed, but its bindings directory could not be determined. "
              "For Python bindings, run 'winapp generate --project <directory>'.", file=sys.stderr)
        return 0
    if not (workspace.project / "pyproject.toml").is_file():
        return 0
    config = try_load_config(workspace.project)
    if config is None:
        return 0

    _require_supported_python()
    update = command == "update"
    verbose = "--verbose" in workspace.flags
    with _quiet_output(bool(workspace.flags & {"--quiet", "--json"})):
        if update:
            # Native update changes SDK pins; restore refreshes the metadata used by codegen.
            restore_args = [str(native), "restore", *(["-v"] if verbose else [])]
            if workspace.config_directory is not None:
                restore_args.extend(["--config-dir", str(workspace.config_directory)])
            run_tool(restore_args, config.project, verbose=verbose)
        _bindings_after_sdk(config, verbose=verbose, upgrade_codegen=update, config_directory=workspace.config_directory)
    return 0


def main(argv: list[str] | None = None) -> int:
    for stream in (sys.stdout, sys.stderr):
        if isinstance(stream, io.TextIOWrapper):
            stream.reconfigure(encoding="utf-8", errors="replace")
    parsed = list(sys.argv[1:] if argv is None else argv)
    try:
        if not parsed:
            return _root_help() or 2
        command_index = _command_index(parsed)
        command = parsed[command_index] if command_index < len(parsed) else None
        if command in {"init", "restore", "update"}:
            return _sdk_command(parsed, command_index)
        if command in {"--help", "-h", "help"}:
            return _root_help()
        if command == "--version":
            print(f"Python Package: microsoft-winappcli v{version('microsoft-winappcli')}", flush=True)
            native = bundled_cli()
            print("Native CLI:", flush=True)
            return forward_native(native, ["--version"], Path.cwd())
        if command not in {"generate", "run", "identity"}:
            return forward_native(bundled_cli(), parsed, Path.cwd())
        parser, run_parser = build_parser()
        script_args: list[str] = []
        if command == "run":
            mode, boundary = _classify_run(parsed, command_index)
            if mode == "help":
                return _show_run_help(run_parser)
            if mode == "native":
                native = bundled_cli()
                return forward_native(native, _reorder_leading_output_options(parsed, command_index), Path.cwd())
            args, unknown = parser.parse_known_args(_normalize_output_options(parsed[:boundary], command_index))
            if unknown:
                parser.error(f"unrecognized arguments: {' '.join(unknown)}. Pass script arguments after '--'.")
            script_args = parsed[boundary + 1:]
        else:
            args = parser.parse_args(_normalize_output_options(parsed, command_index))
        if args.json:
            parser.error("--json is not supported for Python workflows; use a native command or pass it to the script after '--'.")
        if args.quiet and args.verbose:
            parser.error("Cannot specify both --quiet and --verbose options together.")
        _require_supported_python()

        if args.command == "run":
            if args.script is None:
                parser.error("the following arguments are required: script")
            if not args.identity:
                raise WinappError(
                    "Python scripts require --identity when using 'winapp run'. "
                    "For ordinary execution, use your own Python interpreter or project manager, "
                    "for example 'python app.py' or 'poetry run python app.py'."
                )
            native = bundled_cli()
            return signed_exit_code(run_with_identity(
                local_path(args.project), args.script, script_args, native, args.manifest,
                python_option=args.python, verbose=args.verbose, quiet=args.quiet,
            ))

        with _quiet_output(args.quiet):
            if args.command == "identity":
                return clear_identity(local_path(args.project))
            _bindings_after_sdk(load_config(local_path(args.project)), verbose=args.verbose, force=args.force)
        return 0
    except (WinappError, OSError, UnicodeError) as error:
        print(f"error: {error}", file=sys.stderr)
        return 1
    except KeyboardInterrupt:
        print("Cancelled.", file=sys.stderr)
        return 130
