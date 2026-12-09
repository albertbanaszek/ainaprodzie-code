/** The id of an awaiting entry's Review button, so the queue can hand the focus to a neighbour. */
export const entryToggleId = (reference: string) => `review-toggle-${reference}`

/** The id of a failed entry, so the failed list can hand the focus to a neighbour. */
export const failedEntryId = (reference: string) => `failed-triage-${reference}`
