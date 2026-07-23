import { useState } from 'react';
import { useMaskingPolicies, useCreateMaskingPolicy } from './api';
import { useMaskingStore } from './store';

const STATUS_LABELS: Record<string, string> = { draft: 'Draft', active: 'Activa', superseded: 'Reemplazada' };
const STATUS_TONES: Record<string, string> = {
  draft: 'bg-amber-900/50 text-amber-300',
  active: 'bg-emerald-900/60 text-emerald-300',
  superseded: 'bg-slate-800 text-slate-400',
};

export function PolicyPicker({ dataSourceId }: { dataSourceId: string }) {
  const { data: policies, isLoading } = useMaskingPolicies(dataSourceId);
  const selectedPolicyId = useMaskingStore((s) => s.selectedPolicyId);
  const selectPolicy = useMaskingStore((s) => s.selectPolicy);

  const [showCreate, setShowCreate] = useState(false);
  const [newName, setNewName] = useState('');
  const create = useCreateMaskingPolicy(dataSourceId);

  const handleCreate = () => {
    if (!newName.trim()) return;
    create.mutate(
      { name: newName.trim() },
      {
        onSuccess: (result) => {
          selectPolicy(result.id);
          setNewName('');
          setShowCreate(false);
        },
      },
    );
  };

  return (
    <div className="p-3">
      <div className="mb-2 flex items-center justify-between">
        <h2 className="text-xs font-semibold uppercase tracking-wide text-slate-500">Política</h2>
        <button type="button" onClick={() => setShowCreate((v) => !v)} className="text-xs text-sky-400 hover:text-sky-300">
          {showCreate ? 'Cancelar' : '+ Nueva'}
        </button>
      </div>

      {showCreate && (
        <div className="mb-3 space-y-2 rounded-md border border-slate-700 bg-slate-950 p-2">
          <input
            type="text"
            value={newName}
            onChange={(e) => setNewName(e.target.value)}
            placeholder="Nombre de la política"
            className="w-full rounded border border-slate-700 bg-slate-900 px-2 py-1 text-sm text-slate-200 placeholder-slate-600 focus:border-sky-500 focus:outline-none"
          />
          {create.isError && <p className="text-xs text-red-400">{(create.error as Error).message}</p>}
          <button
            type="button"
            disabled={create.isPending || !newName.trim()}
            onClick={handleCreate}
            className="w-full rounded bg-sky-600 px-2 py-1 text-xs font-medium text-white hover:bg-sky-500 disabled:opacity-50"
          >
            Crear draft
          </button>
        </div>
      )}

      {isLoading && <p className="text-xs text-slate-500">Cargando políticas...</p>}
      {!isLoading && policies?.length === 0 && !showCreate && (
        <p className="text-xs text-slate-500">Sin políticas todavía para esta fuente.</p>
      )}

      <ul className="space-y-1">
        {policies?.map((policy) => (
          <li key={policy.id}>
            <button
              type="button"
              onClick={() => selectPolicy(policy.id)}
              className={`w-full rounded-md border px-2 py-1.5 text-left text-xs transition ${
                selectedPolicyId === policy.id
                  ? 'border-sky-600 bg-sky-950/50'
                  : 'border-transparent bg-slate-950 hover:border-slate-700'
              }`}
            >
              <div className="flex items-center justify-between gap-2">
                <span className="truncate font-medium text-slate-200">{policy.name}</span>
                <span className={`shrink-0 rounded-full px-1.5 py-0.5 text-[10px] ${STATUS_TONES[policy.status]}`}>
                  {STATUS_LABELS[policy.status] ?? policy.status}
                </span>
              </div>
              <div className="mt-0.5 text-slate-500">
                v{policy.version} · {policy.ruleCount} regla{policy.ruleCount === 1 ? '' : 's'} · {policy.domainCount} dominio
                {policy.domainCount === 1 ? '' : 's'}
              </div>
            </button>
          </li>
        ))}
      </ul>
    </div>
  );
}
