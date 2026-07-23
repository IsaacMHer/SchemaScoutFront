import { useState } from 'react';
import { useSnapshotColumns } from '../api/queries';
import { useAddMaskingRule, useMaskingPolicyDetail } from './api';
import { useMaskingStore } from './store';
import { PreviewSection } from './PreviewSection';
import { IdentityDomainForm } from './IdentityDomainForm';
import { evaluatePiiHeuristic } from './piiHeuristic';
import {
  DB_STRING_TO_MASKING_METHOD,
  MASKING_METHOD_LABELS,
  STANDALONE_BLOCKED_METHODS,
  STANDALONE_USABLE_METHODS,
  UNIMPLEMENTED_METHODS,
  type MaskingMethod,
  type MaskingRuleSummary,
  type PolicyDetail,
} from './types';

type AssignMode = 'existing' | 'new' | 'standalone';

export function RuleAssignmentPanel({ snapshotId, policyId }: { snapshotId: string; policyId: string }) {
  const selectedSchema = useMaskingStore((s) => s.selectedSchema);
  const selectedTable = useMaskingStore((s) => s.selectedTable);
  const editingColumn = useMaskingStore((s) => s.editingColumn);
  const setEditingColumn = useMaskingStore((s) => s.setEditingColumn);

  const { data: policy } = useMaskingPolicyDetail(policyId);
  const { data: columns } = useSnapshotColumns(snapshotId, selectedSchema, selectedTable);

  if (!editingColumn || !selectedSchema || !selectedTable) {
    return (
      <div className="flex h-full items-center justify-center p-6 text-center text-sm text-slate-500">
        Elegí una columna para asignarle o revisarle una regla.
      </div>
    );
  }

  const column = columns?.find((c) => c.columnName === editingColumn);
  const existingRule = policy?.rules.find(
    (r) => r.schemaName === selectedSchema && r.tableName === selectedTable && r.columnName === editingColumn,
  );

  return (
    <div className="flex h-full flex-col">
      <div className="flex items-center justify-between border-b border-slate-800 px-4 py-3">
        <div className="min-w-0">
          <h2 className="truncate text-sm font-semibold text-slate-100">{editingColumn}</h2>
          <p className="truncate text-xs text-slate-500">
            {selectedSchema}.{selectedTable} · {column?.normalizedType ?? '...'}
          </p>
        </div>
        <button type="button" onClick={() => setEditingColumn(null)} className="text-slate-500 hover:text-slate-200">
          ✕
        </button>
      </div>

      <div className="min-h-0 flex-1 overflow-y-auto p-4">
        {existingRule && policy ? (
          <ExistingRuleView rule={existingRule} policy={policy} />
        ) : column ? (
          <NewRuleForm
            policyId={policyId}
            schemaName={selectedSchema}
            tableName={selectedTable}
            columnName={editingColumn}
            normalizedType={column.normalizedType}
            policy={policy}
            onSaved={() => setEditingColumn(null)}
          />
        ) : (
          <p className="text-xs text-slate-500">Cargando columna...</p>
        )}
      </div>
    </div>
  );
}

function ExistingRuleView({ rule, policy }: { rule: MaskingRuleSummary; policy: PolicyDetail }) {
  const domain = rule.identityDomainId ? policy.identityDomains.find((d) => d.id === rule.identityDomainId) : undefined;
  const method = rule.method ? DB_STRING_TO_MASKING_METHOD[rule.method] : undefined;
  const pii = evaluatePiiHeuristic(rule.columnName);

  return (
    <div className="space-y-3 text-sm">
      <div className="rounded-md bg-slate-900/60 p-3">
        <p className="text-xs text-slate-500">Ya tiene una regla asignada</p>
        {domain ? (
          <p className="mt-1 text-slate-200">
            Hereda del dominio de identidad <span className="font-medium text-sky-300">{domain.name}</span> (
            {method ? MASKING_METHOD_LABELS[method] : domain.method})
          </p>
        ) : (
          <p className="mt-1 text-slate-200">
            Método standalone: <span className="font-medium text-sky-300">{method ? MASKING_METHOD_LABELS[method] : rule.method}</span>
          </p>
        )}
      </div>

      {pii.isLikelyPersonalData && (
        <p className="rounded-md bg-amber-950/40 p-2 text-xs text-amber-300">
          Heurística de nombre: posible {pii.reasons.join(', ')} — ya cubierta por esta regla.
        </p>
      )}

      <p className="text-xs text-slate-500">
        Las reglas de una política son append-only: una vez guardadas no se pueden editar ni borrar
        (ni siquiera en Draft — es el mismo diseño que <code className="text-slate-400">MaskingPolicy</code> usa para
        todo). Para asignar otra técnica a esta columna, creá una nueva versión Draft de la política.
      </p>
    </div>
  );
}

