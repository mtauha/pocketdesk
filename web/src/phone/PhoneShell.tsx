import type { ReactNode } from 'react'
import { useLiveSync } from '../lib/api/sync'
import { navigate, usePath } from '../lib/router'
import { AppDetailScreen } from './AppScreen'
import { AppsScreen, FilesScreen } from './screens'
import { FolderScreen } from './FolderScreen'
import { InputScreen } from './InputScreen'
import { PreviewScreen } from './preview/PreviewScreen'
import { SchedulesScreen } from './SchedulesScreen'
import { WorkflowScreen } from './WorkflowScreen'
import { UpcomingIsland } from './UpcomingIsland'
import { SystemScreen } from './SystemScreen'

type Tab = 'apps' | 'files' | 'system'

const tabs: { id: Tab; label: string; path: string; icon: ReactNode }[] = [
  {
    id: 'apps',
    label: 'Apps',
    path: '/apps',
    icon: (
      <svg viewBox="0 0 24 24" className="h-6 w-6" fill="none" stroke="currentColor" strokeWidth="1.8" aria-hidden>
        <rect x="3.5" y="3.5" width="7" height="7" rx="2" /><rect x="13.5" y="3.5" width="7" height="7" rx="2" />
        <rect x="3.5" y="13.5" width="7" height="7" rx="2" /><rect x="13.5" y="13.5" width="7" height="7" rx="2" />
      </svg>
    ),
  },
  {
    id: 'files',
    label: 'Files',
    path: '/files',
    icon: (
      <svg viewBox="0 0 24 24" className="h-6 w-6" fill="none" stroke="currentColor" strokeWidth="1.8" aria-hidden>
        <path d="M3.5 7.5a2 2 0 0 1 2-2h4l2 2h7a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2h-13a2 2 0 0 1-2-2z" strokeLinejoin="round" />
      </svg>
    ),
  },
  {
    id: 'system',
    label: 'System',
    path: '/system',
    icon: (
      <svg viewBox="0 0 24 24" className="h-6 w-6" fill="none" stroke="currentColor" strokeWidth="1.8" aria-hidden>
        <rect x="3.5" y="4.5" width="17" height="11" rx="2" /><path d="M8 19.5h8M12 15.5v4" strokeLinecap="round" />
      </svg>
    ),
  },
]

function tabFor(path: string): Tab {
  if (path.startsWith('/files') || path.startsWith('/preview')) return 'files'
  if (path.startsWith('/system')) return 'system'
  return 'apps'
}

/** Signed-in phone UI: Apps · Files · System (SPEC › UX Principles). */
export function PhoneShell({ onLock }: { onLock: () => void }) {
  const path = usePath()
  useLiveSync() // the laptop pushes every change; screens show its latest state
  const tab = tabFor(path)
  const appMatch = /^\/apps\/([^/]+)$/.exec(path)
  const workflowMatch = /^\/system\/workflows\/([^/]+)$/.exec(path)
  const folderMatch = /^\/files\/([^/]+)((?:\/[^/]+)*)\/?$/.exec(path)
  const previewMatch = /^\/preview\/([^/]+)((?:\/[^/]+)+)$/.exec(path)

  // Full screen: the trackpad needs every pixel, and a stray tab tap would end control.
  if (path === '/system/input') return <><InputScreen /><UpcomingIsland /></>
  // Full screen too: the document gets the room the tab bar would take; back returns to its folder.
  if (previewMatch) {
    return (
      <>
        <PreviewScreen
          key={path}
          root={decodeURIComponent(previewMatch[1]!)}
          path={previewMatch[2]!.split('/').filter(Boolean).map(decodeURIComponent).join('/')}
        />
        <UpcomingIsland />
      </>
    )
  }

  return (
    <div className="mx-auto max-w-md pb-28">
      {appMatch ? (
        <AppDetailScreen id={decodeURIComponent(appMatch[1]!)} />
      ) : folderMatch ? (
        <FolderScreen
          key={path}
          root={decodeURIComponent(folderMatch[1]!)}
          path={folderMatch[2]!.split('/').filter(Boolean).map(decodeURIComponent).join('/')}
        />
      ) : path === '/system/schedules' ? (
        <SchedulesScreen />
      ) : workflowMatch ? (
        <WorkflowScreen id={workflowMatch[1] === 'new' ? null : decodeURIComponent(workflowMatch[1]!)} />
      ) : tab === 'files' ? (
        <FilesScreen />
      ) : tab === 'system' ? (
        <SystemScreen onLock={onLock} />
      ) : (
        <AppsScreen />
      )}
      <UpcomingIsland />
      <nav aria-label="Sections" className="tab-bar glass fixed inset-x-0 bottom-0 z-20 border-t border-muted/20 pb-[max(8px,env(safe-area-inset-bottom))]">
        <ul className="mx-auto flex max-w-md justify-around pt-1.5">
          {tabs.map((t) => (
            <li key={t.id}>
              <button
                type="button"
                aria-current={tab === t.id ? 'page' : undefined}
                onClick={() => navigate(t.path)}
                className={`flex min-h-12 min-w-20 flex-col items-center justify-center gap-0.5 text-[11px] font-medium transition-colors ${tab === t.id ? 'text-accent' : 'text-muted hover:text-ink'}`}
              >
                {t.icon}
                {t.label}
              </button>
            </li>
          ))}
        </ul>
      </nav>
    </div>
  )
}
