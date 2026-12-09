# A triage proposal is a validated structured output with named doubts

The model answers a JSON schema, not prose:

- a category and a priority from their enums;
- a team from an enum of team names built from the database for every analysis;
- a rationale in English of at most about 500 characters: the prompt asks for 500, and validation refuses one over 600, so a few words too many cost no repair call;
- the ids of the sources it draws on: an article's id or a resolved ticket's reference number, among the close matches, the two rules, which the prompt always holds, and the SLA addenda of the ticket's organization, which every request holds (triage ADR 0001);
- a list of doubts from a closed set: incomplete description, ambiguous category, several teams fit, suspected injection.

There is no numeric confidence.

The answer is untrusted input, so it is validated against business rules before anything is done with it. Validation refuses:

- a team that does not exist;
- a source id the model was not given;
- a blank or overlong rationale.

An answer that fails gets one repair call that lists what was wrong. An answer that fails again uses an attempt (triage ADR 0003).

The reason for named doubts instead of a confidence is that each can be checked. A model's self-reported confidence is poorly calibrated, and a threshold on it is a number tuned against one model that says nothing about why. "Several teams fit" tells the reviewer what to look at. A doubt can also be evaluated case by case: an injection attempt must raise suspected injection (triage ADR 0006). The doubts become review reasons (triage ADR 0005).

## Considered Options

- **A confidence score with a threshold.** This was rejected for the reasons above.
- **Free text parsed after the fact.** This was rejected because the schema lets the provider constrain the answer, and the enums leave the model no way to invent a category or a team.
- **Trusting a schema-valid answer.** This was rejected because the schema cannot know which sources the model was given, or a team renamed since the prompt was versioned.
- **Repairing until valid.** This was rejected because a broken prompt would loop and spend. One repair covers a slip, and anything more is a failure to look at.

## Consequences

- The schema, its enums and the instructions are part of the versioned prompt (chat ADR 0008). The enum of teams is not, because it is data read for each analysis. A new team therefore needs no prompt change, and the proposal stores the version that produced it.
- The rationale is in English whatever the ticket's language, like the corpus, so a judge (triage ADR 0006) reads one language.
