import type { ScoreContribution } from '../api/types';

const SIGNAL_LABELS: Record<string, string> = {
  name: 'Nombre',
  containment: 'Containment',
  coverage: 'Cobertura',
  cardinality: 'Cardinalidad',
  type: 'Tipo',
};

/** Barra de contribución ponderada al log-odds total. La escala (÷5) es arbitraria pero estable:
 * solo importa la magnitud relativa entre señales, no un valor absoluto "correcto". */
export function ScoreSignalRow({ contribution }: { contribution: ScoreContribution }) {
  const label = SIGNAL_LABELS[contribution.signal] ?? contribution.signal;
  const magnitude = Math.min(Math.abs(contribution.weightedLlr) / 5, 1);
  const positive = contribution.weightedLlr >= 0;

  return (
    <div className="rounded-md bg-slate-950/60 p-2">
      <div className="mb-1 flex items-center justify-between text-xs">
        <span className="font-medium text-slate-200">{label}</span>
        <span className={positive ? 'text-emerald-400' : 'text-red-400'}>
          {positive ? '+' : ''}
          {contribution.weightedLlr.toFixed(2)} log-odds
        </span>
      </div>
      <div className="h-1.5 w-full overflow-hidden rounded-full bg-slate-800">
        <div className={`h-full ${positive ? 'bg-emerald-500' : 'bg-red-500'}`} style={{ width: `${magnitude * 100}%` }} />
      </div>
      <p className="mt-1 text-xs leading-snug text-slate-500">
        LLR {contribution.llr.toFixed(2)} × peso {contribution.weight.toFixed(2)} — {contribution.rationale}
      </p>
    </div>
  );
}
