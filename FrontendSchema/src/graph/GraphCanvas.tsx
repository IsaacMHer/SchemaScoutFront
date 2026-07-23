import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import ForceGraph2D, { type ForceGraphMethods, type NodeObject } from 'react-force-graph-2d';
import { useSchemaGraph } from '../api/queries';
import { useGraphStore } from '../store/graphStore';
import { useSettingsStore } from '../store/settingsStore';
import { buildRenderGraph } from './buildRenderGraph';
import {
  CONFIDENCE_COLORS,
  CONFIDENCE_WIDTHS,
  DECLARED_COLOR,
  DECLARED_WIDTH,
  REJECTED_COLOR,
  confidenceBucket,
  schemaColor,
} from './confidence';
import type { RenderLink, RenderNode } from './types';

/** Por debajo de este zoom no se dibujan etiquetas de tabla: a 800 nodos, 800 strings por frame
 * es el costo real que hay que evitar (§ frontend: prioriza el rendimiento del render). */
const LABEL_ZOOM_THRESHOLD = 3.2;

function endpointId(endpoint: string | RenderNode): string {
  return typeof endpoint === 'string' ? endpoint : endpoint.id;
}

export function GraphCanvas() {
  const snapshotId = useSettingsStore((s) => s.snapshotId);
  const runId = useSettingsStore((s) => s.runId);
  const { data, isLoading, isError, error } = useSchemaGraph(snapshotId, runId);

  const collapsedSchemas = useGraphStore((s) => s.collapsedSchemas);
  const search = useGraphStore((s) => s.searchQuery);
  const minScore = useGraphStore((s) => s.minScore);
  const statusFilter = useGraphStore((s) => s.statusFilter);
  const showRejected = useGraphStore((s) => s.showRejected);
  const focusedNodeId = useGraphStore((s) => s.focusedNodeId);
  const toggleSchemaCollapsed = useGraphStore((s) => s.toggleSchemaCollapsed);
  const setSchemaCollapsed = useGraphStore((s) => s.setSchemaCollapsed);
  const initCollapsedSchemas = useGraphStore((s) => s.initCollapsedSchemas);
  const selectHypothesis = useGraphStore((s) => s.selectHypothesis);
  const selectDeclaredEdge = useGraphStore((s) => s.selectDeclaredEdge);
  const setResolvedRunId = useGraphStore((s) => s.setResolvedRunId);

  const initializedForSnapshot = useRef<string | null>(null);
  useEffect(() => {
    if (!data || initializedForSnapshot.current === snapshotId) return;
    initializedForSnapshot.current = snapshotId;
    const counts = new Map<string, number>();
    for (const node of data.nodes) counts.set(node.schemaName, (counts.get(node.schemaName) ?? 0) + 1);
    initCollapsedSchemas(Array.from(counts, ([schema, tableCount]) => ({ schema, tableCount })));
  }, [data, snapshotId, initCollapsedSchemas]);

  useEffect(() => {
    setResolvedRunId(data?.inferenceRunId ?? null);
  }, [data?.inferenceRunId, setResolvedRunId]);

  const { nodes, links, renderedNodeCount, totalNodeCount } = useMemo(() => {
    if (!data) return { nodes: [], links: [], renderedNodeCount: 0, totalNodeCount: 0 };
    return buildRenderGraph(data, { collapsedSchemas, search, minScore, statusFilter, showRejected });
  }, [data, collapsedSchemas, search, minScore, statusFilter, showRejected]);

  const containerRef = useRef<HTMLDivElement>(null);
  const [size, setSize] = useState({ width: 800, height: 600 });
  useEffect(() => {
    const el = containerRef.current;
    if (!el) return;
    const observer = new ResizeObserver((entries) => {
      const entry = entries[0];
      if (entry) setSize({ width: entry.contentRect.width, height: entry.contentRect.height });
    });
    observer.observe(el);
    return () => observer.disconnect();
  }, []);

  const fgRef = useRef<ForceGraphMethods<RenderNode, RenderLink> | undefined>(undefined);

  useEffect(() => {
    if (!focusedNodeId) return;
    const frame = requestAnimationFrame(() => {
      fgRef.current?.zoomToFit(500, 160, (n) => (n as unknown as RenderNode).id === focusedNodeId);
    });
    return () => cancelAnimationFrame(frame);
  }, [focusedNodeId, nodes]);

  const handleNodeClick = useCallback(
    (node: NodeObject<RenderNode>) => {
      if (node.kind === 'cluster') {
        toggleSchemaCollapsed(node.schemaName);
      }
    },
    [toggleSchemaCollapsed],
  );

  const handleLinkClick = useCallback(
    (link: RenderLink) => {
      if (link.count === 1 && link.origin === 'inferred' && link.hypothesisId) {
        selectHypothesis(link.hypothesisId);
        return;
      }
      if (link.count === 1 && link.origin === 'declared') {
        selectDeclaredEdge(link);
        return;
      }
      // Arista agregada (uno de los extremos es un cluster colapsado): expandir para poder
      // seleccionar la relación real en vez de intentar abrir un panel sin un id único.
      for (const endpoint of [link.source, link.target]) {
        const id = endpointId(endpoint);
        if (id.startsWith('cluster::')) setSchemaCollapsed(id.slice('cluster::'.length), false);
      }
    },
    [selectHypothesis, selectDeclaredEdge, setSchemaCollapsed],
  );

  if (!snapshotId) {
    return <EmptyState message="Configura un Snapshot ID en la barra superior para cargar el grafo." />;
  }
  if (isLoading) {
    return <EmptyState message="Cargando grafo..." />;
  }
  if (isError) {
    return <EmptyState message={`Error al cargar el grafo: ${(error as Error).message}`} tone="error" />;
  }

  return (
    <div ref={containerRef} className="relative h-full w-full bg-slate-950">
      <div className="pointer-events-none absolute left-3 top-3 z-10 rounded-md bg-slate-900/80 px-3 py-1.5 text-xs text-slate-300 backdrop-blur">
        {renderedNodeCount} nodos renderizados de {totalNodeCount} · {links.length} aristas
      </div>
      <ForceGraph2D<RenderNode, RenderLink>
        ref={fgRef}
        width={size.width}
        height={size.height}
        graphData={{ nodes, links }}
        nodeId="id"
        nodeRelSize={4}
        nodeVal={(n) => Math.max(1, n.kind === 'cluster' ? n.tableCount : n.columnCount)}
        nodeColor={(n) => schemaColor(n.schemaName)}
        nodeLabel={(n) =>
          n.kind === 'cluster'
            ? `${n.schemaName} — ${n.tableCount} tablas (clic para expandir)`
            : `${n.schemaName}.${n.tableName} — ${n.columnCount} columnas` +
              (n.rowCountEstimate != null ? ` · ~${n.rowCountEstimate.toLocaleString()} filas` : '')
        }
        nodeCanvasObjectMode={() => 'after'}
        nodeCanvasObject={(node, ctx, globalScale) => {
          const n = node as RenderNode & { x?: number; y?: number };
          if (n.x == null || n.y == null) return;

          const magnitude = n.kind === 'cluster' ? n.tableCount : n.columnCount;
          const baseRadius = (Math.sqrt(Math.max(1, magnitude)) * 4) / globalScale;
          const isFocused = n.id === focusedNodeId;

          if (n.kind === 'cluster') {
            ctx.beginPath();
            ctx.arc(n.x, n.y, baseRadius + 3 / globalScale, 0, 2 * Math.PI);
            ctx.strokeStyle = '#e2e8f0';
            ctx.lineWidth = 1.5 / globalScale;
            ctx.stroke();
          }

          if (n.kind === 'table' && n.matchesSearch) {
            ctx.beginPath();
            ctx.arc(n.x, n.y, baseRadius + 3 / globalScale, 0, 2 * Math.PI);
            ctx.strokeStyle = '#38bdf8';
            ctx.lineWidth = 2 / globalScale;
            ctx.stroke();
          }

          if (isFocused) {
            ctx.beginPath();
            ctx.arc(n.x, n.y, baseRadius + 6 / globalScale, 0, 2 * Math.PI);
            ctx.strokeStyle = '#facc15';
            ctx.lineWidth = 2 / globalScale;
            ctx.stroke();
          }

          const shouldLabel = n.kind === 'cluster' || globalScale > LABEL_ZOOM_THRESHOLD || isFocused || (n.kind === 'table' && n.matchesSearch);
          if (!shouldLabel) return;

          const label = n.kind === 'cluster' ? `${n.schemaName} (${n.tableCount})` : n.tableName;
          const fontSize = 12 / globalScale;
          ctx.font = `${n.kind === 'cluster' ? 'bold ' : ''}${fontSize}px sans-serif`;
          ctx.textAlign = 'center';
          ctx.textBaseline = 'top';
          ctx.fillStyle = 'rgba(226, 232, 240, 0.95)';
          ctx.fillText(label, n.x, n.y + baseRadius + 4 / globalScale);
        }}
        linkColor={(l) => linkColor(l as RenderLink)}
        linkWidth={(l) => linkWidth(l as RenderLink)}
        linkLineDash={(l) => linkDash(l as RenderLink)}
        linkDirectionalArrowLength={3.5}
        linkDirectionalArrowRelPos={1}
        linkLabel={(l) => linkTooltip(l as RenderLink)}
        onNodeClick={handleNodeClick}
        onLinkClick={handleLinkClick}
        onBackgroundClick={() => {
          selectHypothesis(null);
          selectDeclaredEdge(null);
        }}
        cooldownTicks={120}
        d3AlphaDecay={0.045}
        d3VelocityDecay={0.35}
        warmupTicks={0}
        backgroundColor="#020617"
      />
    </div>
  );
}

