export type ConfidenceBucket = 'low' | 'medium' | 'high' | 'veryHigh';

/** Umbrales alineados con HypothesisClass del backend (Descartada/Sospechosa/Probable/Confirmada). */
export function confidenceBucket(score: number): ConfidenceBucket {
  if (score >= 0.9) return 'veryHigh';
  if (score >= 0.7) return 'high';
  if (score >= 0.4) return 'medium';
  return 'low';
}

export const CONFIDENCE_LABELS: Record<ConfidenceBucket, string> = {
  low: 'Baja (< 0.4)',
  medium: 'Media (0.4–0.7)',
  high: 'Alta (0.7–0.9)',
  veryHigh: 'Muy alta (≥ 0.9)',
};

export const CONFIDENCE_COLORS: Record<ConfidenceBucket, string> = {
  low: '#f87171',
  medium: '#fbbf24',
  high: '#60a5fa',
  veryHigh: '#34d399',
};

export const CONFIDENCE_WIDTHS: Record<ConfidenceBucket, number> = {
  low: 1,
  medium: 1.5,
  high: 2,
  veryHigh: 2.5,
};

export const DECLARED_COLOR = '#94a3b8';
export const DECLARED_WIDTH = 1.75;
export const REJECTED_COLOR = 'rgba(148, 163, 184, 0.35)';

/** Color determinístico por esquema (hash → hue), sin límite de paleta para N esquemas. */
export function schemaColor(schema: string): string {
  let hash = 0;
  for (let i = 0; i < schema.length; i += 1) {
    hash = (hash * 31 + schema.charCodeAt(i)) >>> 0;
  }
  const hue = hash % 360;
  return `hsl(${hue} 65% 58%)`;
}
