/** The last page of `total` items, counting from 0; an empty list has only the first. */
export function lastPageOf(total: number, size: number): number {
  return Math.max(0, Math.ceil(total / size) - 1)
}
