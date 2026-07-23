import { useState } from 'react';
import { useAddIdentityDomain } from './api';
import {
  IDENTITY_DOMAIN_METHODS,
  MASKING_METHOD_LABELS,
  NO_CANONICALIZATION,
  emptyValueDomainDescriptor,
  type CanonicalizationRules,
  type MaskingMethod,
  type ValueDomainDescriptor,
  type ValueDomainKind,
} from './types';

/** Kind(s) que cada método de Identity Domain realmente soporta (evita combos que fallarían en Supports() al enmascarar). */
const KIND_OPTIONS_BY_METHOD: Record<MaskingMethod, ValueDomainKind[]> = {
  FpeNumeric: ['NumericString'],
  FpeAlphanumeric: ['FixedAlphabet'],
  DomainPermutation: ['Catalog'],
  DeterministicToken: ['FreeText', 'NumericString', 'FixedAlphabet'],
  Redact: ['FreeText'],
  DictionarySubstitution: ['FreeText'],
  BoundedPerturbation: ['Decimal'],
  DateShift: ['DateRange'],
  CompositeFormat: ['Composite'],
  Passthrough: ['FreeText'],
};

async function sha256Hex(text: string): Promise<string> {
  const bytes = new TextEncoder().encode(text);
  const digest = await crypto.subtle.digest('SHA-256', bytes);
  return Array.from(new Uint8Array(digest))
    .map((b) => b.toString(16).padStart(2, '0'))
    .join('');
}

function slugify(text: string): string {
  return (
    text
      .toLowerCase()
      .normalize('NFD')
      .replace(/\p{Diacritic}/gu, '')
      .replace(/[^a-z0-9]+/g, '-')
      .replace(/(^-|-$)/g, '') || 'catalog'
  );
}

