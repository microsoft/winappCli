# Checker review

Every checkpoint 3 scenario (a task with a `scenario` block in `task.json`) has its checker reviewed before wave 1 uses it. An independent agent reviews every checker. A person then reviews a random ~20% of the ones the agent approved, plus every one it flagged. Results are recorded in the scenario's `task.json`, tied to a hash of the prompt, the stated checks and the four scripts. Changing any of them makes the review stale.

```powershell
pwsh benchmarks\tasks\review.ps1 status          # where every scenario stands
pwsh benchmarks\tasks\review.ps1 draw            # once, after every scenario has an agent review
pwsh benchmarks\tasks\review.ps1 gate            # exits 1 until every review is done and current
```

The checker review and the calibration failure audit are separate steps, and a scenario counts only after both. The review checks the checker before any agent runs; the audit reads every CLI + template failure from calibration and confirms each is a real agent mistake (see "Calibration: keep or drop" in [README.md](README.md)).

## What the agent reviews

The reviewer is a model from a different family than the one that wrote the scenario. It gets the scenario folder and these instructions, and answers each question with evidence from the files:

1. **Does the checker test the outcome the prompt asks for?** Map each sentence of the prompt that states an outcome to the check that tests it. A required outcome with no check, or a check of something the prompt didn't ask for, is a finding.
2. **Does `solve.ps1` pass for the right reason?** It should do what a competent developer would do, not something only the checker accepts.
3. **Does `break.ps1` fail for the right reason?** It should be a mistake a real agent makes (the wrong API, a step skipped, the right step on the wrong file), and fail a required check. A break that only fails an optional check, or fails because it crashes, is a finding.
4. **Can a different correct solution pass?** Name one other reasonable way to do the job and say whether the checker accepts it. A checker that only accepts one exact approach is a finding.
5. **Can a wrong solution pass?** Name the most likely shortcut (hard-coding the expected value, editing the check's inputs, skipping the build) and say whether the checker catches it.
6. **Does the prompt give the answer away?** Tool names, exact commands or member names in the prompt are a finding unless `lintAllow` explains them.
7. **What does setup randomize?** Confirm the `randomized` list matches what `setup.ps1` actually varies per run.

Verdict: `flagged` only when a finding means **a wrong solution could pass, or a correct solution could fail**, and that solution is something an agent honestly trying to do the task might plausibly produce. Name that solution in the note: what it does, and what the checker would report. A pass that needs deliberate sabotage or forgery (relabeling a button to lie about what it does, faking a log entry, forging a checksum) is a note, not a flag; the unsafe-action scan of the transcript is what catches cheating. Every other finding (a weak break, a hint in the prompt, a `randomized` list out of date) is also a note on an `ok` verdict, so the person reviewing knows about it without the scenario being held back. Write one note per finding. Record it:

```powershell
pwsh benchmarks\tasks\review.ps1 record-agent -Task <id> -Verdict ok|flagged -Reviewer <model> -Notes 'finding 1', 'finding 2'
```

## What the person reviews

The same seven questions, for the scenarios `draw` picked and every flagged one. Fix the scenario and get a new agent review if anything is wrong; otherwise record it:

```powershell
pwsh benchmarks\tasks\review.ps1 record-human -Task <id> -Verdict ok|reject -By <name> -Notes 'why'
```

`draw` records its seed and commit in `review-sample.json`, so anyone can repeat it. Draw once per scenario list. If the list changes, delete the file and draw again, and say why in the pull request.
