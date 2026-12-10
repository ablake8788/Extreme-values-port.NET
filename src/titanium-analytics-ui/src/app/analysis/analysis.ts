import { DecimalPipe } from '@angular/common';
import { ChangeDetectionStrategy, ChangeDetectorRef, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { ApiService } from '../core/api.service';
import {
  AnalysisParams, AnalysisPayload, AnalysisResult, AskAnswer, BaselineMethod, GroupColumn, GroupCombo, UploadResult,
} from '../core/models';
import { DataTable } from '../shared/data-table';
import { SeriesChart } from '../shared/series-chart';

const ALL = '__all__';

/**
 * The analysis workflow: 1 upload a file, 2 choose the series (sheet, columns, site / sensor, period),
 * 3 set the parameters, 4 analyse - summary, chart, data listing, removed readings, Ask AI, Save to history.
 */
@Component({
  selector: 'app-analysis',
  imports: [FormsModule, DecimalPipe, SeriesChart, DataTable],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './analysis.html',
  styleUrl: './analysis.scss',
})
export class Analysis implements OnInit {
  private readonly api = inject(ApiService);
  private readonly cdr = inject(ChangeDetectorRef);
  readonly all = ALL;

  readonly methods: { key: BaselineMethod; label: string; hint: string }[] = [
    { key: 'bollinger', label: 'Rolling mean ± K·σ (Bollinger / Z-score)', hint: 'Moving average and standard deviation over the last W readings.' },
    { key: 'ewma', label: 'EWMA', hint: 'Exponentially weighted average (alpha); spread over the last W readings.' },
    { key: 'percentile', label: 'Percentile / quantile', hint: 'Fixed limits at the p and 1-p quantiles of the whole period.' },
    { key: 'iqr', label: 'IQR fences', hint: 'Q1 - K·IQR and Q3 + K·IQR over the whole period.' },
    { key: 'mad', label: 'MAD / robust Z-score', hint: 'Median and median absolute deviation: robust to outliers.' },
    { key: 'sametime', label: 'Same time last weeks (schedule-aware)', hint: 'Compares each reading with the same weekday and time in the previous 4 weeks.' },
  ];

  // step 1
  readonly busy = signal('');
  readonly error = signal('');
  readonly upload = signal<UploadResult | null>(null);
  // step 2
  readonly sheet = signal('');
  readonly columns = signal<string[]>([]);
  readonly groups = signal<GroupColumn[]>([]);
  readonly combos = signal<GroupCombo[]>([]);
  readonly timestampColumn = signal('');
  readonly valueColumn = signal('');
  readonly filters = signal<Record<string, string>>({});
  readonly dateFrom = signal('');
  readonly dateTo = signal('');
  readonly periodInfo = signal('');
  // step 3
  params: AnalysisParams = {
    baseline_method: 'bollinger', window: 20, ewma_alpha: 0.3, k_e: 2, k_p: 1, n_p: 3, n_m: 7, k_m: 1.2, n_exit: 1,
    percentile_p: 0.01, k_iqr: 1.5, max_gap_minutes: 30, roc_window: 1, roc_baseline_window: 20, roc_k: 2,
    frequency_window: 10, frequency_min_count: 2, w_magnitude: 0.4, w_duration: 0.4, w_frequency: 0.2,
  };
  readonly showAdvanced = signal(false);
  // step 4
  readonly result = signal<AnalysisResult | null>(null);
  readonly lastPayload = signal<AnalysisPayload | null>(null);
  readonly question = signal('');
  readonly answers = signal<(AskAnswer & { question: string })[]>([]);
  readonly asking = signal(false);
  readonly aiConfigured = signal(false);
  readonly historyEnabled = signal(false);
  readonly historyMessage = signal('');

  methodHint(): string { return this.methods.find(m => m.key === this.params.baseline_method)?.hint ?? ''; }
  readonly numericColumns = computed(() => this.columns().filter(c => c !== 'DateTime'));
  readonly extraColumns = computed(() => this.result()?.listing_columns ?? []);
  readonly units = computed(() => /\[([^\]]+)\]/.exec(this.valueColumn())?.[1] ?? '');
  readonly location = computed(() => this.valueColumn().split('[')[0].trim() || 'Sensor');
  readonly stateCounts = computed(() => {
    const s = this.result()?.summary;
    return s ? [
      { label: 'Readings analysed', value: s.row_count, tone: '' },
      { label: 'Extreme readings', value: s.extreme_periods, tone: 'warn' },
      { label: 'Persistent', value: s.persistent_periods, tone: 'warn' },
      { label: 'Confirmed / materialized shift', value: s.confirmed_shift_periods, tone: 'bad' },
      { label: 'Material extremes', value: s.material_extreme_periods, tone: 'bad' },
      { label: 'Abnormal changes', value: s.abnormal_change_periods, tone: 'warn' },
      { label: 'Material changes', value: s.material_change_periods, tone: 'bad' },
      { label: 'Removed by time gap', value: s.skipped_readings, tone: '' },
    ] : [];
  });

  async ngOnInit(): Promise<void> {
    try {
      const d = await firstValueFrom(this.api.defaults());
      this.params = {
        ...this.params, window: d.WINDOW, ewma_alpha: d.EWMA_ALPHA, k_e: d.K_E, k_p: d.K_P, n_p: d.N_P, n_m: d.N_M, k_m: d.K_M,
        n_exit: d.N_EXIT, percentile_p: d.PERCENTILE_P, k_iqr: d.K_IQR, max_gap_minutes: d.MAX_GAP_MINUTES,
        roc_window: d.ROC_WINDOW, roc_baseline_window: d.ROC_BASELINE_WINDOW, roc_k: d.ROC_K,
        frequency_window: d.FREQUENCY_WINDOW, frequency_min_count: d.FREQUENCY_MIN_COUNT,
        w_magnitude: d.W_MAGNITUDE, w_duration: d.W_DURATION, w_frequency: d.W_FREQUENCY,
      };
      this.cdr.markForCheck();
    } catch { /* keep the built-in defaults */ }
    this.api.aiStatus().subscribe({ next: s => this.aiConfigured.set(s.ai_configured), error: () => {} });
    this.api.historyStatus().subscribe({ next: s => this.historyEnabled.set(s.enabled), error: () => {} });
  }

  private async run<T>(label: string, work: () => Promise<T>): Promise<T | undefined> {
    this.busy.set(label);
    this.error.set('');
    try { return await work(); }
    catch (e) { this.error.set((e as Error).message); return undefined; }
    finally { this.busy.set(''); }
  }

  // ------------------------------------------------------------------ step 1
  async onFile(ev: Event): Promise<void> {
    const file = (ev.target as HTMLInputElement).files?.[0];
    if (!file) return;
    const old = this.upload()?.token;
    const up = await this.run(`Reading ${file.name}…`, () => firstValueFrom(this.api.upload(file)));
    if (!up) return;
    if (old) this.api.reset(old).subscribe({ error: () => {} });
    this.upload.set(up);
    this.result.set(null);
    this.answers.set([]);
    this.sheet.set(up.sheets[0] ?? '');
    this.applyColumns(up.columns, up.groups, up.group_combos);
  }

  private applyColumns(cols: string[], groups: GroupColumn[], combos: GroupCombo[]): void {
    this.columns.set(cols);
    this.groups.set(groups.filter(g => g.values.length > 1));
    this.combos.set(combos);
    this.timestampColumn.set(cols.includes('DateTime') ? 'DateTime' : '');
    this.valueColumn.set(cols.find(c => c !== 'DateTime') ?? '');
    const f: Record<string, string> = {};
    for (const g of this.groups()) f[g.column] = g.values[0].value;
    this.filters.set(f);
    void this.loadPeriod();
  }

  // ------------------------------------------------------------------ step 2
  async onSheet(sheet: string): Promise<void> {
    this.sheet.set(sheet);
    const token = this.upload()?.token;
    if (!token) return;
    const r = await this.run('Reading the sheet…', () => firstValueFrom(this.api.columns(token, sheet)));
    if (r) this.applyColumns(r.columns, r.groups, r.group_combos);
  }

  /** Values of a group column that fit the other choices (e.g. the sensor categories of the chosen site). */
  choices(g: GroupColumn): { value: string; count: number }[] {
    const others = Object.entries(this.filters()).filter(([c, v]) => c !== g.column && v && v !== ALL);
    if (!others.length) return g.values;
    const counts = new Map<string, number>();
    for (const c of this.combos())
      if (others.every(([k, v]) => c.values[k] === v)) counts.set(c.values[g.column], (counts.get(c.values[g.column]) ?? 0) + c.count);
    return g.values.filter(v => counts.has(v.value)).map(v => ({ value: v.value, count: counts.get(v.value)! }));
  }

  setFilter(col: string, value: string): void {
    this.filters.set({ ...this.filters(), [col]: value });
    void this.loadPeriod();
  }

  async loadPeriod(): Promise<void> {
    const token = this.upload()?.token;
    if (!token) return;
    try {
      const r = await firstValueFrom(this.api.timeRange(token, this.sheet(), this.timestampColumn(), this.filters()));
      if (r.is_datetime && r.start && r.end) {
        this.dateFrom.set(r.start);          // to the second, so the first and last readings stay in
        this.dateTo.set(r.end);
        this.periodInfo.set(`${r.count.toLocaleString()} readings from ${r.start.replace('T', ' ')} to ${r.end.replace('T', ' ')}`);
      } else {
        this.dateFrom.set(''); this.dateTo.set('');
        this.periodInfo.set(`${r.count.toLocaleString()} rows (no date/time column chosen)`);
      }
    } catch (e) { this.periodInfo.set((e as Error).message); }
  }

  // ------------------------------------------------------------------ step 4
  private payload(): AnalysisPayload {
    const up = this.upload()!;
    return {
      ...this.params, token: up.token, sheet: this.sheet(), timestamp_column: this.timestampColumn(),
      value_column: this.valueColumn(), date_from: this.dateFrom(), date_to: this.dateTo(), filters: this.filters(),
    };
  }

  async analyze(): Promise<void> {
    if (!this.upload()) return;
    const payload = this.payload();
    const r = await this.run('Analysing…', () => firstValueFrom(this.api.analyze(payload)));
    if (r) { this.result.set(r); this.lastPayload.set(payload); this.historyMessage.set(''); }
  }

  async pickSensor(index: number): Promise<void> {
    const id = this.result()?.large?.result_id;
    if (!id) return;
    const r = await this.run('Loading the sensor…', () => firstValueFrom(this.api.view(id, index)));
    if (r) this.result.set(r);
  }

  async ask(): Promise<void> {
    const q = this.question().trim();
    const p = this.lastPayload();
    if (!q || !p) return;
    this.asking.set(true);
    try {
      const a = await firstValueFrom(this.api.ask({ ...p, question: q, location: this.location(), units: this.units() }));
      this.answers.set([{ ...a, question: q }, ...this.answers()]);
      this.question.set('');
    } catch (e) { this.error.set((e as Error).message); }
    finally { this.asking.set(false); }
  }

  async saveHistory(): Promise<void> {
    const p = this.lastPayload();
    if (!p) return;
    const r = await this.run('Saving to history…', () => firstValueFrom(this.api.saveToHistory(p)));
    if (r) this.historyMessage.set(r.history.run_ids?.length
      ? `Saved as runs ${r.history.run_ids.join(', ')} (${r.history.status}).`
      : `Saved as run ${r.history.run_id} (${r.history.status}).`);
  }

  gapKeys(item: Record<string, unknown>): string[] { return Object.keys(item); }
  text(v: unknown): string { return v === null || v === undefined ? '' : String(v); }
}
