import { useSnapshotColumns } from '../api/queries';
import { useMaskingPolicyDetail } from './api';
import { useMaskingStore } from './store';
import { evaluatePiiHeuristic } from './piiHeuristic';
import { DB_STRING_TO_MASKING_METHOD, MASKING_METHOD_LABELS } from './types';
import type { MaskingRuleSummary } from './types';

export function ColumnTable({ snapshotId, policyId }: { snapshotId: string; policyId: string }) {
  const selectedSchema = useMaskingStore((s) => s.selectedSchema);
  const selectedTable = useMaskingStore((s) => s.selectedTable);
  const setEditingColumn = useMaskingStore((s) => s.setEditingColumn);

  const { data: columns, isLoading: columnsLoading } = useSnapshotColumns(snapshotId, selectedSchema, selectedTable);
  const { data: policy, isLoading: policyLoading } = useMaskingPolicyDetail(policyId);

  if (!selectedSchema || !selectedTable) {
    return (
      <div className="flex h-full items-center justify-center p-6 text-center text-sm text-slate-500">
        Elegí una tabla en la lista de la izquierda.
      </div>
    );
  }

  if (columnsLoading || policyLoading) {
    return <div className="p-6 text-sm text-slate-500">Cargando columnas...</div>;
  }

  const rulesByColumn = new Map<string, MaskingRuleSummary>(
    (policy?.rules ?? [])
      .filter((rule) => rule.schemaName === selectedSchema && rule.tableName === selectedTable)
      .map((rule) => [rule.columnName, rule]),
  );
  const domainsById = new Map((policy?.identityDomains ?? []).map((d) => [d.id, d]));
  const isDraft = policy?.status === 'draft';

  const unassignedPiiCount = (columns ?? []).filter(
    (c) => !rulesByColumn.has(c.columnName) && evaluatePiiHeuristic(c.columnName).isLikelyPersonalData,
  ).length;

  return (
    <div className="p-4">
      <div className="mb-3 flex items-center justify-between">
        <h1 className="text-sm font-semibold text-slate-100">
          {selectedSchema}.{selectedTable}
        </h1>
        {unassignedPiiCount > 0 && (
          <span className="flex items-center gap-1.5 rounded-full bg-red-950/60 px-2.5 py-1 text-xs text-red-300">
            ⚠ {unassignedPiiCount} columna{unassignedPiiCount === 1 ? '' : 's'} con posibles datos personales sin política
          </span>
        )}
      </div>

      <table className="w-full border-collapse text-sm">
        <thead>
          <tr className="border-b border-slate-800 text-left text-xs uppercase tracking-wide text-slate-500">
            <th className="py-2 pr-3">Columna</th>
            <th className="py-2 pr-3">Tipo</th>
            <th className="py-2 pr-3">Posible PII</th>
            <th className="py-2 pr-3">Regla</th>
            <th className="py-2 pr-3" />
          </tr>
        </thead>
        <tbody>
          {columns?.map((column) => {
            const rule = rulesByColumn.get(column.columnName);
            const pii = evaluatePiiHeuristic(column.columnName);
            const unassignedAndSensitive = !rule && pii.isLikelyPersonalData;

            return (
              <tr
                key={column.columnName}
                className={`border-b border-slate-900 ${unassignedAndSensitive ? 'bg-red-950/20' : ''}`}
              >
                <td className="py-2 pr-3 font-medium text-slate-200">
                  {column.columnName}
                  {column.isPrimaryKey && <span className="ml-1.5 text-[10px] text-slate-500">PK</span>}
                </td>
                <td className="py-2 pr-3 text-slate-400">{column.normalizedType}</td>
                <td className="py-2 pr-3">
                  {pii.isLikelyPersonalData && (
                    <span
                      className="cursor-help rounded-full bg-amber-900/50 px-2 py-0.5 text-xs text-amber-300"
                      title={`Heurística de nombre (no verificado): ${pii.reasons.join(', ')}`}
                    >
                      posible: {pii.reasons[0]}
                    </span>
                  )}
                </td>
                <td className="py-2 pr-3">
                  {rule ? (
                    <RuleBadge rule={rule} domainName={rule.identityDomainId ? domainsById.get(rule.identityDomainId)?.name : undefined} />
                  ) : unassignedAndSensitive ? (
                    <span className="rounded-full bg-red-900/60 px-2 py-0.5 text-xs text-red-300">⚠ sin asignar</span>
                  ) : (
                    <span className="text-xs text-slate-600">sin asignar</span>
                  )}
                </td>
                <td className="py-2 pr-3 text-right">
                  {rule ? (
                    <button
                      type="button"
                      onClick={() => setEditingColumn(column.columnName)}
                      className="text-xs text-slate-400 hover:text-slate-200"
                    >
                      Ver
                    </button>
                  ) : isDraft ? (
                    <button
                      type="button"
                      onClick={() => setEditingColumn(column.columnName)}
                      className="rounded bg-sky-600 px-2 py-1 text-xs font-medium text-white hover:bg-sky-500"
                    >
                      Asignar
                    </button>
                  ) : (
                    <span className="text-xs text-slate-600">política no editable</span>
                  )}
                </td>
              </tr>
            );
          })}
        </tbody>
      </table>
    </div>
  );
}

function RuleBadge({ rule, domainName }: { rule: MaskingRuleSummary; domainName: string | undefined }) {
  if (rule.identityDomainId) {
    return (
      <span className="rounded-full bg-sky-950/60 px-2 py-0.5 text-xs text-sky-300">
        dominio: {domainName ?? rule.identityDomainId.slice(0, 8)}
      </span>
    );
  }

  const method = rule.method ? DB_STRING_TO_MASKING_METHOD[rule.method] : undefined;
  return (
    <span className="rounded-full bg-slate-800 px-2 py-0.5 text-xs text-slate-300">
      {method ? MASKING_METHOD_LABELS[method] : (rule.method ?? '—')}
    </span>
  );
}
