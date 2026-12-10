// Shapes of the /api answers (the same JSON as the Python app).

export interface GroupValue { value: string; count: number; }
export interface GroupColumn { column: string; values: GroupValue[]; }
export interface GroupCombo { values: Record<string, string>; count: number; }

export interface UploadResult {
  token: string;
  filename: string;
  sheets: string[];
  columns: string[];
  row_count: number;
  groups: GroupColumn[];
  group_combos: GroupCombo[];
  error?: string;
}

export interface TimeRange { is_datetime: boolean; start: string | null; end: string | null; count: number; }

export interface Defaults {
  K_E: number; K_P: number; N_P: number; N_M: number; K_M: number; N_EXIT: number; WINDOW: number;
  EWMA_ALPHA: number; PERCENTILE_P: number; K_IQR: number; ROC_WINDOW: number; ROC_BASELINE_WINDOW: number;
  ROC_K: number; FREQUENCY_WINDOW: number; FREQUENCY_MIN_COUNT: number; MAX_GAP_MINUTES: number;
  W_MAGNITUDE: number; W_DURATION: number; W_FREQUENCY: number; MaxUploadMb: number; Mode: string;
}

export type BaselineMethod = 'bollinger' | 'ewma' | 'percentile' | 'iqr' | 'mad' | 'sametime';

export interface AnalysisParams {
  baseline_method: BaselineMethod;
  window: number; ewma_alpha: number; k_e: number; k_p: number; n_p: number; n_m: number; k_m: number;
  n_exit: number; percentile_p: number; k_iqr: number; max_gap_minutes: number | string;
  roc_window: number; roc_baseline_window: number; roc_k: number; frequency_window: number; frequency_min_count: number;
  w_magnitude: number; w_duration: number; w_frequency: number;
}

export interface AnalysisPayload extends Partial<AnalysisParams> {
  token: string;
  sheet?: string;
  timestamp_column?: string;
  value_column: string;
  date_from?: string;
  date_to?: string;
  filters?: Record<string, string>;
}

export interface SeriesInfo { group: string; sensor_id: string; row_count: number; extreme_periods: number; }

export interface Summary {
  row_count: number; readings_in_file: number; baseline_method: string; extreme_periods: number;
  persistent_periods: number; confirmed_shift_periods: number; material_extreme_periods: number;
  abnormal_change_periods: number; material_change_periods: number; max_gap_minutes: number;
  skipped_readings: number; max_gap_note: string; max_abs_zscore: number | null;
  series?: SeriesInfo[];
}

export interface ResultRow {
  Timestamp: string | null; Value: number | null; MovingAverage: number | null; RollingStdDev: number | null;
  UpperLimit: number | null; LowerLimit: number | null; ZScore: number | null; ExtremeFlag: boolean;
  ExtremeDirection: string; State: string; PersistenceCount: number; EventStartTime: string | null;
  EventEndTime: string | null; MeanZ_event: number | null; ROC: number | null; ROC_ZScore: number | null;
  AbnormalChangeFlag: boolean; FrequencyCount: number | null; MaterialChangeFlag: boolean;
  MaterialExtremeFlag: boolean; ConfirmedShiftFlag: boolean; MaterialityScore: number | null; TimeGap_min: number | null;
  [extra: string]: unknown;
}

export interface Gaps {
  min_gap_minutes: number; interval_minutes: number; measured_on: string; columns: string[];
  items: Record<string, unknown>[];
}

export interface LargeInfo {
  result_id: string; index: number; count: number; total_rows: number;
  overall: Summary; sensors: (Summary & { index: number; group: string; sensor_id: string })[];
}

export interface AnalysisResult {
  summary: Summary;
  rows: ResultRow[];
  gaps: Gaps | null;
  removed_rows: Record<string, unknown>[];
  category_columns?: string[];
  info_columns?: string[];
  listing_columns?: string[];
  reference_column?: string | null;
  large?: LargeInfo;
  history?: { run_id?: number; status?: string; error?: string };
  error?: string;
}

export interface AskAnswer { answer: string; source: string; model?: string; removed: number; note: string; }

export interface HistoryRun {
  AnalysisRunId: number; RunAt: string; RunBy: string; Status: string; SiteName: string; ChannelName: string;
  UnitSymbol: string | null; FileName: string; ValueColumn: string; BaselineMethod: string; Readings: number | null;
  FirstReading: string | null; LastReading: string | null; Extreme: number | null; Reports: number; SensorID: string | null;
}

export interface AppInfo { mode: string; root: string | null; runtime: string; config_files: string[] | null; not_ported: string[]; }
