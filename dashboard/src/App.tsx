import { useCallback, useEffect, useMemo, useReducer, useState } from 'react'
import { api, ApiError, type Account, type AccountUpdate } from './api'
import { loaded, pushed, removed, type WalletState } from './feed'
import { useWalletHub, type HubStatus } from './hooks'
import { AccountList } from './components/AccountList'
import { AccountPanel } from './components/AccountPanel'

const STORAGE_KEY = 'wallet-dashboard.accounts'

type Action =
  | { type: 'loaded'; account: Account; history: Parameters<typeof loaded>[2] }
  | { type: 'pushed'; update: AccountUpdate }
  | { type: 'removed'; id: string }

function reducer(state: WalletState, action: Action): WalletState {
  switch (action.type) {
    case 'loaded':
      return loaded(state, action.account, action.history)
    case 'pushed':
      return pushed(state, action.update)
    case 'removed':
      return removed(state, action.id)
  }
}

function readSavedIds(): string[] {
  try {
    const saved = JSON.parse(localStorage.getItem(STORAGE_KEY) ?? '[]')
    return Array.isArray(saved) ? saved.filter((id) => typeof id === 'string') : []
  } catch {
    return []
  }
}

export default function App() {
  const [ids, setIds] = useState<string[]>(readSavedIds)
  const [state, dispatch] = useReducer(reducer, {})
  const [selectedId, setSelectedId] = useState<string | null>(ids[0] ?? null)
  const [loadError, setLoadError] = useState<string | null>(null)

  useEffect(() => localStorage.setItem(STORAGE_KEY, JSON.stringify(ids)), [ids])

  const reload = useCallback(async (id: string) => {
    try {
      const [account, history] = await Promise.all([api.getAccount(id), api.getHistory(id)])
      dispatch({ type: 'loaded', account, history: history.items })
    } catch (e) {
      if (e instanceof ApiError && e.status === 404) {
        setIds((current) => current.filter((x) => x !== id))
        dispatch({ type: 'removed', id })
      } else {
        setLoadError(e instanceof Error ? e.message : String(e))
      }
    }
  }, [])

  const reloadAll = useCallback(() => {
    setLoadError(null)
    ids.forEach((id) => void reload(id))
  }, [ids, reload])

  // Load once on start; later changes load the one account they touch.
  useEffect(reloadAll, [])

  const status: HubStatus = useWalletHub(
    ids,
    (update) => dispatch({ type: 'pushed', update }),
    reloadAll,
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

  const forget = (id: string) => {
    setIds((current) => current.filter((x) => x !== id))
    dispatch({ type: 'removed', id })
    if (selectedId === id) setSelectedId(ids.find((x) => x !== id) ?? null)
  }

  const accounts = useMemo(() => ids.map((id) => state[id]?.account).filter((a): a is Account => !!a), [ids, state])
  const selected = selectedId ? state[selectedId] : undefined

  return (
    <div className="app">
      <header className="topbar">
        <div className="brand">
          <span className="brand-mark" aria-hidden="true" />
          <span>Wallet dashboard</span>
        </div>
        <StatusPill status={status} />
      </header>

      {loadError && (
        <div className="banner" role="alert">
          {loadError} <button className="link" onClick={reloadAll}>Retry</button>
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
            onForget={() => forget(selected.account.id)}
          />
        ) : (
          <section className="panel empty">
            <h1>No account selected</h1>
            <p>Open an account on the left, or add an existing one by its id. Balances update live as money moves.</p>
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
