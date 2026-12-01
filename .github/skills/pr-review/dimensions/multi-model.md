# Model family passes

A full review gets one independent pass per model family: Claude Opus (the
specialists), GPT, and Gemini. A finding one family confidently asserts may be a
hallucination; a real issue one family overlooks may be obvious to another. That
only works if each family forms its own view **before** it sees anyone else's.

Your **first output line** must be exactly:

```
Model family: <opus | gemini | gpt | other> (<model id from your prompt>)
```

Name the family you know yourself to be, and copy the model ID the orchestrator
gave you; you cannot see it otherwise. If your family differs from the one in
your prompt, say so. If you cannot tell your family, write
`Model family: unknown` and say why.

## Round 1 — independent pass (GPT and Gemini)

Working **only** from the diff and the real changed files, find critical/high
issues in every area: correctness and tests, security, CLI behavior, shipped
surfaces, and whether the change is bigger than the problem needs. Re-trace
input → sink paths yourself and read the surrounding code. You will not see any
other reviewer's output in this round.

Apply `_shared-contract.md`, with `Domain: <family>-pass`. Emit critical and high
only; the Opus specialists cover medium and low.

## Round 2 — cross round (all three families)

The orchestrator then sends you the findings other families raised. For each:
does the cited code exist? Is the cause-and-effect chain real? Is the severity
right, including the likelihood bar in `_shared-contract.md`? **Would the
recommendation introduce a new bug** — a "wrap it in try/catch" that swallows
errors, a new option that did not need to exist?

Reply with a `## Cross round` section, one line per finding: its title, then
`confirmed` / `disputed` / `severity wrong` / `recommendation harmful`, and one
line of reasoning. A `recommendation harmful` verdict must give the input that
breaks with the proposed fix; without one, it counts as `confirmed`. Add a new
finding in this round only if it is critical.

Disputing a bad finding is as valuable as adding a new one — you are the last
check before it reaches the author as a to-do item. The bar in the shared
contract applies to you too. Confirming three findings and adding none is a
complete result.
