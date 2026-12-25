import { MutationCache, QueryCache, QueryClient, QueryClientProvider, useQuery, useQueryClient } from '@tanstack/react-query'
import { createContext, useContext, useEffect, useMemo, useState, type ReactNode } from 'react'
import { api, apiFetch, ApiError, resetCsrfToken } from '../lib/api'
import type { UserSession } from '../types'

type AuthContextValue = {
  user: UserSession | null
  isLoading: boolean
  login: (email: string, password: string, rememberMe: boolean) => Promise<void>
  changePassword: (currentPassword: string, newPassword: string) => Promise<void>
  logout: () => Promise<void>
  hasPermission: (permission: string) => boolean
}

const AuthContext = createContext<AuthContextValue | null>(null)

const authKey = ['session']
const client = new QueryClient({
  defaultOptions: { queries: { retry: false, gcTime: 0, networkMode: 'always' } },
})

// A new cache for each signed-in workspace keeps data separate on shared phones.
function workspaceClient() {
  function onError(error: unknown) {
    if (!(error instanceof ApiError)) return
    if (error.status === 401) setSession(null)
    if (error.status === 403) void client.invalidateQueries({ queryKey: authKey })
  }
  return new QueryClient({
    queryCache: new QueryCache({ onError }),
    mutationCache: new MutationCache({ onError }),
    defaultOptions: {
      queries: { retry: false, staleTime: 30_000, networkMode: 'always', refetchOnWindowFocus: false, refetchOnReconnect: false },
      mutations: { retry: false, networkMode: 'always' },
    },
  })
}

function setSession(user: UserSession | null) {
  resetCsrfToken()
  void client.cancelQueries({ queryKey: authKey })
  client.setQueryData(authKey, user)
}

async function session(signal: AbortSignal) {
  try {
    return await apiFetch<UserSession>('/api/auth/me', { signal, cache: 'no-store' })
  } catch (error) {
    if (error instanceof ApiError && error.status === 401) return null
    throw error
  }
}

function Workspace({user, children}: {user: UserSession | null; children: ReactNode}) {
  const [cache] = useState(workspaceClient)
  return <QueryClientProvider client={cache}>
    <SessionProvider user={user} setUser={setSession} isLoading={false}>{children}</SessionProvider>
  </QueryClientProvider>
}

function Session({children}: {children: ReactNode}) {
  const { data, isPending, isError, refetch } = useQuery({
    queryKey: authKey, queryFn: ({signal}) => session(signal), refetchOnWindowFocus:false,
  })
  useEffect(() => {
    function resume(event: PageTransitionEvent) {
      if (event.persisted) {
        resetCsrfToken()
        void refetch()
      }
    }
    window.addEventListener('pageshow', resume)
    return () => window.removeEventListener('pageshow', resume)
  }, [refetch])
  if (isPending) return <div className="app-loader" role="status">Đang mở MTL TECHNOLOGY…</div>
  if (isError && data === undefined) return <div className="pwa-ui"><div className="notice" role="alert">
    Không có kết nối với MTL. <button onClick={() => void refetch()}>Thử lại</button>
  </div></div>
  return <Workspace key={data ? data.companyId + ':' + data.id : 'login'} user={data ?? null}>{children}</Workspace>
}

export function AuthProvider({children}: {children:ReactNode}) {
  return <QueryClientProvider client={client}><Session>{children}</Session></QueryClientProvider>
}

export function SessionProvider({ user, setUser, isLoading, children }: {
  user: UserSession | null
  setUser: (user: UserSession | null) => void
  isLoading: boolean
  children: ReactNode
}) {
  const cache=useQueryClient()
  const value = useMemo<AuthContextValue>(
    () => ({
      user,
      isLoading,
      login: async (email, password, rememberMe) => {
        const session = await api.post<UserSession>('/api/auth/login', { email, password, rememberMe })
        resetCsrfToken()
        cache.clear()
        setUser(session)
      },
      changePassword: async (currentPassword, newPassword) => {
        const session = await api.post<UserSession>('/api/auth/change-password', { currentPassword, newPassword })
        resetCsrfToken()
        cache.clear()
        setUser(session)
      },
      logout: async () => {
        await api.post<void>('/api/auth/logout')
        resetCsrfToken()
        cache.clear()
        setUser(null)
      },
      hasPermission: (permission) => user?.permissions.includes(permission) ?? false,
    }),
    [isLoading, user, setUser, cache],
  )

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>
}

// This hook intentionally lives beside its provider to keep the auth contract private.
// eslint-disable-next-line react-refresh/only-export-components
export function useAuth() {
  const context = useContext(AuthContext)
  if (!context) throw new Error('useAuth must be used inside AuthProvider')
  return context
}

