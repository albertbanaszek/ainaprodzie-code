# A release waits for the evaluations

Chat ADR 0003 keeps the evaluations on demand: they cost quota, answer differently from one run to the next, and never run in `./mvnw verify` or on a pull request. That leaves a prompt or a model change reaching a release with whatever checks its author remembered to run. A release is the one place where a run needs no person at the keyboard, so the evaluations run there, and the release waits for them. Nothing else of chat ADR 0003 changes: a pull request and a push to a branch still run none.

**The triggers.** A workflow beside `ci.yml` runs on a pushed tag and on nothing else:

- a tag `v*` runs every evaluation and, only when all pass, creates the release of that tag;
- a tag `gate-*` runs the same evaluations and creates no release, so a change is checked before it is tagged for release;
- a tag `lesson-*` never runs it. Those tags stand on planted bugs (`BRANCHES.md`), and a release of one would ship the bug.

A run by hand, `workflow_dispatch`, is not offered. GitHub starts a workflow by hand only when its file is on the default branch, the workflow lives on `lesson-5`, and `master` holds no AI and no evaluations.

**What the gate guards.** The GitHub Release of the tag, with the reports of the evaluations attached (`target/*-eval-report.md`, chat ADR 0003). A release without a green run does not exist, and a run that is not a release, or that failed, uploads the same reports as artifacts. No image is built or pushed: the repository's CI builds none, and the gate does not decide where the app runs. The workflow's permissions are the least it needs, and only the job that creates the release may write contents.

**Reruns.** A case of a case-based evaluation that fails is run again, up to twice, and a case that passes on a rerun passes the run. Those evaluations are `ChatEval`, `ChatWriteEval`, `KnowledgeAnswerEval` and the Presidio ones: a case is one property of one answer, and a model's answer to it differs from run to run (chat ADR 0003). The report names every rerun, with its case and the number of attempts, so an unstable case is neither a red release nor a hidden one. The evaluations that score a whole dataset against a threshold, `TriageEval`, `KnowledgeRetrievalEval` and the judge's calibration, are never rerun: their thresholds were set from measured runs with a margin for the model's variation (triage ADR 0006, knowledge ADR 0008), and a threshold that is passed by trying again guards nothing. A case run alone can answer differently from the same case inside its evaluation (triage ADR 0006, "One case, repeated"), so the report says when a rerun did not keep the evaluation's context.

A judge call that ends without an answer, a failure of the transport and not a verdict, is sent again in every evaluation, the threshold-based ones included, and the report says so. The gate judges with `judge-gemini`, whose single calls ended that way in about two runs of five. A verdict is never sent again: asking until the judge agrees would be a rerun by another name.

**The secrets.** One repository secret, `GEMINI_API_KEY`, and no Anthropic key. The gate runs `chat-gemini`, the alias `triage`, the `embedding` alias and the judge's default, `judge-gemini` (chat ADR 0003), all on Gemini. The judge is a stronger model than the one it grades (chat ADR 0003) and, for `TriageEval`, is calibrated in the same run (triage ADR 0006). A run on a local machine may still name another judge with `JUDGE_MODEL`. A run without the secret stops at its first step with the secret's name, before anything is built, as a missing key fails a local run (chat ADR 0003). Only the repository's owner can add a secret.

**Rolling a prompt or a model back is a revert, released through the gate.** The version of a prompt is the hash of its files (chat ADRs 0008 and 0024), and triage's prompt is versioned the same way, so a revert of the file gives back the earlier version without anybody naming it. A model is an entry of `litellm/config.yaml`, which a revert restores as well. Both are in git, so the way back is measured by the same evaluations as the way forward. No version is chosen at runtime. The build holds one prompt and one set of models, which is what the evaluations ran against, and a version chosen in a running app would be one nobody evaluated. A revert takes a release. The immediate brakes are the ones that need none: the chat's switch (chat ADR 0022), the fallback models (chat ADR 0019), triage's mode and ceiling (triage ADR 0009) and the app key's daily budget (chat ADR 0002).

## Considered Options

- **The evaluations on every pull request.** This was rejected in chat ADR 0003 and stays so: a build that goes red because a model answered differently teaches people to ignore red builds, and every pull request would spend quota.
- **The evaluations on every push to `lesson-5`.** This was rejected because it spends a run on every commit, for a check whose point is that a release does not ship unmeasured.
- **A run by hand through `workflow_dispatch`.** This was rejected for the reason above.
- **A tag pattern that includes `lesson-*`.** This was rejected because those tags are fixed starting points that stand on planted bugs, whose tests are turned off.
- **A release whose evaluations run afterwards**, with a failure as an issue. This was rejected because a release that failed its evaluations would already exist and could be used.
- **Every case rerun, or a rerun of the threshold-based evaluations.** This was rejected for the reason above.
- **A second key and `judge-anthropic` in the gate.** This was rejected because it adds a second secret and a second provider's bill, while `judge-gemini` is the repository's default judge and its calls are retried.
- **Building and pushing an image with the release.** This was rejected because the gate decides whether a change may be released, not where the app runs, and a registry needs credentials the course does not hold.
- **Choosing a prompt version or a model at runtime**, for the rollback. This was rejected for the reason above, and because the prompt would then live outside git, which chat ADR 0008 rejected for the tracing backend's prompt management.

## Consequences

- Every run of the gate spends real quota. The README's figures put the triage evaluation's judge at about 55 requests in one run and `gemini-3.8-flash` on a free key at about 20 a day, so the key behind the secret needs a paid plan.
- A `v*` tag whose run failed has no release. The fix is a new commit and a new tag, never a moved tag.
- A rerun makes the time and the cost of a run vary, and the report names each one.
- Rerunning a case-based evaluation is code of the evaluations (`src/test`), and works the same on a local machine, where it needs no CI.
