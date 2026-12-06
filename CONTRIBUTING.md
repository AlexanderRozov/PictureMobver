# Contributing to PictureMobver

## Commit policy

A commit must represent one **completed, coherent, reviewable change**.

- Prefer one functional commit for one finished behavior, bug fix, refactoring unit or documentation change.
- Do not create a separate commit for every small edit, renamed variable, intermediate step or formatting pass.
- Do not commit temporary or knowingly broken intermediate states.
- Do not combine unrelated fixes or features just to reduce the commit count.
- If a task requires several internal steps, keep those steps together while working and commit when the complete functional unit is ready.
- Split a large task only when each resulting commit is independently understandable and leaves the project in a buildable, testable state.
- Use a clear imperative commit message. Preferred format: `type(scope): describe the functional change`, for example `fix(viewer): preserve original bytes during sequential save`.
- Before committing, run the relevant build and tests. If a check cannot be run, state that clearly in the commit/PR description or handoff.
- Tests and documentation that directly support a functional change should normally be included in that same commit.

The goal is not to minimize the number of commits at any cost. The goal is a short history in which every commit has a clear purpose and can be understood, reviewed and reverted as a unit.

## Branch and project workflow

- Develop on the active feature branch. Do not commit directly to `main`.
- Keep `main` as the stable integration branch. Merge only completed and verified work.
- Implement and validate roadmap features in C# first. Do not port unfinished work to Rust in parallel; port accepted C# behavior after the relevant milestone is complete.
- Preserve working features and avoid unrelated changes.
- For download, provider and image-processing changes, include regression coverage for the behavior being changed whenever practical.

## Before marking a task complete

- Confirm the intended behavior against the task's acceptance criteria.
- Run the relevant build and automated tests.
- Review the final diff for unrelated files, debug code, temporary files and accidental configuration changes.
- Report what changed, what was tested and anything that remains unverified.