function linkColor(link: RenderLink): string {
  if (link.origin === 'declared') return DECLARED_COLOR;
  if (link.status === 'rejected') return REJECTED_COLOR;
  return CONFIDENCE_COLORS[confidenceBucket(link.compositeScore ?? 0)];
}

function linkWidth(link: RenderLink): number {
  if (link.origin === 'declared') return DECLARED_WIDTH * Math.min(1 + Math.log2(link.count), 3);
  return CONFIDENCE_WIDTHS[confidenceBucket(link.compositeScore ?? 0)] * Math.min(1 + Math.log2(link.count), 3);
}

function linkDash(link: RenderLink): number[] | null {
  if (link.origin === 'declared') return null;
  if (link.status === 'confirmed') return null;
  return [4, 2];
}

function linkTooltip(link: RenderLink): string {
  if (link.count > 1) {
    return `${link.count} relaciones ${link.origin === 'declared' ? 'declaradas' : 'inferidas'} agregadas (clic para expandir)`;
  }
  if (link.origin === 'declared') {
    return `FK declarada${link.constraintName ? ` "${link.constraintName}"` : ''}: ${link.childColumns.join(', ')} → ${link.parentColumns.join(', ')}`;
  }
  const score = link.compositeScore != null ? link.compositeScore.toFixed(2) : '?';
  return `Inferida (score ${score}, ${link.status}): ${link.childColumns.join(', ')} → ${link.parentColumns.join(', ')}`;
}

function EmptyState({ message, tone = 'default' }: { message: string; tone?: 'default' | 'error' }) {
  return (
    <div className="flex h-full w-full items-center justify-center bg-slate-950">
      <p className={`max-w-md px-6 text-center text-sm ${tone === 'error' ? 'text-red-400' : 'text-slate-400'}`}>{message}</p>
    </div>
  );
}
