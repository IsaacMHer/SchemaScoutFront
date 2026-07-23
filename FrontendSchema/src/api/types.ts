export type EdgeOrigin = 'declared' | 'inferred';
export type HypothesisStatus = 'proposed' | 'confirmed' | 'rejected';

export interface SchemaGraphNode {
  id: string;
  schemaName: string;
  tableName: string;
  objectKind: string;
  rowCountEstimate: number | null;
  columnCount: number;
}

export interface SchemaGraphEdge {
  id: string;
  origin: EdgeOrigin;
  childSchema: string;
  childTable: string;
  childColumns: string[];
  parentSchema: string;
  parentTable: string;
  parentColumns: string[];
  constraintName: string | null;
  onDelete: string | null;
  onUpdate: string | null;
  compositeScore: number | null;
  status: HypothesisStatus | null;
}

export interface SchemaGraphResponse {
  nodes: SchemaGraphNode[];
  edges: SchemaGraphEdge[];
  inferenceRunId: string | null;
}

export interface NameSimilarityEvidence {
  similarity: number;
  childNormalized: string;
  parentNormalized: string;
  childIsGenericOnly: boolean;
  childHadKeyMarker: boolean;
  llr: number;
  rationale: string;
}

export interface TypeCompatibilityEvidence {
  compatible: boolean;
  lossy: boolean;
  childType: string;
  parentType: string;
  llr: number;
  rationale: string;
}

export interface CardinalityEvidence {
  childDistinct: number;
  parentDistinct: number;
  childRows: number;
  sizeFits: boolean;
  possibleOneToOne: boolean;
  cardinalityImpossible: boolean;
  llr: number;
  rationale: string;
}

export interface SampleProvenance {
  tier: string;
  rowsRead: number;
  nullFraction: number;
  parentReadFraction: number;
  lowPower: boolean;
}

export interface ValueOverlapEvidence {
  containmentPoint: number;
  containmentLow: number;
  containmentUp: number;
  coverage: number;
  dEff: number;
  chanceContainment: number;
  jaccard: number;
  containmentLlr: number;
  coverageLlr: number;
  llr: number;
  provenance: SampleProvenance;
  rationale: string;
}

export interface ScoreContribution {
  signal: string;
  llr: number;
  weight: number;
  weightedLlr: number;
  rationale: string;
}

export interface ScoreBreakdown {
  baseLogOdds: number;
  contributions: ScoreContribution[];
  totalLogOdds: number;
  weightedSignalSum: number;
  scoreValue: number;
}

export interface HypothesisEvidenceResponse {
  id: string;
  childSchema: string;
  childTable: string;
  childColumns: string[];
  parentSchema: string;
  parentTable: string;
  parentColumns: string[];
  compositeScore: number;
  status: HypothesisStatus;
  class: string;
  classCapReason: string | null;
  verificationPassed: boolean;
  lowPowerReason: string | null;
  name: NameSimilarityEvidence;
  type: TypeCompatibilityEvidence;
  cardinality: CardinalityEvidence;
  values: ValueOverlapEvidence | null;
  breakdown: ScoreBreakdown;
}

export interface ProblemDetails {
  title?: string;
  status?: number;
  detail?: string;
}

export interface PagedResponse<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
}

export interface TableSummary {
  id: string;
  schemaName: string;
  tableName: string;
  objectKind: string;
  rowCountEstimate: number | null;
  columnCount: number;
}

export interface ColumnInfo {
  columnName: string;
  ordinal: number;
  nativeType: string;
  normalizedType: string;
  mappingPolicy: string;
  mappingNote: string | null;
  typeFacets: unknown;
  collationName: string | null;
  maxLength: number | null;
  numericPrecision: number | null;
  numericScale: number | null;
  isNullable: boolean;
  isPrimaryKey: boolean;
  isAutoIncrement: boolean;
  isComputed: boolean;
  columnComment: string | null;
  defaultExpr: string | null;
}
