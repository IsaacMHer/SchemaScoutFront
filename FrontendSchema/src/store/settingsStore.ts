import { create } from 'zustand';
import { persist } from 'zustand/middleware';

interface SettingsState {
  apiBaseUrl: string;
  token: string;
  snapshotId: string;
  /** Override manual del run de inferencia; vacío = el backend resuelve el último 'complete'. */
  runId: string;
  /** Fuente de datos dueña del snapshot: las políticas de enmascarado se listan por dataSourceId. */
  dataSourceId: string;
  setApiBaseUrl: (value: string) => void;
  setToken: (value: string) => void;
  setSnapshotId: (value: string) => void;
  setRunId: (value: string) => void;
  setDataSourceId: (value: string) => void;
}

export const useSettingsStore = create<SettingsState>()(
  persist(
    (set) => ({
      apiBaseUrl: 'https://localhost:5001',
      token: '',
      snapshotId: '',
      runId: '',
      dataSourceId: '',
      setApiBaseUrl: (apiBaseUrl) => set({ apiBaseUrl }),
      setToken: (token) => set({ token }),
      setSnapshotId: (snapshotId) => set({ snapshotId }),
      setRunId: (runId) => set({ runId }),
      setDataSourceId: (dataSourceId) => set({ dataSourceId }),
    }),
    { name: 'schemascout-frontend-settings' },
  ),
);
