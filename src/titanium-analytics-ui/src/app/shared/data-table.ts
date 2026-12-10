import { ChangeDetectionStrategy, Component, computed, input, signal } from '@angular/core';
import { DecimalPipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ResultRow } from '../core/models';

/**
 * The data listing: every reading with its results, filters for State, "flagged only" and the file's
 * category columns (Day/Night, Site ...), paging, and CSV download of what is shown.
 */
@Component({
  selector: 'app-data-table',
  imports: [FormsModule, DecimalPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="bar">
      <label>State
        <select [ngModel]="state()" (ngModelChange)="state.set($event); page.set(0)">
          <option value="">All states</option>
          @for (s of states(); track s) { <option [value]="s">{{ s }}</option> }
        </select>
      </label>
      @for (c of categoryColumns(); track c) {
        <label>{{ c }}
          <select [ngModel]="catFilter()[c] ?? ''" (ngModelChange)="setCat(c, $event)">
            <option value="">All</option>
            @for (v of catValues(c); track v) { <option [value]="v">{{ v }}</option> }
          </select>
        </label>
      }
      <label class="chk"><input type="checkbox" [ngModel]="flaggedOnly()" (ngModelChange)="flaggedOnly.set($event); page.set(0)"> Flagged only</label>
      <span class="count">{{ filtered().length | number }} of {{ rows().length | number }} readings</span>
      <button type="button" (click)="download()">Download CSV</button>
    </div>
    <div class="scroll">
      <table>
        <thead><tr>@for (c of columns(); track c) { <th>{{ c }}</th> }</tr></thead>
        <tbody>
          @for (r of pageRows(); track $index) {
            <tr [class.extreme]="r.ExtremeFlag" [class.shift]="r.ConfirmedShiftFlag">
              @for (c of columns(); track c) { <td>{{ cell(r, c) }}</td> }
            </tr>
          }
        </tbody>
      </table>
    </div>
    <div class="pager">
      <button type="button" [disabled]="page() === 0" (click)="page.set(page() - 1)">‹ Previous</button>
      <span>Page {{ page() + 1 }} of {{ pages() }}</span>
      <button type="button" [disabled]="page() + 1 >= pages()" (click)="page.set(page() + 1)">Next ›</button>
    </div>`,
  styles: [`
    .bar { display: flex; flex-wrap: wrap; gap: 12px; align-items: end; margin-bottom: 10px; font-size: 13px; }
    label { display: flex; flex-direction: column; gap: 4px; font-weight: 600; color: #3a4753; }
    label.chk { flex-direction: row; align-items: center; font-weight: 500; }
    .count { color: var(--muted); margin-left: auto; }
    .scroll { overflow: auto; max-height: 460px; border: 1px solid var(--line); border-radius: 6px; }
    table { border-collapse: collapse; font-size: 12.5px; width: max-content; min-width: 100%; }
    th { position: sticky; top: 0; background: #f3f5f7; text-align: left; padding: 6px 8px; border-bottom: 1px solid var(--line); white-space: nowrap; }
    td { padding: 4px 8px; border-bottom: 1px solid #eef1f4; white-space: nowrap; font-variant-numeric: tabular-nums; }
    tr.extreme td { background: #fdecea; }
    tr.shift td:first-child { box-shadow: inset 3px 0 0 #d93025; }
    .pager { display: flex; gap: 12px; align-items: center; justify-content: flex-end; margin-top: 8px; font-size: 13px; }
  `],
})
export class DataTable {
  readonly rows = input<ResultRow[]>([]);
  readonly categoryColumns = input<string[]>([]);
  readonly extraColumns = input<string[]>([]);
  readonly pageSize = 200;

  readonly state = signal('');
  readonly flaggedOnly = signal(false);
  readonly catFilter = signal<Record<string, string>>({});
  readonly page = signal(0);

  readonly columns = computed(() => [
    'Timestamp', 'Value', 'MovingAverage', 'UpperLimit', 'LowerLimit', 'ZScore', 'State', 'PersistenceCount',
    'ExtremeDirection', 'ROC_ZScore', 'AbnormalChangeFlag', 'MaterialChangeFlag', 'MaterialityScore', 'TimeGap_min',
    ...this.extraColumns(),
  ]);
  readonly states = computed(() => [...new Set(this.rows().map(r => r.State))].sort());
  readonly filtered = computed(() => {
    const st = this.state(), fo = this.flaggedOnly(), cf = this.catFilter();
    return this.rows().filter(r =>
      (!st || r.State === st) &&
      (!fo || r.ExtremeFlag || r.AbnormalChangeFlag || r.ConfirmedShiftFlag) &&
      Object.entries(cf).every(([c, v]) => !v || String(r[c] ?? '') === v));
  });
  readonly pages = computed(() => Math.max(1, Math.ceil(this.filtered().length / this.pageSize)));
  readonly pageRows = computed(() => this.filtered().slice(this.page() * this.pageSize, (this.page() + 1) * this.pageSize));

  catValues(c: string): string[] {
    return [...new Set(this.rows().map(r => r[c]).filter(v => v !== null && v !== undefined).map(String))].sort();
  }

  setCat(c: string, v: string): void { this.catFilter.set({ ...this.catFilter(), [c]: v }); this.page.set(0); }

  cell(r: ResultRow, c: string): string {
    const v = r[c];
    if (v === null || v === undefined) return '';
    if (typeof v === 'number') return Number.isInteger(v) ? v.toString() : (Math.round(v * 10000) / 10000).toString();
    return String(v);
  }

  download(): void {
    const cols = this.columns();
    const esc = (s: string) => /[",\n]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s;
    const text = [cols.join(','), ...this.filtered().map(r => cols.map(c => esc(this.cell(r, c))).join(','))].join('\n');
    const a = document.createElement('a');
    a.href = URL.createObjectURL(new Blob(['﻿' + text], { type: 'text/csv' }));
    a.download = 'extreme_results.csv';
    a.click();
    URL.revokeObjectURL(a.href);
  }
}
