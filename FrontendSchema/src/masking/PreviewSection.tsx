import { useState } from 'react';
import { usePreviewMasking } from './api';
import type { MaskingMethod } from './types';

interface PreviewSectionProps {
  policyId: string;
  normalizedType: string;
  identityDomainId: string | null;
  method: MaskingMethod | null;
}

/**
 * El analista tipea sus propios valores de ejemplo (nunca datos reales del cliente) y el backend
 * los corre por el pipeline real de enmascarado (misma clave que un run real) — el resultado es
 * exactamente el que produciría un run real para ese valor canónico, no una aproximación.
 */
export function PreviewSection({ policyId, normalizedType, identityDomainId, method }: PreviewSectionProps) {
  const [rawSamples, setRawSamples] = useState('');
  const preview = usePreviewMasking(policyId);

  const canPreview = Boolean(identityDomainId || method);

  const handlePreview = () => {
    const sampleValues = rawSamples
      .split('\n')
      .map((v) => v.trim())
      .filter(Boolean)
      .slice(0, 20);
    if (sampleValues.length === 0) return;

    preview.mutate({ identityDomainId, method, normalizedType, sampleValues });
  };

  return (
    <div className="space-y-2 rounded-md border border-slate-800 bg-slate-950 p-3">
      <h3 className="text-xs font-semibold uppercase tracking-wide text-slate-500">
        Vista previa sobre valores de ejemplo
      </h3>
      <p className="text-xs text-slate-500">
        Escribí valores de ejemplo (uno por línea, nunca datos reales del cliente) — hasta 20.
      </p>
      <textarea
        value={rawSamples}
        onChange={(e) => setRawSamples(e.target.value)}
        placeholder={'juan.perez@example.com\nmaria.gomez@example.com'}
        rows={4}
        className="w-full rounded border border-slate-700 bg-slate-900 px-2 py-1.5 text-sm text-slate-200 placeholder-slate-600 focus:border-sky-500 focus:outline-none"
      />
      <button
        type="button"
        disabled={!canPreview || preview.isPending || !rawSamples.trim()}
        onClick={handlePreview}
        className="rounded bg-slate-700 px-3 py-1.5 text-xs font-medium text-white hover:bg-slate-600 disabled:cursor-not-allowed disabled:opacity-50"
      >
        {preview.isPending ? 'Enmascarando...' : 'Previsualizar'}
      </button>

      {preview.isError && <p className="text-xs text-red-400">{(preview.error as Error).message}</p>}

      {preview.data && (
        <div className="space-y-1 pt-1">
          {preview.data.samples.map((sample, index) => (
            <div key={index} className="flex items-center gap-2 rounded bg-slate-900 px-2 py-1 text-xs">
              <span className="min-w-0 flex-1 truncate text-slate-400" title={sample.sampleValue}>
                {sample.sampleValue}
              </span>
              <span className="shrink-0 text-slate-600">→</span>
              {sample.maskedValue !== null ? (
                <span className="min-w-0 flex-1 truncate font-medium text-emerald-300" title={sample.maskedValue}>
                  {sample.maskedValue}
                </span>
              ) : (
                <span className="min-w-0 flex-1 truncate text-red-400" title={sample.error ?? undefined}>
                  {sample.error}
                </span>
              )}
            </div>
          ))}
        </div>
      )}
    </div>
  );
}
