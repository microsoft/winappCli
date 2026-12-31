# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

from contextlib import contextmanager, redirect_stdout
import io
import os
import threading
from unittest.mock import patch
import unittest

from winappcli.errors import WinappError
from winappcli.progress import CHECK, ERROR, FRAMES, Workflow


class TerminalOutput(io.StringIO):
    def __init__(self):
        super().__init__()
        self.advanced = threading.Event()

    def isatty(self):
        return True

    def write(self, text):
        if any(frame in text for frame in FRAMES[1:]):
            self.advanced.set()
        return super().write(text)


@contextmanager
def tty_output(output: io.StringIO, *, columns: int = 80, env: dict[str, str] | None = None):
    settings = {"TERM": "xterm", **(env or {})}
    with (
        patch.dict(os.environ, settings),
        patch("winappcli.progress.shutil.get_terminal_size", return_value=os.terminal_size((columns, 24))),
        redirect_stdout(output),
    ):
        if "NO_COLOR" not in settings:
            os.environ.pop("NO_COLOR", None)
        yield output


class ProgressTests(unittest.TestCase):
    def test_plain_output_reports_steps_and_failure(self):
        output = io.StringIO()
        with redirect_stdout(output):
            with Workflow("Preparing Python bindings") as progress:
                with progress.step("Generate bindings") as step:
                    step.complete("Bindings current: winapp_bindings")
                progress.succeed("Python bindings ready.")
        text = output.getvalue()
        self.assertIn(f"{CHECK} Bindings current: winapp_bindings", text)
        self.assertTrue(text.endswith(f"{CHECK} Python bindings ready.\n"))
        self.assertNotIn("\r", text)

        failed = io.StringIO()
        with redirect_stdout(failed), self.assertRaisesRegex(WinappError, "real failure"):
            with Workflow("Preparing Python bindings") as progress:
                progress.succeed("Python bindings ready.")
                with progress.step("Install dependencies", "Dependencies installed"):
                    raise WinappError("real failure")
        self.assertIn(f"{ERROR} Install dependencies", failed.getvalue())
        self.assertNotIn("Python bindings ready.", failed.getvalue())

    def test_tty_spinner_advances_and_stops_on_success_failure_and_interrupt(self):
        output = TerminalOutput()
        with tty_output(output):
            with Workflow("Preparing Python bindings") as progress:
                with progress.step("Generate bindings", "Bindings generated: winapp_bindings"):
                    self.assertTrue(output.advanced.wait(2), "Spinner did not advance during the step.")
                self.assertFalse(any(t.name == "winapp-progress" for t in threading.enumerate()))
                progress.succeed("Python bindings ready.")
        self.assertIn("\r", output.getvalue())
        self.assertIn(f"{CHECK} Bindings generated: winapp_bindings", output.getvalue())

        for failure in (WinappError("real failure"), KeyboardInterrupt()):
            with self.subTest(failure=type(failure).__name__):
                err_output = TerminalOutput()
                with tty_output(err_output), self.assertRaises(type(failure)):
                    with Workflow("Preparing Python bindings") as progress:
                        with progress.step("Install dependencies", "Dependencies installed"):
                            self.assertTrue(err_output.advanced.wait(2))
                            raise failure
                self.assertFalse(any(t.name == "winapp-progress" for t in threading.enumerate()))
                self.assertIn(f"{ERROR} Install dependencies", err_output.getvalue())
                self.assertNotIn(f"{CHECK} Dependencies installed", err_output.getvalue())

    def test_verbose_narrow_and_disabled_terminals_skip_spinner(self):
        for verbose, columns, env in (
            (True, 80, {}), (False, 10, {}), (False, 80, {"TERM": "dumb"}), (False, 80, {"NO_COLOR": "1"}),
        ):
            with self.subTest(verbose=verbose, columns=columns, env=env):
                output = TerminalOutput()
                with tty_output(output, columns=columns, env=env):
                    with Workflow("Preparing Python bindings", verbose=verbose) as progress:
                        with progress.step("Generate bindings"):
                            print("Detailed output", flush=True)
                text = output.getvalue()
                self.assertNotIn("\r", text)
                self.assertFalse(any(frame in text for frame in FRAMES))
