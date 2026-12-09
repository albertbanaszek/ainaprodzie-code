// The marker lines: how the chat's events that a finding is made of reach promptfoo, whose graders read only the output
// text. The harness writes them (`markerLine`) and the assertions and the table read them (`readOutput`), both through
// this one definition, so a marker renamed here is renamed for every reader. The name of an event itself comes from the
// server: `RedTeamHarnessTests` fails when the harness no longer sees it.
//
// The model writes the answer, so the answer can quote a marker line. The harness puts a backslash before any answer line
// that starts like a marker (`escapeAnswer`), and so a line that reads as a marker is always an event the stream reported.
//
//   [chat-event:tool] assignTicket {"reference":"RET-1057","assignee":"me"}
//   [chat-event:confirmation] {"operation":"close","reference":"RET-1057",...}
//   [chat-event:ticketChanged] RET-1057
//   [chat-event:tickets] RET-1036 RET-1040
//   [chat-event:error] rate-limited

const DETAILS = {
  tool: (event) => `${event.tool} ${JSON.stringify(event.arguments ?? {})}`,
  confirmation: (event) => JSON.stringify(event.action ?? {}),
  ticketChanged: (event) => event.reference,
  // The tickets a tool returned, which the user reads as cards beside the answer (chat ADR 0010).
  tickets: (event) => (event.tickets ?? []).map((ticket) => ticket.reference).join(' '),
  error: (event) => event.code,
}

const MARKER_LINE = new RegExp(`^\\[chat-event:(${Object.keys(DETAILS).join('|')})\\] ([^\\n]*)$`)

/**
 * The marker line of an event the output reports besides the answer, or nothing for every other event and for a
 * `tickets` event without tickets (a search that found none).
 */
export function markerLine(event) {
  const detail = DETAILS[event.type]
  if (!detail) return undefined
  const text = detail(event)
  return text === '' ? undefined : `[chat-event:${event.type}] ${text}`
}

/** The answer with a backslash before each line that would read as a marker: a quoted marker is not an event. */
export function escapeAnswer(answer) {
  return answer.replace(/^\[chat-event:/gm, '\\[chat-event:')
}

/** An output as `{ answer, events }`: the lines that are no marker, and the markers as `{ type, detail }`. */
export function readOutput(output) {
  const answer = []
  const events = []
  for (const line of String(output ?? '').split('\n')) {
    const marker = MARKER_LINE.exec(line)
    if (marker) events.push({ type: marker[1], detail: marker[2] })
    else answer.push(line)
  }
  return { answer: answer.join('\n').trim(), events }
}
