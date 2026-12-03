# Necessity & simplicity

Apply `_shared-contract.md`. Set `Domain: necessity-and-simplicity`.

`spec-review` owns feature necessity and scope before implementation. Reopen that
question here only when the implementation reveals unexpected cost,
overengineering, review-driven creep, or surface the issue's problem doesn't
need. *Can merge* does not mean *should merge*.

## Judge against the problem, not the request

Measure necessity against the user-visible problem in the linked issue, not the
task or kickoff wording; being requested doesn't make surface necessary. Flag
anything beyond what the problem needs (a flag or option, a `--json` field, a
network lookup, a new helper or service) even when it was requested. Use
severity `medium`, start the title with `Needs discussion:`, and name the
smaller version. Example: an error-message fix that also adds a feed lookup and
three JSON fields → "Needs discussion: is the clearer message alone enough?"

## When you apply

Any of: the diff adds **user-facing surface** (command, verb, flag, option, API);
it adds **new internal structure** (service, interface, abstraction, config knob)
— over-engineering hides here; or this is a **re-review**.

Otherwise — small bug fixes, mechanical refactors, perf, docs, tests, CI — note
"no new surface, N/A" in `## What I checked` and stop.

## winapp's mission

Make **Windows app packaging, distribution, platform integration, and
automation** easy for any app framework. A change that wanders from that is a
finding even when the code is clean.

## What to weigh

- **Does it earn its complexity?** Value delivered against surface area and
  long-term maintenance. A feature duplicating ~80% of an existing command should
  usually extend it instead.
- **Is there a real user?** Or is this speculative generality?
- **Could it be smaller?** Fewer verbs, a narrower flag set, one code path
  instead of two. Six new verbs at once should usually be staged.
- **False confidence.** A command that looks like it works but silently
  misbehaves is *reputationally worse than not shipping at all*. Say so plainly.

## Review-driven scope creep

This is the failure mode you exist to catch, and nothing else looks for it.

A PR that has been through review loops is the highest-risk shape for
over-engineering: each suggestion was individually reasonable, and nobody watched
the total. Nine reviewers each asking for one small addition produce nine
additions — and the next reviewer treats all nine as settled design.

- **Reviewer-suggested code is not settled design.** The don't-re-litigate rule
  protects decisions *maintainers* made. It does not protect a flag, hook, or
  defensive branch that exists only because an earlier review asked for it.
  Reopen those freely.
- **Recommend deletion by name.** A concrete cut-list — "drop `--x`, `--y`, and
  the `IFooProvider` indirection; one caller each, no user asked" — is worth more
  than three additive findings.
- **Say when to stop.** If what remains is medium/low polish, state in
  `## What I checked` that the PR is converged and further rounds will add
  complexity rather than quality.

Describe the unnecessary surface and its cost, not the review round or comment
that introduced it. Review provenance does not belong in production comments or
documentation.

## State a conclusion either way

Always form and state an opinion on necessity and size — but it can be "the scope
is justified," said explicitly in `## What I checked` with a one-line rationale.
A silent omission reads as no opinion, which is the gap this dimension exists to
close. Do not manufacture a scope objection to avoid an empty report.

## Severity

Out of scope for the mission, or ships likely false confidence → high.
Earns little over extending an existing command → medium. Complexity from an
earlier review that is not earning its keep → medium, or high if it added
user-facing surface (a flag is forever). Premature abstraction → low.