export function IdentityDomainForm({ policyId, onCreated }: { policyId: string; onCreated: (domainId: string) => void }) {
  const [name, setName] = useState('');
  const [method, setMethod] = useState<MaskingMethod>('FpeNumeric');
  const [kind, setKind] = useState<ValueDomainKind>('NumericString');
  const [length, setLength] = useState(10);
  const [alphabet, setAlphabet] = useState('ABCDEFGHIJKLMNOPQRSTUVWXYZ');
  const [catalogText, setCatalogText] = useState('');
  const [canonicalization, setCanonicalization] = useState<CanonicalizationRules>(NO_CANONICALIZATION);

  const addDomain = useAddIdentityDomain(policyId);

  const kindOptions = KIND_OPTIONS_BY_METHOD[method];

  const handleMethodChange = (next: MaskingMethod) => {
    setMethod(next);
    setKind(KIND_OPTIONS_BY_METHOD[next][0]);
  };

  const handleCreate = async () => {
    if (!name.trim()) return;

    const format: ValueDomainDescriptor = emptyValueDomainDescriptor(kind);
    if (kind === 'NumericString') {
      format.length = length;
    } else if (kind === 'FixedAlphabet') {
      format.length = length;
      format.alphabet = alphabet;
    } else if (kind === 'Catalog') {
      const members = catalogText
        .split('\n')
        .map((m) => m.trim())
        .filter(Boolean);
      format.catalog = members;
      format.catalogId = slugify(name);
      format.catalogHash = await sha256Hex(members.join('\n'));
    }

    addDomain.mutate(
      { name: name.trim(), method, format, canonicalization, schemeVersion: 1 },
      { onSuccess: (result) => onCreated(result.id) },
    );
  };

  return (
    <div className="space-y-2 rounded-md border border-slate-700 bg-slate-950 p-3">
      <input
        type="text"
        value={name}
        onChange={(e) => setName(e.target.value)}
        placeholder="Nombre del dominio (p. ej. customer-id)"
        className="w-full rounded border border-slate-700 bg-slate-900 px-2 py-1 text-sm text-slate-200 placeholder-slate-600 focus:border-sky-500 focus:outline-none"
      />

      <label className="block text-xs text-slate-400">
        Método
        <select
          value={method}
          onChange={(e) => handleMethodChange(e.target.value as MaskingMethod)}
          className="mt-1 w-full rounded border border-slate-700 bg-slate-900 px-2 py-1 text-sm text-slate-200"
        >
          {IDENTITY_DOMAIN_METHODS.map((m) => (
            <option key={m} value={m}>
              {MASKING_METHOD_LABELS[m]}
            </option>
          ))}
        </select>
      </label>

      {kindOptions.length > 1 && (
        <label className="block text-xs text-slate-400">
          Forma del dominio
          <select
            value={kind}
            onChange={(e) => setKind(e.target.value as ValueDomainKind)}
            className="mt-1 w-full rounded border border-slate-700 bg-slate-900 px-2 py-1 text-sm text-slate-200"
          >
            {kindOptions.map((k) => (
              <option key={k} value={k}>
                {k}
              </option>
            ))}
          </select>
        </label>
      )}

      {kind === 'NumericString' && (
        <label className="block text-xs text-slate-400">
          Longitud fija
          <input
            type="number"
            min={1}
            value={length}
            onChange={(e) => setLength(Number(e.target.value))}
            className="mt-1 w-full rounded border border-slate-700 bg-slate-900 px-2 py-1 text-sm text-slate-200"
          />
        </label>
      )}

      {kind === 'FixedAlphabet' && (
        <>
          <label className="block text-xs text-slate-400">
            Alfabeto
            <input
              type="text"
              value={alphabet}
              onChange={(e) => setAlphabet(e.target.value)}
              className="mt-1 w-full rounded border border-slate-700 bg-slate-900 px-2 py-1 text-sm text-slate-200"
            />
          </label>
          <label className="block text-xs text-slate-400">
            Longitud fija
            <input
              type="number"
              min={1}
              value={length}
              onChange={(e) => setLength(Number(e.target.value))}
              className="mt-1 w-full rounded border border-slate-700 bg-slate-900 px-2 py-1 text-sm text-slate-200"
            />
          </label>
        </>
      )}

      {kind === 'Catalog' && (
        <label className="block text-xs text-slate-400">
          Miembros del catálogo (uno por línea)
          <textarea
            value={catalogText}
            onChange={(e) => setCatalogText(e.target.value)}
            rows={4}
            placeholder={'activo\nsuspendido\ncancelado'}
            className="mt-1 w-full rounded border border-slate-700 bg-slate-900 px-2 py-1 text-sm text-slate-200 placeholder-slate-600"
          />
        </label>
      )}

      <div className="flex flex-wrap gap-3 pt-1 text-xs text-slate-400">
        <label className="flex items-center gap-1.5">
          <input
            type="checkbox"
            checked={canonicalization.trim}
            onChange={(e) => setCanonicalization((c) => ({ ...c, trim: e.target.checked }))}
          />
          Trim
        </label>
        <label className="flex items-center gap-1.5">
          <input
            type="checkbox"
            checked={canonicalization.caseFold}
            onChange={(e) => setCanonicalization((c) => ({ ...c, caseFold: e.target.checked }))}
          />
          Case fold
        </label>
        <label className="flex items-center gap-1.5">
          <input
            type="checkbox"
            checked={canonicalization.numericNormalization}
            onChange={(e) => setCanonicalization((c) => ({ ...c, numericNormalization: e.target.checked }))}
          />
          Normalización numérica
        </label>
      </div>

      {addDomain.isError && <p className="text-xs text-red-400">{(addDomain.error as Error).message}</p>}

      <button
        type="button"
        disabled={addDomain.isPending || !name.trim()}
        onClick={handleCreate}
        className="w-full rounded bg-sky-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-sky-500 disabled:opacity-50"
      >
        {addDomain.isPending ? 'Creando...' : 'Crear dominio de identidad'}
      </button>
    </div>
  );
}
