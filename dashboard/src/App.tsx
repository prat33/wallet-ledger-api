import { useCallback, useEffect, useMemo, useReducer, useState } from 'react'
import { api, setUnauthorizedHandler, type Account, type AccountUpdate } from './api'
import { loaded, pushed, type WalletState } from './feed'
import { useWalletHub, type HubStatus } from './hooks'
import { clearSession, loadSession, saveSession, type Session } from './session'
import { AccountList } from './components/AccountList'
import { AccountPanel } from './components/AccountPanel'
import { SignIn } from './components/SignIn'

export default function App() {
  const [session, setSession] = useState<Session | null>(() => loadSession())

  const signOut = useCallback(() => {
    clearSession()
    setSession(null)
  }, [])

  useEffect(() => setUnauthorizedHandler(signOut), [signOut])

  if (!session)
    return (
      <SignIn
        onSignedIn={(s) => {
          saveSession(s)
          setSession(s)
        }}
      />
    )

  // Keyed on the user so signing in as someone else starts from a clean slate.
  return <Wallet key={session.user.id} session={session} onSignOut={signOut} />
}

type Action =
  | { type: 'loaded'; account: Account; history: Parameters<typeof loaded>[2] }
  | { type: 'pushed'; update: AccountUpdate }

function reducer(state: WalletState, action: Action): WalletState {
  switch (action.type) {
    case 'loaded':
      return loaded(state, action.account, action.history)
    case 'pushed':
      return pushed(state, action.update)
  }
}

function Wallet({ session, onSignOut }: { session: Session; onSignOut: () => void }) {
  const [ids, setIds] = useState<string[]>([])
  const [state, dispatch] = useReducer(reducer, {})
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [loadError, setLoadError] = useState<string | null>(null)

  const reload = useCallback(async (id: string) => {
    try {
      const [account, history] = await Promise.all([api.getAccount(id), api.getHistory(id)])
      dispatch({ type: 'loaded', account, history: history.items })
    } catch (e) {
      setLoadError(e instanceof Error ? e.message : String(e))
    }
  }, [])

  // The API knows which accounts are yours; load the list, then each account's history.
  const reloadAll = useCallback(async () => {
    setLoadError(null)
    try {
      const mine = await api.listAccounts()
      setIds(mine.map((a) => a.id))
      setSelectedId((current) => current ?? mine[0]?.id ?? null)
      await Promise.all(mine.map((a) => reload(a.id)))
    } catch (e) {
      setLoadError(e instanceof Error ? e.message : String(e))
    }
  }, [reload])

  useEffect(() => void reloadAll(), [reloadAll])

  const status: HubStatus = useWalletHub(
    ids,
    (update) => dispatch({ type: 'pushed', update }),
    () => void reloadAll(),
  )

  const add = useCallback(
    async (account: Account) => {
      setIds((current) => (current.includes(account.id) ? current : [...current, account.id]))
      setSelectedId(account.id)
      await reload(account.id)
    },
    [reload],
  )

  const refresh = useCallback(
    (touched: string[]) => touched.filter((id) => ids.includes(id)).forEach((id) => void reload(id)),
    [ids, reload],
  )

  const accounts = useMemo(() => ids.map((id) => state[id]?.account).filter((a): a is Account => !!a), [ids, state])
  const selected = selectedId ? state[selectedId] : undefined

  return (
    <div className="app">
      <header className="topbar">
        <div className="brand">
          <span className="brand-mark" aria-hidden="true" />
          <span>Wallet dashboard</span>
        </div>
        <div className="topbar-end">
          <StatusPill status={status} />
          <span className="user" title={session.user.email}>
            {session.user.displayName}
          </span>
          <button className="link small" onClick={onSignOut}>
            Sign out
          </button>
        </div>
      </header>

      {loadError && (
        <div className="banner" role="alert">
          {loadError}{' '}
          <button className="link" onClick={() => void reloadAll()}>
            Retry
          </button>
        </div>
      )}

      <main className="layout">
        <AccountList accounts={accounts} selectedId={selectedId} onSelect={setSelectedId} onAdd={add} />
        {selected ? (
          <AccountPanel
            key={selected.account.id}
            state={selected}
            otherAccounts={accounts.filter((a) => a.id !== selected.account.id)}
            onChanged={refresh}
          />
        ) : (
          <section className="panel empty">
            <h1>{ids.length === 0 ? `Welcome, ${session.user.displayName}` : 'Loading…'}</h1>
            <p>Open your first account on the left. Balances update live as money moves.</p>
          </section>
        )}
      </main>
    </div>
  )
}

function StatusPill({ status }: { status: HubStatus }) {
  const label = {
    connecting: 'Connecting…',
    live: 'Live',
    reconnecting: 'Reconnecting…',
    offline: 'Offline, retrying',
  }[status]
  return (
    <span className={`status status-${status}`} role="status" title="Real-time connection to the API">
      <span className="status-dot" aria-hidden="true" />
      {label}
    </span>
  )
}
