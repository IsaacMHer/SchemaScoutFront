import type { EdgeOrigin, HypothesisStatus } from '../api/types';

export interface RenderNodeTable {
  id: string;
  kind: 'table';
  schemaName: string;
  tableName: string;
  objectKind: string;
  rowCountEstimate: number | null;
  columnCount: number;
  matchesSearch: boolean;
}

export interface RenderNodeCluster {
  id: string;
  kind: 'cluster';
  schemaName: string;
  tableCount: number;
}

export type RenderNode = RenderNodeTable | RenderNodeCluster;

/**
 * Arista lista para el force-graph. Cuando agrega varias aristas reales (porque uno de los
 * extremos es un cluster colapsado), `count > 1` y los campos que solo tienen sentido para una
 * única relación (hypothesisId, constraintName, columnas) quedan en null/vacío — el clic en una
 * arista agregada expande el cluster en vez de abrir el panel de detalle.
 */
export interface RenderLink {
  source: string;
  target: string;
  origin: EdgeOrigin;
  count: number;
  compositeScore: number | null;
  status: HypothesisStatus | null;
  hypothesisId: string | null;
  constraintName: string | null;
  onDelete: string | null;
  onUpdate: string | null;
  childColumns: string[];
  parentColumns: string[];
}
