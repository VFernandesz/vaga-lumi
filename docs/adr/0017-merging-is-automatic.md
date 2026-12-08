# 17. Merging is automatic

Date: 2026-12-08

## Status

Accepted. A change to how this repository is worked on, not to what it contains.

## Context

Every pull request so far has waited for the owner to click Merge. With CI green, the branch
protected and the review count at zero, that click carried no decision — it was a pause in a
pipeline where each task depends on the previous one landing, so work stopped until somebody was at
a keyboard.

Two mechanisms could remove it, and only one of them is honest about what it is.

The first is widening what the agent working in this repository is allowed to run locally. That was
tried and refused by design: the permission list already allows `gh pr merge`, and the layer above
it treats "merge without a human" as a loss of oversight whatever the list says. The refusal is
correct — an agent arguing for its own authority to merge is not a neutral party — and routing
around it locally would mean the repository's rules lived in one machine's configuration, invisible
to anybody reading the repository.

The second is GitHub's own auto-merge: the merge is performed by GitHub, when the conditions on the
branch are met, and the instruction to do so is a workflow in the repository where it can be read,
reviewed and reverted.

## Decision

`.github/workflows/auto-merge.yml` queues the owner's own pull requests for auto-merge. GitHub then
merges each one the moment `main`'s protection is satisfied: six required status checks, every review
thread resolved, a rebase onto a linear history.

Four properties make this worth having rather than merely convenient.

**The gates are unchanged.** Nothing is relaxed to make this work. `GITHUB_TOKEN` is subject to
branch protection like any other actor, so a pull request with a failing check or an unresolved
CodeQL thread does not merge — it waits, visibly. The workflow cannot merge anything a person
clicking the button could not.

**The job never touches the code it merges.** There is no checkout and no build step. It calls the
API and exits, so a pull request's own contents cannot reach the one token in the repository that
can write to `main`. This is the property that lets a job hold `contents: write` and still be two
commands long, and it is why the permissions are declared empty at the top of the file and granted
only on that job.

**It runs for the owner only.** `github.event.pull_request.user.login == github.repository_owner`.
A fork's pull request gets a read-only token and no secrets, so it could not queue itself even
without the condition, but a public repository should state the rule rather than rely on a platform
default staying the way it is.

**Enabling it needed a human.** The repository setting that allows auto-merge was turned on by the
owner, in the GitHub UI, after reading what it does. The workflow is a consequence of that decision,
not a way of making it.

## Consequences

- A pull request now lands minutes after it is opened, unattended. The review that matters moves
  from before the merge to after it: the owner reads diffs on `main` when they choose to, and a
  mistake is a revert rather than a block. That is the trade, stated plainly — for a single-owner
  repository where the alternative was the owner rubber-stamping their own work, it is the right
  one, and it would not be for a repository with more than one author.
- Branch protection is now the only thing standing between a change and `main`. It was always
  meant to be, which is why the checks are what they are; but a weakened check is now a weakened
  gate with nobody downstream of it. Changing `.github/workflows/` deserves the same care as
  changing `main`'s protection.
- `required_conversation_resolution` stays on, so a CodeQL quality note still holds a merge. The
  pull request stalls until the thread is dealt with on merit, which is the behaviour wanted — a
  stalled merge is visible, and resolving a thread to unblock one is a decision somebody has to
  make.
- `allow_update_branch` is off and required checks are strict, so a pull request whose base moved
  while it was open goes out of date and auto-merge waits. The pipeline here is serial, so `main`
  rarely moves under an open branch; when it does, the branch is rebased and pushed, which restarts
  the checks and the queue.
- The workflow takes effect on its own pull request. A `pull_request` event runs the definition
  found on the head branch, so the first thing this file does is queue the branch that introduces
  it. That is stated here rather than discovered: it means nobody clicks Merge even once, and the
  human decision sits where it belongs — in turning the repository setting on, which the owner did
  first, having read what it does.
- The job is not a required check, so a bug in it fails red and merges nothing. The failure mode of
  this file is a pull request that waits, never one that lands when it should not.

## Alternatives considered

**Widening the agent's local permissions.** Refused by the harness, and rightly: it puts the rule
in a machine's configuration instead of the repository, where nobody reviewing this project could
see it. Session-wide permission bypass was considered and rejected outright — the scope is every
action on a machine holding real credentials, to solve one click.

**A workflow that merges directly on check completion.** Equivalent in effect and worse in detail:
it reimplements, in shell, the question "are all the conditions met" that GitHub already answers,
and the first time the two disagree the shell wins. Auto-merge delegates that question to the
platform that owns the answer.

**Batching the merges by hand.** Cheap and it keeps a human in the loop, at the cost of the owner
being the queue. It also forces stacked branches for dependent work, which turns one review into a
chain where a change to the first rebases the rest.

**Dropping branch protection and pushing to `main`.** Fewer moving parts and no record: no CI gate
before the code is on the default branch, nothing to revert cleanly, no pull request to read later.
The protection is what makes automatic merging safe enough to want.
