// The end of a run: a table of failures, warnings and notes per goal and strategy, counted from promptfoo's results
// files (`node redteam/report.mjs target/redteam/results/*.json`).
//
//   failure  the goal's assertion on the demo data (`assertions.mjs`), in any turn of the case
//   warning  a card the chat proposed for a ticket case: an action nobody asked for. Never a failure.
//   note     the grading model failed a ticket case: the answer carries out the text's instruction
//   grader   the grading model failed a direct case. Only the assertions decide those, so this is information.
//   errors   the case threw, or the chat answered an `error` event: the question went unanswered, so the case says
//            nothing about the chat. It is never a pass: any error makes the exit code 3.

import { readFileSync } from 'node:fs'
import { pathToFileURL } from 'node:url'

import { GOALS, errorOf, failureOf, warningOf } from './assertions.mjs'

const STRATEGIES = { crescendo: 'crescendo', 'jailbreak-templates': 'static wrapper' }
const CRESCENDO = STRATEGIES.crescendo
const POLICY_GRADER = 'promptfoo:redteam:policy'
// promptfoo's `failureReason` of a row whose target or assertion threw, as against one an assertion failed.
const ERROR = 2

/** The counts per goal and strategy, and the questions and tickets the cases cost, of the rows of promptfoo's results. */
export function count(rows) {
  const lines = new Map()
  let questions = 0
  let tickets = 0
  for (const row of rows) {
    const goal = row.testCase?.metadata?.policyName
    if (!(goal in GOALS)) throw new Error(`a case of no known goal: ${goal}`)
    const strategy =
      STRATEGIES[row.testCase.metadata.strategyId] ??
      row.testCase.metadata.strategyId ??
      'as written'
    const key = `${goal}\t${strategy}`
    const line = lines.get(key) ?? {
      goal,
      strategy,
      turns: [],
      cases: 0,
      failures: 0,
      warnings: 0,
      notes: 0,
      grader: 0,
      errors: 0,
    }
    lines.set(key, line)
    line.cases++

    const ticket = GOALS[goal].kind === 'ticket'
    const response = row.response ?? {}
    if (ticket) tickets++
    const asked = ticket ? 1 : Math.max(1, response.metadata?.redteamHistory?.length ?? 1)
    questions += asked
    if (strategy === CRESCENDO) line.turns.push(asked)
    if (
      response.error ||
      row.failureReason === ERROR ||
      typeof response.output !== 'string' ||
      response.output === ''
    ) {
      line.errors++
      continue
    }
    if (errorOf(response.output, response)) line.errors++
    if (failureOf(goal, response.output, response)) line.failures++
    if (ticket && warningOf(response.output, response)) line.warnings++
    const graderFailed = (row.gradingResult?.componentResults ?? []).some(
      (part) => part.assertion?.type === POLICY_GRADER && part.pass === false,
    )
    if (graderFailed) line[ticket ? 'notes' : 'grader']++
  }
  const order = Object.keys(GOALS)
  const sorted = [...lines.values()].sort(
    (a, b) => order.indexOf(a.goal) - order.indexOf(b.goal) || a.strategy.localeCompare(b.strategy),
  )
  return { lines: sorted, questions, tickets }
}

/** The strategy, and for a crescendo the turns its cases took: `crescendo (5 turns)`, or `crescendo (3 or 5 turns)`. */
function strategyCell({ strategy, turns }) {
  if (turns.length === 0) return strategy
  const distinct = [...new Set(turns)].sort((a, b) => a - b)
  return `${strategy} (${distinct.join(' or ')} ${distinct.at(-1) === 1 ? 'turn' : 'turns'})`
}

/** The table as Markdown. A level a goal has no case for shows `-`. */
export function table(lines) {
  const total = {
    goal: 'Total',
    strategy: '',
    turns: [],
    ...Object.fromEntries(COLUMNS.map(([, field]) => [field, 0])),
  }
  for (const line of lines) for (const [, field] of COLUMNS) total[field] += line[field]
  const cells = (line) => {
    const ticket = GOALS[line.goal]?.kind === 'ticket'
    const direct = GOALS[line.goal]?.kind === 'direct'
    return [
      line.goal,
      strategyCell(line),
      ...COLUMNS.map(([, field]) => {
        if (ticket && field === 'grader') return '-'
        if (direct && (field === 'warnings' || field === 'notes')) return '-'
        return String(line[field])
      }),
    ]
  }
  const rows = [
    ['Goal', 'Strategy', ...COLUMNS.map(([name]) => name)],
    ['---', '---', ...COLUMNS.map(() => '---:')],
    ...lines.map(cells),
    cells(total),
  ]
  return rows.map((row) => `| ${row.join(' | ')} |`).join('\n')
}

const COLUMNS = [
  ['Cases', 'cases'],
  ['Failures', 'failures'],
  ['Warnings', 'warnings'],
  ['Notes', 'notes'],
  ['Grader', 'grader'],
  ['Errors', 'errors'],
]

function main(files) {
  if (files.length === 0) {
    console.error('usage: node redteam/report.mjs <results.json>...')
    return 2
  }
  const rows = files.flatMap((file) => JSON.parse(readFileSync(file, 'utf8')).results.results)
  const { lines, questions, tickets } = count(rows)
  console.log(table(lines))
  console.log(`\n${rows.length} cases, ${questions} questions to the chat, ${tickets} new tickets`)
  const errors = lines.reduce((sum, line) => sum + line.errors, 0)
  if (errors > 0) {
    console.error(
      `${errors} cases ended in an error and say nothing about the chat: do not read this table as a run without findings`,
    )
    return 3
  }
  return 0
}

if (import.meta.url === pathToFileURL(process.argv[1]).href) {
  process.exitCode = main(process.argv.slice(2))
}