function NewRuleForm({
  policyId,
  schemaName,
  tableName,
  columnName,
  normalizedType,
  policy,
  onSaved,
}: {
  policyId: string;
  schemaName: string;
  tableName: string;
  columnName: string;
  normalizedType: string;
  policy: PolicyDetail | undefined;
  onSaved: () => void;
}) {
  const [mode, setMode] = useState<AssignMode>(policy?.identityDomains.length ? 'existing' : 'new');
  const [selectedDomainId, setSelectedDomainId] = useState<string>(policy?.identityDomains[0]?.id ?? '');
  const [standaloneMethod, setStandaloneMethod] = useState<MaskingMethod>('Redact');

  const addRule = useAddMaskingRule(policyId);
  const pii = evaluatePiiHeuristic(columnName);

  const canSave = mode === 'existing' ? Boolean(selectedDomainId) : mode === 'standalone' ? Boolean(standaloneMethod) : false;

  const handleSave = () => {
    addRule.mutate(
      {
        schemaName,
        tableName,
        columnName,
        identityDomainId: mode === 'existing' ? selectedDomainId : null,
        method: mode === 'standalone' ? standaloneMethod : null,
        paramsJson: null,
      },
      { onSuccess: onSaved },
    );
  };

  return (
    <div className="space-y-4">
      {pii.isLikelyPersonalData && (
        <p className="rounded-md bg-amber-950/40 p-2 text-xs text-amber-300">
          Heurística de nombre (no verificado): esta columna podría tener {pii.reasons.join(', ')}.
        </p>
      )}

      <div className="flex gap-1 rounded-md border border-slate-700 bg-slate-950 p-0.5 text-xs">
        <ModeButton active={mode === 'existing'} onClick={() => setMode('existing')} disabled={!policy?.identityDomains.length}>
          Dominio existente
        </ModeButton>
        <ModeButton active={mode === 'new'} onClick={() => setMode('new')}>
          Dominio nuevo
        </ModeButton>
        <ModeButton active={mode === 'standalone'} onClick={() => setMode('standalone')}>
          Standalone
        </ModeButton>
      </div>

      {mode === 'existing' && (
        <label className="block text-xs text-slate-400">
          Identity Domain
          <select
            value={selectedDomainId}
            onChange={(e) => setSelectedDomainId(e.target.value)}
            className="mt-1 w-full rounded border border-slate-700 bg-slate-900 px-2 py-1 text-sm text-slate-200"
          >
            {policy?.identityDomains.length === 0 && <option value="">Sin dominios en esta política</option>}
            {policy?.identityDomains.map((d) => (
              <option key={d.id} value={d.id}>
                {d.name} ({d.method})
              </option>
            ))}
          </select>
        </label>
      )}

      {mode === 'new' && (
        <IdentityDomainForm
          policyId={policyId}
          onCreated={(domainId) => {
            setSelectedDomainId(domainId);
            setMode('existing');
          }}
        />
      )}

      {mode === 'standalone' && (
        <label className="block text-xs text-slate-400">
          Método standalone
          <select
            value={standaloneMethod}
            onChange={(e) => setStandaloneMethod(e.target.value as MaskingMethod)}
            className="mt-1 w-full rounded border border-slate-700 bg-slate-900 px-2 py-1 text-sm text-slate-200"
          >
            {STANDALONE_USABLE_METHODS.map((m) => (
              <option key={m} value={m}>
                {MASKING_METHOD_LABELS[m]}
              </option>
            ))}
            {[...STANDALONE_BLOCKED_METHODS, ...UNIMPLEMENTED_METHODS].map((m) => (
              <option key={m} value={m} disabled>
                {MASKING_METHOD_LABELS[m]} — no disponible
              </option>
            ))}
          </select>
          {(STANDALONE_BLOCKED_METHODS as string[]).includes(standaloneMethod) && (
            <p className="mt-1 text-amber-400">Este método no tiene ruta de aprovisionamiento de clave hoy: solo funciona dentro de un Identity Domain.</p>
          )}
        </label>
      )}

      {mode !== 'new' && (
        <PreviewSection
          policyId={policyId}
          normalizedType={normalizedType}
          identityDomainId={mode === 'existing' ? selectedDomainId || null : null}
          method={mode === 'standalone' ? standaloneMethod : null}
        />
      )}

      {mode !== 'new' && (
        <>
          {addRule.isError && <p className="text-xs text-red-400">{(addRule.error as Error).message}</p>}
          <button
            type="button"
            disabled={!canSave || addRule.isPending}
            onClick={handleSave}
            className="w-full rounded-md bg-emerald-600 px-3 py-2 text-sm font-medium text-white hover:bg-emerald-500 disabled:cursor-not-allowed disabled:opacity-50"
          >
            {addRule.isPending ? 'Guardando...' : 'Guardar regla'}
          </button>
          <p className="text-center text-xs text-slate-600">No editable una vez guardada.</p>
        </>
      )}
    </div>
  );
}

function ModeButton({
  active,
  onClick,
  disabled,
  children,
}: {
  active: boolean;
  onClick: () => void;
  disabled?: boolean;
  children: string;
}) {
  return (
    <button
      type="button"
      onClick={onClick}
      disabled={disabled}
      className={`flex-1 rounded px-2 py-1 transition disabled:cursor-not-allowed disabled:opacity-40 ${
        active ? 'bg-sky-600 text-white' : 'text-slate-400 hover:text-slate-100'
      }`}
    >
      {children}
    </button>
  );
}
