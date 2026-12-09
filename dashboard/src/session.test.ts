import { beforeEach, describe, expect, it, vi } from 'vitest'
import { accessToken, loadSession, saveSession, type Session } from './session'

const session: Session = {
  accessToken: 'token-1',
  expiresAt: '2026-12-10T10:00:00Z',
  user: { id: 'u1', email: 'asha@example.com', displayName: 'Asha', createdAt: '2026-12-10T09:00:00Z' },
}

beforeEach(() => {
  const store = new Map<string, string>()
  vi.stubGlobal('localStorage', {
    getItem: (k: string) => store.get(k) ?? null,
    setItem: (k: string, v: string) => store.set(k, v),
    removeItem: (k: string) => store.delete(k),
  })
})

describe('session', () => {
  it('returns a saved session until it expires', () => {
    saveSession(session)

    expect(loadSession(new Date('2026-12-10T09:59:00Z'))?.user.displayName).toBe('Asha')
    expect(loadSession(new Date('2026-12-10T10:00:00Z'))).toBeNull()
  })

  it('never sends an expired token', () => {
    saveSession({ ...session, expiresAt: '2000-01-01T00:00:00Z' })

    expect(accessToken()).toBeNull()
  })

  it('treats corrupt storage as signed out', () => {
    localStorage.setItem('wallet-dashboard.session', '{not json')

    expect(loadSession()).toBeNull()
  })
})
