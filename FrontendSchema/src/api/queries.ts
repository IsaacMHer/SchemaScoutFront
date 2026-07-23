import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from './client';
import type { ColumnInfo, HypothesisEvidenceResponse, PagedResponse, SchemaGraphResponse, TableSummary } from './types';

/**
 * El grafo se trae completo UNA vez (metadatos, no filas — hasta ~800 tablas es JSON chico) y todo
 * el filtrado por score/estado/búsqueda ocurre client-side en buildRenderGraph. Mover un slider no
 * debe disparar un round-trip de red.
 */
export function useSchemaGraph(snapshotId: string, runId: string) {
  return useQuery({
    queryKey: ['schema-graph', snapshotId, runId],
    queryFn: () => {
      const query = runId ? `?runId=${encodeURIComponent(runId)}` : '';
      return api.get<SchemaGraphResponse>(`/api/snapshots/${snapshotId}/schema-graph${query}`);
    },
    enabled: Boolean(snapshotId),
    staleTime: 60_000,
  });
}

export function useHypothesisEvidence(hypothesisId: string | null) {
  return useQuery({
    queryKey: ['hypothesis-evidence', hypothesisId],
    queryFn: () => api.get<HypothesisEvidenceResponse>(`/api/relationships/${hypothesisId}/evidence`),
    enabled: Boolean(hypothesisId),
  });
}

interface ReviewHypothesisInput {
  hypothesisId: string;
  decision: 'confirm' | 'reject';
  note?: string;
}

export function useReviewHypothesis(runId: string | null) {
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: ({ hypothesisId, decision, note }: ReviewHypothesisInput) => {
      if (!runId) {
        throw new Error('No hay un InferenceRun resuelto todavía: esperá a que cargue el grafo.');
      }
      return api.post<void>(`/api/inference-runs/${runId}/hypotheses/${hypothesisId}/${decision}`, note ? { note } : undefined);
    },
    onSuccess: (_data, variables) => {
      queryClient.invalidateQueries({ queryKey: ['schema-graph'] });
      queryClient.invalidateQueries({ queryKey: ['hypothesis-evidence', variables.hypothesisId] });
    },
  });
}

/** pageSize alto a propósito: el picker de tablas filtra por esquema en la UI, no pagina en red. */
export function useSnapshotTables(snapshotId: string, schema?: string, search?: string) {
  return useQuery({
    queryKey: ['snapshot-tables', snapshotId, schema ?? '', search ?? ''],
    queryFn: () => {
      const params = new URLSearchParams({ pageSize: '500' });
      if (schema) params.set('schema', schema);
      if (search) params.set('search', search);
      return api.get<PagedResponse<TableSummary>>(`/api/snapshots/${snapshotId}/tables?${params.toString()}`);
    },
    enabled: Boolean(snapshotId),
    staleTime: 60_000,
  });
}

export function useSnapshotColumns(snapshotId: string, schema: string | null, table: string | null) {
  return useQuery({
    queryKey: ['snapshot-columns', snapshotId, schema, table],
    queryFn: () => api.get<ColumnInfo[]>(`/api/snapshots/${snapshotId}/tables/${schema}/${table}/columns`),
    enabled: Boolean(snapshotId && schema && table),
    staleTime: 60_000,
  });
}
