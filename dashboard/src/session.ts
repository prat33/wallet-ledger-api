export interface User {
  id: string
  email: string
  displayName: string
  createdAt: string
}

export interface Session {
  accessToken: string
  expiresAt: string
  user: User
}

const KEY = 'wallet-dashboard.session'

/**
 * The access token lives in localStorage so a refresh doesn't sign you out. It is short-lived
 * (one hour, no refresh token), and an expired one is dropped instead of being sent.
 */
export function loadSession(now = new Date()): Session | null {
  try {
    const session = JSON.parse(localStorage.getItem(KEY) ?? 'null') as Session | null
    if (!session?.accessToken || new Date(session.expiresAt) <= now) return null
    return session
  } catch {
    return null
  }
}

export function saveSession(session: Session) {
  localStorage.setItem(KEY, JSON.stringify(session))
}

export function clearSession() {
  localStorage.removeItem(KEY)
}

export function accessToken(): string | null {
  return loadSession()?.accessToken ?? null
}
