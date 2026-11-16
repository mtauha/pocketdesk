import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { registerSW } from 'virtual:pwa-register'
import App from './App.tsx'
import { isDesktop } from './lib/bridge'
import './index.css'

// The offline app shell is for the phone. The laptop settings window loads local files and needs no service worker.
if (!isDesktop()) registerSW({ immediate: true })

// Background refetching would count as activity and keep sessions alive (SPEC › auth › Session), so it is off.
const queryClient = new QueryClient({
  defaultOptions: {
    queries: { refetchOnWindowFocus: false, refetchOnReconnect: false, retry: 1 },
  },
})

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <App />
    </QueryClientProvider>
  </StrictMode>,
)
