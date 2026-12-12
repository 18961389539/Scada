export function siteSuffix(): string {
  try {
    const host = window.location.host || 'local'
    return host.replace(/[^a-zA-Z0-9.-]/g, '_')
  } catch {
    return 'local'
  }
}