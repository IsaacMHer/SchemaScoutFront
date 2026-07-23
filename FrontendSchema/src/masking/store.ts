import { create } from 'zustand';

interface MaskingUiState {
  selectedPolicyId: string | null;
  selectedSchema: string | null;
  selectedTable: string | null;
  /** Columna cuyo panel de asignación/preview está abierto (null = ninguno). */
  editingColumn: string | null;

  selectPolicy: (id: string | null) => void;
  selectTable: (schema: string | null, table: string | null) => void;
  setEditingColumn: (columnName: string | null) => void;
}

export const useMaskingStore = create<MaskingUiState>((set) => ({
  selectedPolicyId: null,
  selectedSchema: null,
  selectedTable: null,
  editingColumn: null,

  selectPolicy: (selectedPolicyId) => set({ selectedPolicyId }),
  selectTable: (selectedSchema, selectedTable) => set({ selectedSchema, selectedTable, editingColumn: null }),
  setEditingColumn: (editingColumn) => set({ editingColumn }),
}));
