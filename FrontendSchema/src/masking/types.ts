/**
 * MaskingMethod tal como viaja en requests (AddIdentityDomainRequest/AddRuleRequest/PreviewMaskingRequest):
 * es un enum de C# real serializado con JsonStringEnumConverter → nombre del miembro tal cual (PascalCase).
 * Cuidado: en las RESPUESTAS de lectura (IdentityDomainResponse.Method, MaskingRuleResponse.Method) el
 * backend expone la columna de BD cruda, que es snake_case — ver MASKING_METHOD_DB_STRING más abajo.
 */
export const MASKING_METHODS = [
  'FpeNumeric',
  'FpeAlphanumeric',
  'DomainPermutation',
  'DeterministicToken',
  'DictionarySubstitution',
  'BoundedPerturbation',
  'DateShift',
  'CompositeFormat',
  'Redact',
  'Passthrough',
] as const;
export type MaskingMethod = (typeof MASKING_METHODS)[number];

/** Únicos métodos que IdentityDomain acepta en su constructor (backend, hard-coded). */
export const IDENTITY_DOMAIN_METHODS: MaskingMethod[] = [
  'FpeNumeric',
  'FpeAlphanumeric',
  'DomainPermutation',
  'DeterministicToken',
  'Redact',
];

/** Standalone sin dominio: no necesitan clave, funcionan hoy. */
export const STANDALONE_USABLE_METHODS: MaskingMethod[] = ['Redact', 'Passthrough'];

/**
 * Standalone permitidos por el validador pero SIN ruta de aprovisionamiento de clave hoy
 * (MaskingRuleResolver los marca RequiresUnprovisionedKey siempre) — solo se pueden usar dentro
 * de un Identity Domain, y de estos ninguno es un método de Identity Domain permitido tampoco:
 * es decir, hoy son inalcanzables. Se muestran deshabilitados con el motivo, no se ocultan.
 */
export const STANDALONE_BLOCKED_METHODS: MaskingMethod[] = ['BoundedPerturbation', 'DateShift', 'CompositeFormat'];

/** Sin IMaskingProvider implementado todavía (MaskingProviderCatalog.Resolve lanza). */
export const UNIMPLEMENTED_METHODS: MaskingMethod[] = ['DictionarySubstitution'];

export const MASKING_METHOD_LABELS: Record<MaskingMethod, string> = {
  FpeNumeric: 'FPE numérico',
  FpeAlphanumeric: 'FPE alfanumérico',
  DomainPermutation: 'Permutación de catálogo',
  DeterministicToken: 'Token determinista (HMAC)',
  DictionarySubstitution: 'Sustitución por diccionario',
  BoundedPerturbation: 'Perturbación acotada',
  DateShift: 'Desplazamiento de fecha',
  CompositeFormat: 'Formato compuesto (RFC/CURP/CLABE)',
  Redact: 'Redacción',
  Passthrough: 'Sin enmascarar (passthrough)',
};

export const MASKING_METHOD_DB_STRING: Record<MaskingMethod, string> = {
  FpeNumeric: 'fpe_numeric',
  FpeAlphanumeric: 'fpe_alphanumeric',
  DomainPermutation: 'domain_permutation',
  DeterministicToken: 'deterministic_token',
  DictionarySubstitution: 'dictionary_substitution',
  BoundedPerturbation: 'bounded_perturbation',
  DateShift: 'date_shift',
  CompositeFormat: 'composite_format',
  Redact: 'redact',
  Passthrough: 'passthrough',
};

export const DB_STRING_TO_MASKING_METHOD: Record<string, MaskingMethod> = Object.fromEntries(
  Object.entries(MASKING_METHOD_DB_STRING).map(([method, db]) => [db, method as MaskingMethod]),
);

export type ValueDomainKind =
  | 'NumericString'
  | 'FixedAlphabet'
  | 'PerPositionAlphabet'
  | 'DateRange'
  | 'Catalog'
  | 'Decimal'
  | 'Composite'
  | 'FreeText';

/** Espejo de ValueDomainDescriptor (record de dominio, viaja tal cual como DTO). */
export interface ValueDomainDescriptor {
  kind: ValueDomainKind;
  length: number;
  alphabet: string | null;
  positionAlphabets: string[];
  minDate: string | null;
  maxDate: string | null;
  catalog: string[];
  catalogId: string | null;
  catalogHash: string | null;
  scale: number;
  isUnsigned: boolean;
  compositeFormatId: string | null;
}

export function emptyValueDomainDescriptor(kind: ValueDomainKind): ValueDomainDescriptor {
  return {
    kind,
    length: 0,
    alphabet: null,
    positionAlphabets: [],
    minDate: null,
    maxDate: null,
    catalog: [],
    catalogId: null,
    catalogHash: null,
    scale: 0,
    isUnsigned: false,
    compositeFormatId: null,
  };
}

/** Espejo de CanonicalizationRules. */
export interface CanonicalizationRules {
  trim: boolean;
  caseFold: boolean;
  numericNormalization: boolean;
}

export const NO_CANONICALIZATION: CanonicalizationRules = { trim: false, caseFold: false, numericNormalization: false };

export interface PolicySummary {
  id: string;
  dataSourceId: string;
  name: string;
  version: number;
  status: 'draft' | 'active' | 'superseded';
  createdAt: string;
  domainCount: number;
  ruleCount: number;
}

export interface IdentityDomainSummary {
  id: string;
  name: string;
  /** snake_case tal como viene de la BD (ver MASKING_METHOD_DB_STRING). */
  method: string;
  valueDomainKind: string;
  schemeVersion: number;
}

export interface MaskingRuleSummary {
  id: string;
  schemaName: string;
  tableName: string;
  columnName: string;
  identityDomainId: string | null;
  /** snake_case si es standalone; null si hereda de un Identity Domain. */
  method: string | null;
}

export interface PolicyDetail {
  id: string;
  dataSourceId: string;
  name: string;
  version: number;
  status: 'draft' | 'active' | 'superseded';
  createdAt: string;
  identityDomains: IdentityDomainSummary[];
  rules: MaskingRuleSummary[];
}

export interface CreatePolicyRequest {
  name: string;
  version?: number | null;
}

export interface AddIdentityDomainRequest {
  name: string;
  method: MaskingMethod;
  format: ValueDomainDescriptor;
  canonicalization: CanonicalizationRules;
  schemeVersion: number;
}

export interface AddRuleRequest {
  schemaName: string;
  tableName: string;
  columnName: string;
  identityDomainId: string | null;
  method: MaskingMethod | null;
  paramsJson: string | null;
}

export interface PreviewMaskingRequest {
  identityDomainId: string | null;
  method: MaskingMethod | null;
  normalizedType: string;
  sampleValues: string[];
}

export interface MaskedSample {
  sampleValue: string;
  maskedValue: string | null;
  error: string | null;
}

export interface PreviewMaskingResponse {
  samples: MaskedSample[];
}
