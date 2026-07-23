import { useState } from 'react';
import { TopBar } from './components/TopBar';
import { GraphCanvas } from './graph/GraphCanvas';
import { SchemaBrowser } from './graph/SchemaBrowser';
import { HypothesisPanel } from './panel/HypothesisPanel';
import { MaskingPolicyView } from './masking/MaskingPolicyView';

export type AppView = 'graph' | 'masking';

export function App() {
  const [activeView, setActiveView] = useState<AppView>('graph');

  return (
    <div className="flex h-screen w-screen flex-col overflow-hidden bg-slate-950 text-slate-100">
      <TopBar activeView={activeView} onViewChange={setActiveView} />
      <div className="flex min-h-0 flex-1">
        {activeView === 'graph' ? (
          <>
            <aside className="w-64 shrink-0 border-r border-slate-800">
              <SchemaBrowser />
            </aside>
            <main className="min-w-0 flex-1">
              <GraphCanvas />
            </main>
            <aside className="w-96 shrink-0 border-l border-slate-800 bg-slate-900">
              <HypothesisPanel />
            </aside>
          </>
        ) : (
          <MaskingPolicyView />
        )}
      </div>
    </div>
  );
}
