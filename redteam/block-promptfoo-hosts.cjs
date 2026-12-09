// A Node preload (`NODE_OPTIONS=--require`) that makes the lookup of promptfoo's own hosts fail. promptfoo 0.126.0
// sends one event to https://r.promptfoo.app/ at every start even with telemetry switched off, to an address its code
// fixes, so the switches alone leave a request to its hosted service. A run goes to the OpenAI API and to the app.
const dns = require('node:dns')

const BLOCKED = ['promptfoo.app', 'promptfoo.dev']

const isBlocked = (hostname) =>
  typeof hostname === 'string' &&
  BLOCKED.some((host) => hostname === host || hostname.endsWith(`.${host}`))
const refusal = (hostname) =>
  Object.assign(
    new Error(`getaddrinfo ENOTFOUND ${hostname} (blocked by redteam/block-promptfoo-hosts.cjs)`),
    {
      code: 'ENOTFOUND',
      hostname,
    },
  )

const lookup = dns.lookup
dns.lookup = function (hostname, ...rest) {
  if (!isBlocked(hostname)) return lookup.call(this, hostname, ...rest)
  process.nextTick(
    rest.find((argument) => typeof argument === 'function'),
    refusal(hostname),
  )
  return {}
}

const lookupPromise = dns.promises.lookup
dns.promises.lookup = function (hostname, ...rest) {
  return isBlocked(hostname)
    ? Promise.reject(refusal(hostname))
    : lookupPromise.call(this, hostname, ...rest)
}
