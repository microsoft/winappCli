# Skill execution contracts

`guard-skill-execution.ps1` is a contract-driven `preToolUse` policy engine. It is independent of TODO bookkeeping and can be reused by another Skill by supplying a different schema `1.0` contract.

A contract declares:

- how to recognize its active workspace from a marker and JSON requirements;
- shell executable and verb combinations that must be denied;
- opaque or dynamic process launchers that cannot be inspected safely.

The UWP policy is `skills/uwp-to-winapp/skill-execution-contract.json`. Plugin `hooks.json` passes that file to the generic guard. The guard persists workspace identity per contract and session so changing the shell working directory cannot bypass the boundary.

The guard leaves non-migration workspaces and sessions unchanged. In a UWP migration session, use `winapp migrate uwp dev build/run/ui` for target repair and diagnostics with recorded process identity. Raw WinApp and opaque/dynamic launchers remain denied. These diagnostics do not establish application equivalence.

The Agent Plugins 1.0 package discovers this hook under `com.github.copilot/hooks`. The repository-root legacy plugin points to the same hook file. Paths are resolved from `COPILOT_HOOK_DIR`, so both installation forms use the same script and contract.

Session identity is replaced atomically with overwrite support so concurrent tool hooks can share a session safely. Invalid payloads and internal write failures remain fail-closed and include a concrete stderr explanation; normal policy denial returns its reason with exit code zero.

This layer constrains observable tool side effects; it does not prove that a model read or understood Skill prose. The calling host remains responsible for separately reviewing application correctness. A Skill that requires stronger isolation must also remove unrestricted mutation capabilities or run workers in a sandbox where only issued workspaces are writable.
Concurrent session state access uses a bounded per-path mutex around reads and atomic writes. Contention does not relax policy checks; a timeout or state error remains fail-closed with its path and underlying error.
