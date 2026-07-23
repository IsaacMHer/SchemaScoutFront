import { useMemo, useState } from 'react';
import { useSnapshotTables } from '../api/queries';
import { useMaskingStore } from './store';
import type { TableSummary } from '../api/types';

export function TableList({ snapshotId }: { snapshotId: string }) {
  const { data, isLoading } = useSnapshotTables(snapshotId);
  const selectedSchema = useMaskingStore((s) => s.selectedSchema);
  const selectedTable = useMaskingStore((s) => s.selectedTable);
  const selectTable = useMaskingStore((s) => s.selectTable);

  const [search, setSearch] = useState('');
  const [collapsed, setCollapsed] = useState<Set<string>>(new Set());

  const groups = useMemo(() => {
    const searchLower = search.trim().toLowerCase();
    const map = new Map<string, TableSummary[]>();
    for (const table of data?.items ?? []) {
      if (searchLower && !table.tableName.toLowerCase().includes(searchLower)) continue;
      const list = map.get(table.schemaName);
      if (list) list.push(table);
      else map.set(table.schemaName, [table]);
    }
    return Array.from(map.entries())
      .map(([schema, tables]) => ({ schema, tables: tables.sort((a, b) => a.tableName.localeCompare(b.tableName)) }))
      .sort((a, b) => a.schema.localeCompare(b.schema));
  }, [data, search]);

  return (
    <div className="flex h-full flex-col">
      <div className="border-b border-slate-800 p-3">
        <h2 className="mb-2 text-xs font-semibold uppercase tracking-wide text-slate-500">Tablas</h2>
        <input
          type="text"
          value={search}
          onChange={(e) => setSearch(e.target.value)}
          placeholder="Buscar tabla..."
          className="w-full rounded-md border border-slate-700 bg-slate-950 px-2 py-1 text-sm text-slate-200 placeholder-slate-600 focus:border-sky-500 focus:outline-none"
        />
      </div>

      <div className="min-h-0 flex-1 overflow-y-auto p-2">
        {isLoading && <p className="p-2 text-xs text-slate-500">Cargando tablas...</p>}
        {groups.map((group) => {
          const isCollapsed = collapsed.has(group.schema);
          return (
            <div key={group.schema} className="mb-1">
              <button
                type="button"
                onClick={() =>
                  setCollapsed((prev) => {
                    const next = new Set(prev);
                    if (next.has(group.schema)) next.delete(group.schema);
                    else next.add(group.schema);
                    return next;
                  })
                }
                className="flex w-full items-center gap-2 rounded px-1.5 py-1 text-left text-sm font-medium text-slate-300 hover:bg-slate-800"
              >
                <span className="w-3 text-slate-500">{isCollapsed ? '▸' : '▾'}</span>
                <span className="truncate">{group.schema}</span>
                <span className="text-xs text-slate-500">({group.tables.length})</span>
              </button>
              {!isCollapsed &&
                group.tables.map((table) => {
                  const active = selectedSchema === group.schema && selectedTable === table.tableName;
                  return (
                    <button
                      key={table.id}
                      type="button"
                      onClick={() => selectTable(group.schema, table.tableName)}
                      className={`ml-4 flex w-[calc(100%-1rem)] items-center justify-between truncate rounded px-2 py-1 text-left text-xs ${
                        active ? 'bg-sky-950/60 text-sky-300' : 'text-slate-400 hover:bg-slate-800 hover:text-slate-100'
                      }`}
                    >
                      <span className="truncate">{table.tableName}</span>
                      <span className="ml-1.5 shrink-0 text-slate-600">{table.columnCount}</span>
                    </button>
                  );
                })}
            </div>
          );
        })}
      </div>
    </div>
  );
}
