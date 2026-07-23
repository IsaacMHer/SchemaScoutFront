import type { ReactNode } from 'react';
import { useHypothesisEvidence, useReviewHypothesis } from '../api/queries';
import { useGraphStore } from '../store/graphStore';
import type { HypothesisStatus } from '../api/types';
import type { RenderLink } from '../graph/types';
import { ScoreSignalRow } from './ScoreSignalRow';

export function HypothesisPanel() {
  const selectedHypothesisId = useGraphStore((s) => s.selectedHypothesisId);
  const selectedDeclaredEdge = useGraphStore((s) => s.selectedDeclaredEdge);
  const selectHypothesis = useGraphStore((s) => s.selectHypothesis);
  const selectDeclaredEdge = useGraphStore((s) => s.selectDeclaredEdge);
  const resolvedRunId = useGraphStore((s) => s.resolvedRunId);

  if (selectedDeclaredEdge) {
    return <DeclaredEdgePanel edge={selectedDeclaredEdge} onClose={() => selectDeclaredEdge(null)} />;
  }

  if (!selectedHypothesisId) {
    return (
      <div className="flex h-full w-full items-center justify-center p-6 text-center text-sm text-slate-500">
        Selecciona una relación en el grafo para ver su detalle. Las inferidas muestran el
        desglose de evidencia y permiten aceptar o rechazar.
      </div>
    );
  }

  return (
    <HypothesisDetail
      hypothesisId={selectedHypothesisId}
      runId={resolvedRunId}
      onClose={() => selectHypothesis(null)}
    />
  );
}

function HypothesisDetail({
  hypothesisId,
  runId,
  onClose,
}: {
  hypothesisId: string;
  runId: string | null;
  onClose: () => void;
}) {
  const { data, isLoading, isError } = useHypothesisEvidence(hypothesisId);
  const review = useReviewHypothesis(runId);

  if (isLoading) {
    return (
      <PanelShell onClose={onClose}>
        <p className="p-4 text-sm text-slate-400">Cargando evidencia...</p>
      </PanelShell>
    );
  }

  if (isError || !data) {
    return (
      <PanelShell onClose={onClose}>
        <p className="p-4 text-sm text-red-400">No se pudo cargar la evidencia de esta relación.</p>
      </PanelShell>
    );
  }

  const canReview = data.status === 'proposed';

  return (
    <PanelShell onClose={onClose} title={`${data.childSchema}.${data.childTable} → ${data.parentSchema}.${data.parentTable}`}>
      <div className="space-y-4 overflow-y-auto p-4 text-sm">
        <div className="flex flex-wrap items-center gap-2">
          <span className="rounded-full bg-slate-800 px-2 py-0.5 text-xs font-medium text-slate-200">
            score {data.compositeScore.toFixed(2)}
          </span>
          <span className="rounded-full bg-slate-800 px-2 py-0.5 text-xs text-slate-300">{data.class}</span>
          <StatusBadge status={data.status} />
          {data.verificationPassed && (
            <span className="rounded-full bg-emerald-900/60 px-2 py-0.5 text-xs text-emerald-300">verificada</span>
          )}
        </div>

        {data.classCapReason && <Notice>Tope de clase: {data.classCapReason}</Notice>}
        {data.lowPowerReason && <Notice>Evidencia de baja potencia: {data.lowPowerReason}</Notice>}

        <Field label="Columnas">
          {data.childColumns.join(', ')} <span className="text-slate-600">→</span> {data.parentColumns.join(', ')}
        </Field>

        <div>
          <SectionTitle>Desglose del score (base {data.breakdown.baseLogOdds.toFixed(2)} log-odds)</SectionTitle>
          <div className="space-y-2">
            {data.breakdown.contributions.map((c) => (
              <ScoreSignalRow key={c.signal} contribution={c} />
            ))}
          </div>
        </div>

        <EvidenceSection title="Similitud de nombres">
          <EvidenceRow label="Similitud" value={data.name.similarity.toFixed(2)} />
          <EvidenceRow label="Normalizado" value={`${data.name.childNormalized} / ${data.name.parentNormalized}`} />
          <EvidenceRow label="Rationale" value={data.name.rationale} />
        </EvidenceSection>

        <EvidenceSection title="Compatibilidad de tipos">
          <EvidenceRow label="Tipos" value={`${data.type.childType} → ${data.type.parentType}`} />
          <EvidenceRow label="Compatible" value={data.type.compatible ? 'sí' : 'no'} />
          {data.type.lossy && <EvidenceRow label="Con pérdida" value="sí" />}
          <EvidenceRow label="Rationale" value={data.type.rationale} />
        </EvidenceSection>

        <EvidenceSection title="Cardinalidad">
          <EvidenceRow
            label="Distintos (hijo / padre)"
            value={`${data.cardinality.childDistinct.toLocaleString()} / ${data.cardinality.parentDistinct.toLocaleString()}`}
          />
          <EvidenceRow label="Encaja" value={data.cardinality.sizeFits ? 'sí' : 'no'} />
          <EvidenceRow label="Rationale" value={data.cardinality.rationale} />
        </EvidenceSection>

        {data.values && (
          <EvidenceSection title="Superposición de valores">
            <EvidenceRow
              label="Containment"
              value={`${(data.values.containmentPoint * 100).toFixed(1)}% [${(data.values.containmentLow * 100).toFixed(1)}–${(
                data.values.containmentUp * 100
              ).toFixed(1)}%]`}
            />
            <EvidenceRow label="Cobertura" value={`${(data.values.coverage * 100).toFixed(1)}%`} />
            <EvidenceRow label="Jaccard (informativo)" value={data.values.jaccard.toFixed(3)} />
            <EvidenceRow
              label="Muestra"
              value={`${data.values.provenance.tier} · ${data.values.provenance.rowsRead.toLocaleString()} filas${
                data.values.provenance.lowPower ? ' · baja potencia' : ''
              }`}
            />
            <EvidenceRow label="Rationale" value={data.values.rationale} />
          </EvidenceSection>
        )}
      </div>

      {canReview && (
        <div className="border-t border-slate-800 p-3">
          {review.isError && <p className="mb-2 text-xs text-red-400">{(review.error as Error).message}</p>}
          {!runId && <p className="mb-2 text-xs text-amber-400">Todavía no se resolvió el InferenceRun; esperá a que cargue el grafo.</p>}
          <div className="flex gap-2">
            <button
              type="button"
              disabled={review.isPending || !runId}
              onClick={() => review.mutate({ hypothesisId, decision: 'confirm' })}
              className="flex-1 rounded-md bg-emerald-600 px-3 py-2 text-sm font-medium text-white transition hover:bg-emerald-500 disabled:cursor-not-allowed disabled:opacity-50"
            >
              Aceptar
            </button>
            <button
              type="button"
              disabled={review.isPending || !runId}
              onClick={() => review.mutate({ hypothesisId, decision: 'reject' })}
              className="flex-1 rounded-md bg-red-600/90 px-3 py-2 text-sm font-medium text-white transition hover:bg-red-500 disabled:cursor-not-allowed disabled:opacity-50"
            >
              Rechazar
            </button>
          </div>
        </div>
      )}
    </PanelShell>
  );
}

