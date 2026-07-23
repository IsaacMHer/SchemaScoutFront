import { useSettingsStore } from '../store/settingsStore';
import { useMaskingStore } from './store';
import { PolicyPicker } from './PolicyPicker';
import { TableList } from './TableList';
import { ColumnTable } from './ColumnTable';
import { RuleAssignmentPanel } from './RuleAssignmentPanel';

export function MaskingPolicyView() {
  const dataSourceId = useSettingsStore((s) => s.dataSourceId);
  const snapshotId = useSettingsStore((s) => s.snapshotId);
  const selectedPolicyId = useMaskingStore((s) => s.selectedPolicyId);

  if (!dataSourceId || !snapshotId) {
    return (
      <div className="flex h-full w-full items-center justify-center bg-slate-950 p-6 text-center text-sm text-slate-400">
        Configura Data source y Snapshot en la barra superior para gestionar políticas de enmascarado.
      </div>
    );
  }

  return (
    <div className="flex min-h-0 flex-1">
      <aside className="flex w-72 shrink-0 flex-col border-r border-slate-800 bg-slate-900">
        <PolicyPicker dataSourceId={dataSourceId} />
        <div className="min-h-0 flex-1 border-t border-slate-800">
          <TableList snapshotId={snapshotId} />
        </div>
      </aside>

      <main className="min-w-0 flex-1 overflow-y-auto bg-slate-950">
        {selectedPolicyId ? (
          <ColumnTable snapshotId={snapshotId} policyId={selectedPolicyId} />
        ) : (
          <div className="flex h-full items-center justify-center p-6 text-center text-sm text-slate-500">
            Elegí o creá una política de enmascarado para empezar a asignar reglas.
          </div>
        )}
      </main>

      <aside className="w-[26rem] shrink-0 border-l border-slate-800 bg-slate-900">
        {selectedPolicyId ? (
          <RuleAssignmentPanel snapshotId={snapshotId} policyId={selectedPolicyId} />
        ) : (
          <div className="flex h-full items-center justify-center p-6 text-center text-sm text-slate-500">
            El panel de asignación y vista previa aparece acá al elegir una columna.
          </div>
        )}
      </aside>
    </div>
  );
}
