import { HubConnection, HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr'
import { useCallback, useEffect, useRef, useState } from 'react'
import { ApiError, type AccountUpdate } from './api'
import { accessToken } from './session'

export type HubStatus = 'connecting' | 'live' | 'reconnecting' | 'offline'

/**
 * Keeps one SignalR connection open and watches the given accounts on it. Group membership is
 * per connection, so after a reconnect every account is watched again and the caller reloads
 * balances, because pushes sent while disconnected are not replayed.
 *
 * The connection is closed while the tab is hidden and reopened when it is shown again. A
 * background tab then costs the server nothing, and free hosts that sleep when idle can sleep.
 */
export function useWalletHub(
  accountIds: string[],
  onUpdate: (update: AccountUpdate) => void,
  onReconnected: () => void,
): HubStatus {
  const [status, setStatus] = useState<HubStatus>('connecting')
  const connectionRef = useRef<HubConnection | null>(null)
  const watched = useRef(new Set<string>())
  const ids = useRef(accountIds)
  const handlers = useRef({ onUpdate, onReconnected })

  useEffect(() => {
    handlers.current = { onUpdate, onReconnected }
  })

  const syncWatches = useCallback(async () => {
    const connection = connectionRef.current
    if (connection?.state !== HubConnectionState.Connected) return
    const wanted = new Set(ids.current)
    for (const id of wanted) {
      if (watched.current.has(id)) continue
      watched.current.add(id)
      await connection.invoke('Watch', id).catch((error) => {
        watched.current.delete(id)
        console.warn(`Could not watch account ${id}`, error)
      })
    }
    for (const id of [...watched.current]) {
      if (wanted.has(id)) continue
      watched.current.delete(id)
      await connection.invoke('Unwatch', id).catch(() => undefined)
    }
  }, [])

  useEffect(() => {
    let disposed = false
    let paused = false
    let resumed = false
    let retryTimer: ReturnType<typeof setTimeout> | undefined
    const connection = new HubConnectionBuilder()
      // Read on every (re)connect, so a fresh token is used after signing in again.
      .withUrl('/hubs/wallet', { accessTokenFactory: () => accessToken() ?? '' })
      .withAutomaticReconnect()
      .configureLogging(LogLevel.Warning)
      .build()
    connectionRef.current = connection

    connection.on('AccountUpdated', (update: AccountUpdate) => handlers.current.onUpdate(update))
    connection.onreconnecting(() => setStatus('reconnecting'))
    connection.onreconnected(async () => {
      watched.current.clear()
      setStatus('live')
      await syncWatches()
      handlers.current.onReconnected()
    })
    connection.onclose(() => {
      watched.current.clear()
      if (disposed || paused) return
      setStatus('offline')
      retryTimer = setTimeout(start, 5000)
    })

    // Automatic reconnect only covers drops after a successful start, so the first start retries itself.
    async function start() {
      try {
        await connection.start()
        if (disposed || paused) return
        setStatus('live')
        await syncWatches()
        if (resumed) handlers.current.onReconnected()
      } catch {
        if (disposed || paused) return
        setStatus('offline')
        retryTimer = setTimeout(start, 5000)
      }
    }
    function onVisibilityChange() {
      if (document.hidden) {
        paused = true
        clearTimeout(retryTimer)
        void connection.stop()
      } else if (paused) {
        paused = false
        resumed = true
        setStatus('connecting')
        void start()
      }
    }

    document.addEventListener('visibilitychange', onVisibilityChange)
    void start()

    return () => {
      disposed = true
      document.removeEventListener('visibilitychange', onVisibilityChange)
      clearTimeout(retryTimer)
      void connection.stop()
    }
  }, [syncWatches])

  useEffect(() => {
    ids.current = accountIds
    void syncWatches()
  }, [accountIds, syncWatches])

  return status
}

function newKey(): string {
  if (typeof crypto.randomUUID === 'function') return crypto.randomUUID()
  const bytes = crypto.getRandomValues(new Uint8Array(16))
  return Array.from(bytes, (b) => b.toString(16).padStart(2, '0')).join('')
}

/**
 * Runs a money-moving request with an idempotency key. The key is kept when the outcome is
 * unknown (network error, 5xx, 409, 429), so pressing the button again retries the same request
 * and the server applies it at most once. It is dropped after a definite answer, or when the
 * form changes, since a different request needs a different key.
 */
export function useMoneyAction() {
  const keyRef = useRef<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<ApiError | null>(null)

  const reset = useCallback(() => {
    keyRef.current = null
    setError(null)
  }, [])

  const run = useCallback(async <T,>(send: (idempotencyKey: string) => Promise<T>): Promise<T | undefined> => {
    keyRef.current ??= newKey()
    setBusy(true)
    setError(null)
    try {
      const result = await send(keyRef.current)
      keyRef.current = null
      return result
    } catch (e) {
      const apiError = e instanceof ApiError ? e : new ApiError(0, undefined, String(e))
      if (!apiError.retryable) keyRef.current = null
      setError(apiError)
      return undefined
    } finally {
      setBusy(false)
    }
  }, [])

  return { run, busy, error, reset, willRetrySameRequest: error?.retryable === true }
}