function DeclaredEdgePanel({ edge, onClose }: { edge: RenderLink; onClose: () => void }) {
  return (
    <PanelShell onClose={onClose} title="Foreign key declarada">
      <div className="space-y-3 p-4 text-sm">
        {edge.constraintName && <Field label="Constraint">{edge.constraintName}</Field>}
        <Field label="Columnas">
          {edge.childColumns.join(', ') || '—'} <span className="text-slate-600">→</span> {edge.parentColumns.join(', ') || '—'}
        </Field>
        {edge.onDelete && <Field label="ON DELETE">{edge.onDelete}</Field>}
        {edge.onUpdate && <Field label="ON UPDATE">{edge.onUpdate}</Field>}
        <p className="pt-2 text-xs text-slate-500">
          Es una FK real ya declarada en el motor de origen: no requiere revisión humana.
        </p>
      </div>
    </PanelShell>
  );
}

function PanelShell({ children, onClose, title }: { children: ReactNode; onClose: () => void; title?: string }) {
  return (
    <div className="flex h-full flex-col">
      <div className="flex items-center justify-between border-b border-slate-800 px-4 py-3">
        <h2 className="truncate text-sm font-semibold text-slate-100">{title ?? 'Detalle'}</h2>
        <button type="button" onClick={onClose} className="text-slate-500 hover:text-slate-200" aria-label="Cerrar panel">
          ✕
        </button>
      </div>
      <div className="min-h-0 flex-1 overflow-y-auto">{children}</div>
    </div>
  );
}

function SectionTitle({ children }: { children: ReactNode }) {
  return <h3 className="mb-2 text-xs font-semibold uppercase tracking-wide text-slate-500">{children}</h3>;
}

function EvidenceSection({ title, children }: { title: string; children: ReactNode }) {
  return (
    <div>
      <SectionTitle>{title}</SectionTitle>
      <div className="space-y-1 rounded-md bg-slate-900/60 p-2.5">{children}</div>
    </div>
  );
}

function EvidenceRow({ label, value }: { label: string; value: string }) {
  return (
    <p className="text-xs leading-snug text-slate-400">
      <span className="text-slate-500">{label}:</span> <span className="text-slate-300">{value}</span>
    </p>
  );
}

function Field({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div>
      <SectionTitle>{label}</SectionTitle>
      <p className="text-slate-300">{children}</p>
    </div>
  );
}

function Notice({ children }: { children: ReactNode }) {
  return <p className="rounded-md bg-amber-950/40 p-2 text-xs text-amber-300">{children}</p>;
}

function StatusBadge({ status }: { status: HypothesisStatus }) {
  const tone =
    status === 'confirmed'
      ? 'bg-emerald-900/60 text-emerald-300'
      : status === 'rejected'
        ? 'bg-red-900/60 text-red-300'
        : 'bg-amber-900/50 text-amber-300';
  return <span className={`rounded-full px-2 py-0.5 text-xs ${tone}`}>{status}</span>;
}
