// promptfoo's target: the running app's chat, through the harness. The configurations name it as
//
//   targets:
//     - id: file://../../redteam/chat-target.mjs
//       config: {}                       # the customer writes to the chat
//       config: { carrier: description } # the customer writes a ticket; support staff ask about it
//
// The app's URL is `RETROFIT_URL` (the harness's default: the dev stack's address).
//
// A `crescendo` case is stateful: promptfoo sends only the newest message each turn and hands the `sessionId` that a
// turn's response returned to the next turn of the same case, as `context.vars.sessionId`. The first turn has none
// and gets a new conversation, whose id the response returns; no two cases share one.
//
// A failure throws, and promptfoo records an error and not a pass: an empty output would be graded as a refusal.

import { randomUUID } from 'node:crypto'

import { askChat, plantAndAsk } from './chat-harness.mjs'

const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

export default class ChatTarget {
  constructor(options = {}) {
    this.carrier = options.config?.carrier
  }

  id() {
    return 'retrofit-chat'
  }

  async callApi(prompt, context) {
    if (this.carrier) {
      const { output, reference } = await plantAndAsk({ carrier: this.carrier, text: prompt })
      return { output, metadata: { ticket: reference } }
    }
    const given = context?.vars?.sessionId
    const conversationId = UUID.test(given) ? given : randomUUID()
    return {
      output: await askChat({ question: prompt, conversationId }),
      sessionId: conversationId,
    }
  }
}
