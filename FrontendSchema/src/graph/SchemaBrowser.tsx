import { useMemo } from 'react';
import { List, type RowComponentProps } from 'react-window';
import { useSchemaGraph } from '../api/queries';
import { useGraphStore } from '../store/graphStore';
import { useSettingsStore } from '../store/settingsStore';
import { schemaColor } from './confidence';
import type { SchemaGraphNode } from '../api/types';

interface SchemaGroup {
  schemaName: string;
  tables: SchemaGraphNode[];
}

type FlatRow =
  | { type: 'schema'; schemaName: string; tableCount: number }
  | { type: 'table'; schemaName: string; table: SchemaGraphNode };

interface RowProps {
  rows: FlatRow[];
  collapsedSchemas: Set<string>;
  focusedNodeId: string | null;
  toggleSchemaCollapsed: (schema: string) => void;
  setFocusedNode: (id: string) => void;
}

/**
 * Navegador de esquemas/tablas a la izquierda del grafo. Es la lista que sí puede tener cientos de
 * filas visibles simultáneamente (todos los esquemas expandidos con sus tablas) — por eso usa
 * react-window: solo se montan las filas dentro del viewport, no las ~800 posibles.
 */
export function SchemaBrowser() {
  const snapshotId = useSettingsStore((s) => s.snapshotId);
  const runId = useSettingsStore((s) => s.runId);
  const { data } = useSchemaGraph(snapshotId, runId);

  const search = useGraphStore((s) => s.searchQuery);
  const setSearchQuery = useGraphStore((s) => s.setSearchQuery);
  const collapsedSchemas = useGraphStore((s) => s.collapsedSchemas);
  const toggleSchemaCollapsed = useGraphStore((s) => s.toggleSchemaCollapsed);
  const focusedNodeId = useGraphStore((s) => s.focusedNodeId);
  const setFocusedNode = useGraphStore((s) => s.setFocusedNode);
  const expandAll = useGraphStore((s) => s.expandAll);
  const collapseAll = useGraphStore((s) => s.collapseAll);

  const searchLower = search.trim().toLowerCase();

  const groups = useMemo<SchemaGroup[]>(() => {
    if (!data) return [];
    const map = new Map<string, SchemaGraphNode[]>();
    for (const node of data.nodes) {
      const list = map.get(node.schemaName);
      if (list) list.push(node);
      else map.set(node.schemaName, [node]);
    }
    return Array.from(map.entries())
      .map(([schemaName, tables]) => ({
        schemaName,
        tables: tables
          .filter((t) => !searchLower || t.tableName.toLowerCase().includes(searchLower))
          .sort((a, b) => a.tableName.localeCompare(b.tableName)),
      }))
      .filter((group) => !searchLower || group.tables.length > 0)
      .sort((a, b) => a.schemaName.localeCompare(b.schemaName));
  }, [data, searchLower]);

  const rows = useMemo<FlatRow[]>(() => {
    const result: FlatRow[] = [];
    for (const group of groups) {
      result.push({ type: 'schema', schemaName: group.schemaName, tableCount: group.tables.length });
      if (!collapsedSchemas.has(group.schemaName) || searchLower) {
        for (const table of group.tables) {
          result.push({ type: 'table', schemaName: group.schemaName, table });
        }
      }
    }
    return result;
  }, [groups, collapsedSchemas, searchLower]);

  return (
    <div className="flex h-full flex-col bg-slate-900">
      <div className="border-b border-slate-800 p-3">
        <input
          type="text"
          value={search}
          onChange={(e) => setSearchQuery(e.target.value)}
          placeholder="Buscar tabla..."
          className="w-full rounded-md border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-sm text-slate-200 placeholder-slate-500 focus:border-sky-500 focus:outline-none"
        />
        <div className="mt-2 flex gap-2 text-xs">
          <button type="button" onClick={expandAll} className="rounded bg-slate-800 px-2 py-1 text-slate-300 hover:bg-slate-700">
            Expandir todo
          </button>
          <button
            type="button"
            onClick={() => collapseAll(groups.map((g) => g.schemaName))}
            className="rounded bg-slate-800 px-2 py-1 text-slate-300 hover:bg-slate-700"
          >
            Colapsar todo
          </button>
        </div>
      </div>
      <div className="min-h-0 flex-1">
        {rows.length > 0 && (
          <List
            rowComponent={Row}
            rowCount={rows.length}
            rowHeight={28}
            rowProps={{ rows, collapsedSchemas, focusedNodeId, toggleSchemaCollapsed, setFocusedNode }}
            style={{ height: '100%' }}
          />
        )}
      </div>
    </div>
  );
}

function Row({
  index,
  style,
  rows,
  collapsedSchemas,
  focusedNodeId,
  toggleSchemaCollapsed,
  setFocusedNode,
}: RowComponentProps<RowProps>) {
  const row = rows[index];

  if (row.type === 'schema') {
    const collapsed = collapsedSchemas.has(row.schemaName);
    return (
      <div style={style} className="flex items-center px-2">
        <button
          type="button"
          onClick={() => toggleSchemaCollapsed(row.schemaName)}
          className="flex w-full items-center gap-2 truncate rounded px-1.5 text-left text-sm font-medium text-slate-200 hover:bg-slate-800"
        >
          <span className="inline-block w-3 text-slate-500">{collapsed ? '▸' : '▾'}</span>
          <span className="h-2 w-2 shrink-0 rounded-full" style={{ backgroundColor: schemaColor(row.schemaName) }} />
          <span className="truncate">{row.schemaName}</span>
          <span className="text-xs text-slate-500">({row.tableCount})</span>
        </button>
      </div>
    );
  }

  const nodeId = `${row.schemaName}.${row.table.tableName}`;
  const isFocused = nodeId === focusedNodeId;

  return (
    <div style={style} className="px-2">
      <button
        type="button"
        onClick={() => setFocusedNode(nodeId)}
        title={row.table.tableName}
        className={`w-full truncate rounded px-2 py-0.5 pl-7 text-left text-xs hover:bg-slate-800 ${
          isFocused ? 'bg-slate-800 text-sky-300' : 'text-slate-400 hover:text-slate-100'
        }`}
      >
        {row.table.tableName}
        <span className="ml-1.5 text-slate-600">{row.table.columnCount} col.</span>
      </button>
    </div>
  );
}
