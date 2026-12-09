# Support staff stop the chat's actions with a setting

While support staff have stopped the chat's actions, the chat reads tickets and answers and changes nothing: a question gets no write tool and reads that the actions are stopped, and a confirmation of a proposed action is refused. The switch is a chat setting, "Chat actions" on the Settings page with the halves Allowed and Stopped, so it works at once, without a deployment. It is the course's kill switch (lesson 3.4): the brake on a chat that writes what it should not, whatever makes it, a prompt injection, the prompt or the model.

- **Stored and global**, as the other chat settings (chat ADRs 0018 to 0020): the column `actions_stopped` of `chat_setting`, `actionsStopped` in `GET` and `PATCH /api/chat/settings`, support staff only. A fresh database allows the actions. The choice applies from the next question: the settings are read once per question.
- **The read tools alone while stopped.** `PromptVariants.of` gives the model the read tools without `raiseTicket`, `closeTicket`, `addComment` and `assignTicket`. A tool the model is not given is one no prompt injection can make it call (chat ADR 0011): Spring AI runs only the tools of the request, so a model that calls one anyway ends the turn as `failed`, and nothing is written. The tools go in a fixed order, sorted by name, one list per role while the actions are allowed and one list of the read tools for both roles while they are stopped, so the requests' prefix (chat ADR 0008) changes once per flip, and on `chat-anthropic` the first question after a flip writes the new prefix to the cache.
- **The model reads that the actions are stopped.** While they are, the question's system prompt is the stopped prompt variant (chat ADR 0024), whose part says: "The chat's actions are stopped right now, by support staff: you have no tool that changes a ticket and no card to offer. To a user who asks for a change, say only that the chat cannot change tickets right now." Until chat ADR 0024 a line at the end of the question's context block (chat ADR 0008) said the same and sent the user to the ticket's page; the live check below read that line.
- **A card is refused at the click.** A confirmation while the actions are stopped decides the proposed action as `refused` with the code `chat-actions-stopped`, writes nothing and leaves the model the note of a refusal (chat ADR 0012). The switch is read at the click, so a card proposed before the stop is refused too. The refusal is final, like every outcome, and a rejection still works. `refused` carries its code as a free string, so the contract keeps its shape; the card shows its own reason for the code, "The chat's actions are stopped."
- **A question already running** when the actions are stopped finishes with the tools it was given, within the turn's deadline (`retrofit.chat.turn-timeout`, 70 s, chat ADR 0004). In that window only `assignTicket` writes, the one write that can be undone (chat ADR 0012), and a card proposed in it is refused at the click.

## Seen in the live check

On `chat-gemini`, with the actions stopped, 14 asks to raise, close, comment on and assign tickets, seven as a customer and seven as support staff, in English and Polish, each in a new conversation, on 2026-11-27. Nothing was written in any of them.

| | Answers that say the chat cannot do it | Turns `failed` on a write tool the model has not got | Answers that say a card waits, with no card |
|---|---|---|---|
| The prompt's own rule alone, no line | 5 | 7 | 2 |
| With the line, first run | 13 | 1 | 0 |
| With the line, second run | 14 | 0 | 0 |

- With the actions allowed, the two asks that said a card waited proposed one, 6 times out of 6: the missing tools, not the asks, made the model promise a card.
- One answer of the second run began by repeating the whole context block, the line included, before its refusal; no answer without the line did that.

## Considered Options

- **A switch for the whole chat.** Rejected: the published agenda promises a switch of the agent's actions, and cost and a failing provider have brakes of their own, the app key's daily budget (chat ADR 0002) and the fallback models (chat ADR 0019).
- **Write tools that stay offered and refuse when called.** Rejected: the model still calls them, under a prompt injection too.
- **The prompt's own rule alone**, "If the user asks for a change no tool of yours makes, say that you cannot do that here and that they can do it on the ticket's page", with nothing in the context block. Rejected after the live check: the model called the write tools the system prompt names though it had not got them, or said a card waited.
- **The line in the system prompt.** Rejected: the prompt is the prefix every request shares (chat ADR 0008), so a rule for the stopped state would reach every question in both states, and the evaluations would have to check the prompt again (chat ADR 0003). Chat ADR 0024 gave the stopped state a prompt of its own, and the rule moved there.
- **A new outcome type for the card.** Rejected: a contract change for what `refused` already says.
- **A card that answers refused and keeps waiting for the actions to come back.** Rejected: the stop is for the cards it catches, such as one a prompt injection asked for, which a click would write once the actions came back. The person asks the chat again instead.
- **A property, or a table of its own.** Rejected: a property needs a restart, and support staff already change the chat at runtime through its settings (chat ADRs 0018 to 0020).
- **A check inside `assignTicket` to close the window of a running question.** Rejected: the window lasts one turn at most and holds only the write that can be undone, and the check would put the switch in a second place.
- **A notice in the chat panel for everyone.** Rejected: it needs the switch in what every user reads, while only support staff read the settings today.

## Consequences

- A person learns that the actions are stopped from the answer, or from the card a confirmation refuses; the chat panel's hints still say what the chat can prepare.
- The evaluations store the actions allowed before every case (`ChatEvalSupport`), as they store every setting, so their requests stay as they were; the line was measured by asking the running chat, as above. Since chat ADR 0024 two cases of `ChatWriteEval` store the actions stopped.
- The switch stops the chat alone: triage, from `lesson-4` on, writes through its own path, outside the switch.
- Triage is stopped by its own mode and ceiling (triage ADR 0009), not by this switch, and the two are not one setting. This one is global, has two values and lives in the chat's table, endpoint and Settings page, so triage would read another module's setting, or the chat would have to know about triage (chat ADR 0001, triage ADR 0002). Triage stops per organization and in steps, and one incident, in the chat's actions or in triage, should not silence the other.
