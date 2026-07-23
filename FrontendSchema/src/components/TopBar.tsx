import type { ReactNode } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { useSettingsStore } from '../store/settingsStore';
import { useGraphStore, type StatusFilter } from '../store/graphStore';
import { CONFIDENCE_LABELS, CONFIDENCE_COLORS, DECLARED_COLOR } from '../graph/confidence';
import type { AppView } from '../App';

export function TopBar({ activeView, onViewChange }: { activeView: AppView; onViewChange: (view: AppView) => void }) {
  const apiBaseUrl = useSettingsStore((s) => s.apiBaseUrl);
  const token = useSettingsStore((s) => s.token);
  const snapshotId = useSettingsStore((s) => s.snapshotId);
  const runId = useSettingsStore((s) => s.runId);
  const dataSourceId = useSettingsStore((s) => s.dataSourceId);
  const setApiBaseUrl = useSettingsStore((s) => s.setApiBaseUrl);
  const setToken = useSettingsStore((s) => s.setToken);
  const setSnapshotId = useSettingsStore((s) => s.setSnapshotId);
  const setRunId = useSettingsStore((s) => s.setRunId);
  const setDataSourceId = useSettingsStore((s) => s.setDataSourceId);

  return (
    <header className="flex flex-col gap-2 border-b border-slate-800 bg-slate-900 px-4 py-2">
      <div className="flex flex-wrap items-center gap-3">
        <span className="whitespace-nowrap text-sm font-semibold text-slate-100">SchemaScout</span>

        <nav className="flex rounded-md border border-slate-700 bg-slate-950 p-0.5 text-xs">
          <TabButton active={activeView === 'graph'} onClick={() => onViewChange('graph')}>
            Grafo
          </TabButton>
          <TabButton active={activeView === 'masking'} onClick={() => onViewChange('masking')}>
            Políticas de enmascarado
          </TabButton>
        </nav>

        <LabeledInput label="API" value={apiBaseUrl} onChange={setApiBaseUrl} width="w-52" placeholder="https://localhost:5001" />
        <LabeledInput label="Token" value={token} onChange={setToken} width="w-32" placeholder="Bearer token" type="password" />
        <LabeledInput label="Data source" value={dataSourceId} onChange={setDataSourceId} width="w-44" placeholder="data source id (guid)" />
        <LabeledInput label="Snapshot" value={snapshotId} onChange={setSnapshotId} width="w-44" placeholder="snapshot id (guid)" />
        {activeView === 'graph' && (
          <LabeledInput label="Run" value={runId} onChange={setRunId} width="w-44" placeholder="auto (último completo)" />
        )}
      </div>

      {activeView === 'graph' && <GraphControls />}
    </header>
  );
}

function TabButton({ active, onClick, children }: { active: boolean; onClick: () => void; children: ReactNode }) {
  return (
    <button
      type="button"
      onClick={onClick}
      className={`rounded px-3 py-1 transition ${active ? 'bg-sky-600 text-white' : 'text-slate-400 hover:text-slate-100'}`}
    >
      {children}
    </button>
  );
}

function GraphControls() {
  const minScore = useGraphStore((s) => s.minScore);
  const statusFilter = useGraphStore((s) => s.statusFilter);
  const showRejected = useGraphStore((s) => s.showRejected);
  const setMinScore = useGraphStore((s) => s.setMinScore);
  const setStatusFilter = useGraphStore((s) => s.setStatusFilter);
  const setShowRejected = useGraphStore((s) => s.setShowRejected);

  const queryClient = useQueryClient();

  return (
    <div className="flex flex-wrap items-center gap-3 text-xs text-slate-300">
      <Legend />

      <label className="flex items-center gap-1.5">
        Score mín.
        <input
          type="range"
          min={0}
          max={1}
          step={0.05}
          value={minScore}
          onChange={(e) => setMinScore(Number(e.target.value))}
          className="w-24"
        />
        <span className="w-9 text-right tabular-nums">{minScore.toFixed(2)}</span>
      </label>

      <select
        value={statusFilter}
        onChange={(e) => setStatusFilter(e.target.value as StatusFilter)}
        className="rounded border border-slate-700 bg-slate-950 px-1.5 py-1"
      >
        <option value="all">Todos los estados</option>
        <option value="proposed">Propuestas</option>
        <option value="confirmed">Confirmadas</option>
        <option value="rejected">Rechazadas</option>
      </select>

      <label className="flex items-center gap-1.5">
        <input type="checkbox" checked={showRejected} onChange={(e) => setShowRejected(e.target.checked)} />
        Mostrar rechazadas
      </label>

      <button
        type="button"
        onClick={() => queryClient.invalidateQueries({ queryKey: ['schema-graph'] })}
        className="rounded bg-slate-800 px-2.5 py-1 hover:bg-slate-700"
      >
        Refrescar
      </button>
    </div>
  );
}

function Legend() {
  return (
    <div className="hidden items-center gap-2 border-r border-slate-800 pr-3 lg:flex">
      <LegendSwatch color={DECLARED_COLOR} label="FK declarada" solid />
      {(Object.keys(CONFIDENCE_COLORS) as Array<keyof typeof CONFIDENCE_COLORS>).map((bucket) => (
        <LegendSwatch key={bucket} color={CONFIDENCE_COLORS[bucket]} label={CONFIDENCE_LABELS[bucket]} />
      ))}
    </div>
  );
}

function LegendSwatch({ color, label, solid = false }: { color: string; label: string; solid?: boolean }) {
  return (
    <span className="flex items-center gap-1" title={label}>
      <svg width="14" height="6" aria-hidden="true">
        <line x1="0" y1="3" x2="14" y2="3" stroke={color} strokeWidth={2} strokeDasharray={solid ? undefined : '3,2'} />
      </svg>
    </span>
  );
}

function LabeledInput({
  label,
  value,
  onChange,
  width,
  placeholder,
  type = 'text',
}: {
  label: string;
  value: string;
  onChange: (value: string) => void;
  width: string;
  placeholder?: string;
  type?: string;
}) {
  return (
    <label className="flex items-center gap-1.5 text-xs text-slate-400">
      {label}
      <input
        type={type}
        value={value}
        onChange={(e) => onChange(e.target.value)}
        placeholder={placeholder}
        className={`${width} rounded border border-slate-700 bg-slate-950 px-2 py-1 text-slate-200 placeholder-slate-600 focus:border-sky-500 focus:outline-none`}
      />
    </label>
  );
}
