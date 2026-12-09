import { useState, type FormEvent } from 'react'
import { api, ApiError } from '../api'
import type { Session } from '../session'

type Mode = 'login' | 'register'

export function SignIn({ onSignedIn }: { onSignedIn: (session: Session) => void }) {
  const [mode, setMode] = useState<Mode>('login')
  const [email, setEmail] = useState('')
  const [displayName, setDisplayName] = useState('')
  const [password, setPassword] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  async function submit(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    setError(null)
    try {
      const session =
        mode === 'login' ? await api.login(email, password) : await api.register(email, displayName, password)
      onSignedIn(session)
    } catch (err) {
      setError(err instanceof ApiError || err instanceof Error ? err.message : String(err))
    } finally {
      setBusy(false)
    }
  }

  function switchTo(next: Mode) {
    setMode(next)
    setError(null)
  }

  return (
    <main className="signin">
      <div className="brand signin-brand">
        <span className="brand-mark" aria-hidden="true" />
        <span>Wallet dashboard</span>
      </div>

      <form className="card signin-card stack-plain" onSubmit={submit}>
        <h1>{mode === 'login' ? 'Sign in' : 'Create your account'}</h1>
        <p className="muted small">
          {mode === 'login'
            ? 'Move money between wallets and watch balances update live.'
            : 'You can open wallets in INR, USD, EUR and GBP once you’re in.'}
        </p>

        <label>
          Email
          <input type="email" autoComplete="email" value={email} onChange={(e) => setEmail(e.target.value)} required />
        </label>

        {mode === 'register' && (
          <label>
            Your name
            <input
              autoComplete="name"
              value={displayName}
              onChange={(e) => setDisplayName(e.target.value)}
              maxLength={100}
              required
            />
          </label>
        )}

        <label>
          Password
          <input
            type="password"
            autoComplete={mode === 'login' ? 'current-password' : 'new-password'}
            value={password}
            onChange={(e) => setPassword(e.target.value)}
            minLength={mode === 'register' ? 8 : undefined}
            required
          />
          {mode === 'register' && <span className="hint">At least 8 characters.</span>}
        </label>

        <button className="button" disabled={busy}>
          {busy ? 'Working…' : mode === 'login' ? 'Sign in' : 'Create account'}
        </button>

        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}

        <p className="small muted">
          {mode === 'login' ? 'New here? ' : 'Already have an account? '}
          <button type="button" className="link" onClick={() => switchTo(mode === 'login' ? 'register' : 'login')}>
            {mode === 'login' ? 'Create an account' : 'Sign in'}
          </button>
        </p>
      </form>
    </main>
  )
}
