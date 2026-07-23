import { create } from 'zustand';
import type { HypothesisStatus } from '../api/types';
import type { RenderLink } from '../graph/types';

export type StatusFilter = 'all' | HypothesisStatus;

/**
 * Por encima de este número de tablas, los esquemas arrancan colapsados (§ frontend: usable con
 * 800 nodos). El umbral es por esquema, no global: un esquema chico se ve expandido de entrada
 * aunque el snapshot completo tenga cientos de tablas repartidas en muchos esquemas.
 */
const AUTO_COLLAPSE_TABLE_THRESHOLD = 15;

interface GraphState {
  searchQuery: string;
  collapsedSchemas: Set<string>;
  focusedNodeId: string | null;
  selectedHypothesisId: string | null;
  selectedDeclaredEdge: RenderLink | null;
  minScore: number;
  statusFilter: StatusFilter;
  showRejected: boolean;
  /** InferenceRunId resuelto por el backend en la última respuesta de schema-graph. */
  resolvedRunId: string | null;

  setSearchQuery: (query: string) => void;
  toggleSchemaCollapsed: (schema: string) => void;
  setSchemaCollapsed: (schema: string, collapsed: boolean) => void;
  initCollapsedSchemas: (schemaCounts: Array<{ schema: string; tableCount: number }>) => void;
  expandAll: () => void;
  collapseAll: (schemas: string[]) => void;
  setFocusedNode: (id: string | null) => void;
  selectHypothesis: (id: string | null) => void;
  selectDeclaredEdge: (edge: RenderLink | null) => void;
  setMinScore: (value: number) => void;
  setStatusFilter: (value: StatusFilter) => void;
  setShowRejected: (value: boolean) => void;
  setResolvedRunId: (id: string | null) => void;
}

export const useGraphStore = create<GraphState>((set) => ({
  searchQuery: '',
  collapsedSchemas: new Set(),
  focusedNodeId: null,
  selectedHypothesisId: null,
  selectedDeclaredEdge: null,
  minScore: 0,
  statusFilter: 'all',
  showRejected: false,
  resolvedRunId: null,

  setSearchQuery: (searchQuery) => set({ searchQuery }),

  toggleSchemaCollapsed: (schema) =>
    set((state) => {
      const next = new Set(state.collapsedSchemas);
      if (next.has(schema)) next.delete(schema);
      else next.add(schema);
      return { collapsedSchemas: next };
    }),

  setSchemaCollapsed: (schema, collapsed) =>
    set((state) => {
      const next = new Set(state.collapsedSchemas);
      if (collapsed) next.add(schema);
      else next.delete(schema);
      return { collapsedSchemas: next };
    }),

  initCollapsedSchemas: (schemaCounts) =>
    set(() => ({
      collapsedSchemas: new Set(
        schemaCounts.filter((s) => s.tableCount > AUTO_COLLAPSE_TABLE_THRESHOLD).map((s) => s.schema),
      ),
    })),

  expandAll: () => set({ collapsedSchemas: new Set() }),
  collapseAll: (schemas) => set({ collapsedSchemas: new Set(schemas) }),

  setFocusedNode: (focusedNodeId) => set({ focusedNodeId }),

  selectHypothesis: (selectedHypothesisId) => set({ selectedHypothesisId, selectedDeclaredEdge: null }),
  selectDeclaredEdge: (selectedDeclaredEdge) => set({ selectedDeclaredEdge, selectedHypothesisId: null }),

  setMinScore: (minScore) => set({ minScore }),
  setStatusFilter: (statusFilter) => set({ statusFilter }),
  setShowRejected: (showRejected) => set({ showRejected }),
  setResolvedRunId: (resolvedRunId) => set({ resolvedRunId }),
}));
