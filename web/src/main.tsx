import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { registerSW } from 'virtual:pwa-register'
import App from './App.tsx'
import { rememberRegistration } from './lib/app-update'
import { isDesktop } from './lib/bridge'
import './index.css'

// The offline app shell is for the phone. The laptop settings window loads local files and needs no service worker.
// It checks for a new version every time the app comes back to the foreground (a Home Screen app is rarely
// "reloaded"), and reloads once the new version has taken over.
if (!isDesktop()) {
  registerSW({
    immediate: true,
    onRegisteredSW(_url, registration) {
      if (!registration) return
      rememberRegistration(registration)
      document.addEventListener('visibilitychange', () => {
        if (document.visibilityState === 'visible') void registration.update()
      })
    },
  })
}

// Background refetching would count as activity and keep sessions alive (SPEC › auth › Session), so it is off.
const queryClient = new QueryClient({
  defaultOptions: {
    // staleTime: coming back to a screen shows what's already loaded instead of flashing a reload.
    queries: { refetchOnWindowFocus: false, refetchOnReconnect: false, retry: 1, staleTime: 15_000 },
  },
})

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <App />
    </QueryClientProvider>
  </StrictMode>,
)
