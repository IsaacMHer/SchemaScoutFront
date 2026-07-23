import type { HypothesisStatus, SchemaGraphEdge, SchemaGraphNode, SchemaGraphResponse } from '../api/types';
import type { RenderLink, RenderNode } from './types';

export interface BuildRenderGraphOptions {
  collapsedSchemas: Set<string>;
  search: string;
  minScore: number;
  statusFilter: 'all' | HypothesisStatus;
  showRejected: boolean;
}

export interface RenderGraphResult {
  nodes: RenderNode[];
  links: RenderLink[];
  renderedNodeCount: number;
  totalNodeCount: number;
}

function tableNodeId(schema: string, table: string): string {
  return `${schema}.${table}`;
}

function clusterNodeId(schema: string): string {
  return `cluster::${schema}`;
}

/**
 * Transforma el grafo crudo (todas las tablas + FKs declaradas ∪ hipótesis inferidas) en lo que
 * se le pasa al force-graph: esquemas colapsados se reducen a un nodo cluster, aristas cuyos dos
 * extremos caen dentro del mismo cluster se descartan (ya no aportan nada visible), y aristas que
 * apuntan a un mismo par de nodos se agregan en una sola (el detalle de una única relación real
 * solo sobrevive cuando `count === 1`). Es la palanca principal de rendimiento para 800 nodos: el
 * grafo NUNCA se le pasa entero al canvas si hay clusters colapsados.
 */
export function buildRenderGraph(data: SchemaGraphResponse, options: BuildRenderGraphOptions): RenderGraphResult {
  const { collapsedSchemas, search, minScore, statusFilter, showRejected } = options;
  const searchLower = search.trim().toLowerCase();

  const bySchema = new Map<string, SchemaGraphNode[]>();
  for (const node of data.nodes) {
    const list = bySchema.get(node.schemaName);
    if (list) list.push(node);
    else bySchema.set(node.schemaName, [node]);
  }

  const nodes: RenderNode[] = [];
  const nodeKeyOf = new Map<string, string>();

  for (const [schemaName, tables] of bySchema) {
    if (collapsedSchemas.has(schemaName)) {
      const id = clusterNodeId(schemaName);
      nodes.push({ id, kind: 'cluster', schemaName, tableCount: tables.length });
      for (const table of tables) {
        nodeKeyOf.set(`${schemaName}::${table.tableName}`, id);
      }
    } else {
      for (const table of tables) {
        const id = tableNodeId(schemaName, table.tableName);
        nodes.push({
          id,
          kind: 'table',
          schemaName,
          tableName: table.tableName,
          objectKind: table.objectKind,
          rowCountEstimate: table.rowCountEstimate,
          columnCount: table.columnCount,
          matchesSearch: searchLower.length > 0 && table.tableName.toLowerCase().includes(searchLower),
        });
        nodeKeyOf.set(`${schemaName}::${table.tableName}`, id);
      }
    }
  }

  const aggregated = new Map<string, RenderLink>();

  const passesEdgeFilters = (edge: SchemaGraphEdge): boolean => {
    if (edge.origin !== 'inferred') return true;
    if (!showRejected && edge.status === 'rejected') return false;
    if (statusFilter !== 'all' && edge.status !== statusFilter) return false;
    if ((edge.compositeScore ?? 0) < minScore) return false;
    return true;
  };

  for (const edge of data.edges) {
    if (!passesEdgeFilters(edge)) continue;

    const sourceId = nodeKeyOf.get(`${edge.childSchema}::${edge.childTable}`);
    const targetId = nodeKeyOf.get(`${edge.parentSchema}::${edge.parentTable}`);
    if (!sourceId || !targetId || sourceId === targetId) continue;

    const key = `${sourceId}->${targetId}->${edge.origin}`;
    const existing = aggregated.get(key);
    if (existing) {
      existing.count += 1;
      existing.hypothesisId = null;
      existing.constraintName = null;
      existing.childColumns = [];
      existing.parentColumns = [];
      existing.status = null;
      if (edge.compositeScore != null) {
        existing.compositeScore = Math.max(existing.compositeScore ?? 0, edge.compositeScore);
      }
    } else {
      aggregated.set(key, {
        source: sourceId,
        target: targetId,
        origin: edge.origin,
        count: 1,
        compositeScore: edge.compositeScore,
        status: edge.status,
        hypothesisId: edge.origin === 'inferred' ? edge.id : null,
        constraintName: edge.origin === 'declared' ? edge.constraintName : null,
        onDelete: edge.onDelete,
        onUpdate: edge.onUpdate,
        childColumns: edge.childColumns,
        parentColumns: edge.parentColumns,
      });
    }
  }

  return {
    nodes,
    links: Array.from(aggregated.values()),
    renderedNodeCount: nodes.length,
    totalNodeCount: data.nodes.length,
  };
}
