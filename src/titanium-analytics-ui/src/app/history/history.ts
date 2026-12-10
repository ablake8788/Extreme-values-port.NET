import { DecimalPipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { ApiService } from '../core/api.service';
import { HistoryRun } from '../core/models';

/** History tab (read only): saved analysis runs from the SQL Server report history database. */
@Component({
  selector: 'app-history',
  imports: [FormsModule, DecimalPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="card">
      <h2>Report history</h2>
      @if (!enabled()) {
        <p class="muted">The history database is switched off. Set <code>[history] enabled = true</code> and the SQL Server
          connection in <code>config.local.ini</code> (schema: <code>database\\tables\\titanium_analytics_history.sql</code>).
          @if (statusError()) { <br>{{ statusError() }} }</p>
      } @else {
        <div class="grid">
          <label>Run date
            <select [ngModel]="period()" (ngModelChange)="period.set($event); load()">
              @for (p of periods(); track p.key) { <option [value]="p.key">{{ p.label }}</option> }
            </select>
          </label>
          @if (period() === 'custom') {
            <label>From <input type="date" [ngModel]="from()" (ngModelChange)="from.set($event)"></label>
            <label>To <input type="date" [ngModel]="to()" (ngModelChange)="to.set($event)"></label>
          }
          <label>Site
            <select [ngModel]="site()" (ngModelChange)="site.set($event); sensor.set(''); load()">
              <option value="">All sites</option>
              @for (s of sites(); track s) { <option [value]="s">{{ s }}</option> }
            </select>
          </label>
          <label>Sensor
            <select [ngModel]="sensor()" (ngModelChange)="sensor.set($event); load()">
              <option value="">All sensors</option>
              @for (s of sensorChoices(); track s) { <option [value]="s">{{ s }}</option> }
            </select>
          </label>
          <div class="go"><button type="button" class="primary" (click)="load()">Show runs</button></div>
        </div>
        @if (error()) { <div class="alert">{{ error() }}</div> }
        <p class="muted">{{ runs().length | number }} runs</p>
        <div class="scroll">
          <table>
            <thead><tr><th>Run</th><th>Run at</th><th>By</th><th>Site</th><th>Sensor</th><th>File</th><th>Method</th>
              <th>Readings</th><th>Period</th><th>Extreme</th><th>Reports</th><th>Status</th></tr></thead>
            <tbody>
              @for (r of runs(); track r.AnalysisRunId) {
                <tr>
                  <td>#{{ r.AnalysisRunId }}</td><td>{{ r.RunAt }}</td><td>{{ r.RunBy }}</td><td>{{ r.SiteName }}</td>
                  <td>{{ r.ChannelName }} {{ r.SensorID ? '· ' + r.SensorID : '' }}</td><td>{{ r.FileName }}</td><td>{{ r.BaselineMethod }}</td>
                  <td>{{ r.Readings | number }}</td><td>{{ r.FirstReading?.slice(0, 10) }} – {{ r.LastReading?.slice(0, 10) }}</td>
                  <td>{{ r.Extreme | number }}</td><td>{{ r.Reports }}</td><td>{{ r.Status }}</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      }
    </section>`,
  styles: [`
    .card { background: #fff; border: 1px solid var(--line); border-radius: 8px; padding: 18px 20px; }
    h2 { font: 600 17px var(--display); margin: 0 0 14px; }
    .grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(200px, 1fr)); gap: 12px 16px; align-items: end; }
    label { display: flex; flex-direction: column; gap: 5px; font-size: 12.5px; font-weight: 600; color: #3a4753; }
    .muted { color: var(--muted); font-size: 13px; }
    .scroll { overflow: auto; max-height: 560px; border: 1px solid var(--line); border-radius: 6px; }
    table { border-collapse: collapse; font-size: 12.5px; width: 100%; }
    th { position: sticky; top: 0; background: #f3f5f7; text-align: left; padding: 6px 8px; white-space: nowrap; }
    td { padding: 5px 8px; border-top: 1px solid #eef1f4; white-space: nowrap; }
    .alert { background: #fde5e3; color: #a1261c; border-radius: 6px; padding: 10px 14px; margin: 10px 0; }
  `],
})
export class History implements OnInit {
  private readonly api = inject(ApiService);
  readonly enabled = signal(false);
  readonly statusError = signal('');
  readonly error = signal('');
  readonly periods = signal<{ key: string; label: string }[]>([]);
  readonly sites = signal<string[]>([]);
  readonly sensors = signal<{ site: string; sensor: string }[]>([]);
  readonly runs = signal<HistoryRun[]>([]);
  readonly period = signal('30d');
  readonly from = signal('');
  readonly to = signal('');
  readonly site = signal('');
  readonly sensor = signal('');
  readonly sensorChoices = computed(() =>
    [...new Set(this.sensors().filter(s => !this.site() || s.site === this.site()).map(s => s.sensor))]);

  async ngOnInit(): Promise<void> {
    try {
      const s = await firstValueFrom(this.api.historyStatus());
      this.enabled.set(s.enabled);
      this.statusError.set(s.error ?? '');
      if (!s.enabled) return;
      const f = await firstValueFrom(this.api.historyFilters());
      this.periods.set(f.periods); this.sites.set(f.sites); this.sensors.set(f.sensors);
      await this.load();
    } catch (e) { this.error.set((e as Error).message); }
  }

  async load(): Promise<void> {
    this.error.set('');
    try {
      const r = await firstValueFrom(this.api.historyRuns({
        period: this.period(), from: this.from(), to: this.to(), site: this.site(), sensor: this.sensor(),
      }));
      this.runs.set(r.runs);
    } catch (e) { this.error.set((e as Error).message); }
  }
}
