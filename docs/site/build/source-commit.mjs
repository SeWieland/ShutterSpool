export function requireSourceCommit(value) {
  if (typeof value !== 'string' || value.length !== 40 || /[^0-9a-f]/.test(value)) {
    throw new Error('Set SHUTTERSPOOL_DOCS_SOURCE_COMMIT to the full Git SHA of the checked-out source.')
  }
  return value
}
