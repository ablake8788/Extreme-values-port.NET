import {
  AfterViewInit, ChangeDetectionStrategy, Component, ElementRef, OnDestroy, effect, input, signal, viewChild,
} from '@angular/core';
import { ResultRow } from '../core/models';

interface Pt { t: number; v: number; }

/**
 * Readings chart drawn on a canvas: value, baseline (moving average), upper / lower limits as a band,
 * extreme readings as red dots and, when the file has one, the outside temperature as a bright red line
 * on its own right-hand axis. Many readings are reduced to min / max per pixel column so 100,000 points
 * stay fast. Drag to zoom in on a period, double-click to see everything again.
 */
@Component({
  selector: 'app-series-chart',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="wrap">
      <canvas #canvas (mousemove)="move($event)" (mouseleave)="hover.set(null)" (mousedown)="down($event)"
              (mouseup)="up($event)" (dblclick)="resetZoom()" aria-label="Readings chart" role="img"></canvas>
      @if (hover(); as h) {
        <div class="tip" [style.left.px]="h.x + 14" [style.top.px]="h.y + 10">
          <b>{{ h.row.Timestamp }}</b><br>
          Value: {{ fmt(h.row.Value) }}<br>
          Baseline: {{ fmt(h.row.MovingAverage) }}<br>
          Limits: {{ fmt(h.row.LowerLimit) }} – {{ fmt(h.row.UpperLimit) }}<br>
          Z: {{ fmt(h.row.ZScore) }} · {{ h.row.State }}
          @if (referenceColumn()) { <br><span class="ref">{{ referenceColumn() }}: {{ fmt($any(h.row[referenceColumn()!])) }}</span> }
        </div>
      }
      <div class="legend">
        <span><i class="sw value"></i>{{ valueLabel() }}</span>
        <span><i class="sw ma"></i>Baseline</span>
        <span><i class="sw band"></i>Limits</span>
        <span><i class="dot"></i>Extreme</span>
        @if (referenceColumn()) { <span><i class="sw ref"></i>{{ referenceColumn() }}</span> }
        @if (zoomed()) { <button type="button" (click)="resetZoom()">Show all</button> }
      </div>
    </div>`,
  styles: [`
    .wrap { position: relative; }
    canvas { width: 100%; height: 360px; display: block; cursor: crosshair; background: #fff; border: 1px solid var(--line); border-radius: 6px; }
    .tip { position: absolute; pointer-events: none; background: #1f2a33; color: #eef2f5; font-size: 12px; line-height: 1.45;
           padding: 8px 10px; border-radius: 6px; white-space: nowrap; z-index: 5; box-shadow: 0 4px 14px rgba(0,0,0,.2); }
    .tip .ref { color: #ff8a8a; }
    .legend { display: flex; flex-wrap: wrap; gap: 14px; align-items: center; font-size: 12.5px; color: var(--muted); margin-top: 8px; }
    .sw { display: inline-block; width: 18px; height: 3px; margin-right: 6px; vertical-align: middle; }
    .sw.value { background: #2f6fed; } .sw.ma { background: #1f2a33; } .sw.band { background: rgba(47,111,237,.18); height: 10px; }
    .sw.ref { background: #ff1a1a; }
    .dot { display: inline-block; width: 8px; height: 8px; border-radius: 50%; background: #d93025; margin-right: 6px; vertical-align: middle; }
    button { margin-left: auto; }
  `],
})
export class SeriesChart implements AfterViewInit, OnDestroy {
  readonly rows = input<ResultRow[]>([]);
  readonly valueLabel = input('Value');
  readonly referenceColumn = input<string | null | undefined>(null);
  readonly canvas = viewChild.required<ElementRef<HTMLCanvasElement>>('canvas');

  readonly hover = signal<{ x: number; y: number; row: ResultRow } | null>(null);
  readonly zoomed = signal(false);
  private view: [number, number] | null = null;     // time window shown
  private dragFrom: number | null = null;
  private times: number[] = [];
  private resize?: ResizeObserver;
  private readonly pad = { l: 56, r: 56, t: 14, b: 30 };

  constructor() {
    effect(() => { this.rows(); this.referenceColumn(); this.view = null; this.zoomed.set(false); this.draw(); });
  }

  ngAfterViewInit(): void {
    this.resize = new ResizeObserver(() => this.draw());
    this.resize.observe(this.canvas().nativeElement);
    this.draw();
  }

  ngOnDestroy(): void { this.resize?.disconnect(); }

  fmt(v: number | null | undefined): string {
    return v === null || v === undefined || Number.isNaN(v) ? '–' : (Math.round(v * 1000) / 1000).toString();
  }

  private parse(ts: string | null): number {
    if (!ts) return NaN;
    const t = Date.parse(ts.replace(' ', 'T'));
    return Number.isNaN(t) ? Number(ts) : t;
  }

  private visible(): number[] {
    const idx: number[] = [];
    for (let i = 0; i < this.times.length; i++) {
      const t = this.times[i];
      if (!Number.isFinite(t)) continue;
      if (!this.view || (t >= this.view[0] && t <= this.view[1])) idx.push(i);
    }
    return idx;
  }

  draw(): void {
    const el = this.canvas()?.nativeElement;
    if (!el) return;
    const rows = this.rows();
    this.times = rows.map(r => this.parse(r.Timestamp));
    const dpr = window.devicePixelRatio || 1;
    const W = el.clientWidth, H = el.clientHeight;
    el.width = W * dpr; el.height = H * dpr;
    const g = el.getContext('2d')!;
    g.setTransform(dpr, 0, 0, dpr, 0, 0);
    g.clearRect(0, 0, W, H);
    const idx = this.visible();
    if (idx.length < 2) {
      g.fillStyle = '#5d6975'; g.font = '13px Segoe UI, Arial'; g.fillText('No readings to draw.', 20, 30);
      return;
    }
    const { l, r, t, b } = this.pad;
    const x0 = this.times[idx[0]], x1 = this.times[idx[idx.length - 1]];
    let lo = Infinity, hi = -Infinity;
    for (const i of idx) for (const v of [rows[i].Value, rows[i].UpperLimit, rows[i].LowerLimit]) {
      if (v !== null && Number.isFinite(v)) { lo = Math.min(lo, v); hi = Math.max(hi, v); }
    }
    if (lo === hi) { lo -= 1; hi += 1; }
    const span = hi - lo; lo -= span * 0.05; hi += span * 0.05;
    const X = (tm: number) => l + (tm - x0) / Math.max(x1 - x0, 1) * (W - l - r);
    const Y = (v: number) => t + (hi - v) / (hi - lo) * (H - t - b);

    // grid + axes
    g.strokeStyle = '#e6eaee'; g.lineWidth = 1; g.fillStyle = '#5d6975'; g.font = '11px Segoe UI, Arial';
    for (let k = 0; k <= 5; k++) {
      const v = lo + (hi - lo) * k / 5, y = Y(v);
      g.beginPath(); g.moveTo(l, y); g.lineTo(W - r, y); g.stroke();
      g.textAlign = 'right'; g.fillText(v.toFixed(Math.abs(hi - lo) < 10 ? 2 : 1), l - 6, y + 4);
    }
    const isTime = x1 > 1e11;
    g.textAlign = 'center';
    for (let k = 0; k <= 5; k++) {
      const tm = x0 + (x1 - x0) * k / 5;
      const label = isTime ? new Date(tm).toISOString().slice(0, 16).replace('T', ' ') : Math.round(tm).toString();
      g.fillText(label, X(tm), H - 10);
    }

    // limits band, value and baseline (min / max per pixel column)
    const series = (key: keyof ResultRow): Pt[] => {
      const pts: Pt[] = [];
      for (const i of idx) { const v = rows[i][key] as number | null; if (v !== null && Number.isFinite(v)) pts.push({ t: this.times[i], v }); }
      return this.reduce(pts, W - l - r, x0, x1);
    };
    const up = series('UpperLimit'), dn = series('LowerLimit');
    if (up.length > 1 && dn.length > 1) {
      g.fillStyle = 'rgba(47,111,237,.12)';
      g.beginPath();
      up.forEach((p, k) => k ? g.lineTo(X(p.t), Y(p.v)) : g.moveTo(X(p.t), Y(p.v)));
      for (let k = dn.length - 1; k >= 0; k--) g.lineTo(X(dn[k].t), Y(dn[k].v));
      g.closePath(); g.fill();
    }
    this.line(g, series('Value'), X, Y, '#2f6fed', 1.4);
    this.line(g, series('MovingAverage'), X, Y, '#1f2a33', 1.2);

    // outside temperature: bright red, own axis on the right
    const ref = this.referenceColumn();
    if (ref) {
      const pts: Pt[] = [];
      for (const i of idx) { const v = rows[i][ref] as number | null; if (v !== null && v !== undefined && Number.isFinite(v)) pts.push({ t: this.times[i], v }); }
      if (pts.length > 1) {
        let a = Math.min(...pts.map(p => p.v)), z = Math.max(...pts.map(p => p.v));
        if (a === z) { a -= 1; z += 1; }
        const Y2 = (v: number) => t + (z - v) / (z - a) * (H - t - b);
        this.line(g, this.reduce(pts, W - l - r, x0, x1), X, Y2, '#ff1a1a', 1.3);
        g.fillStyle = '#ff1a1a'; g.textAlign = 'left';
        for (let k = 0; k <= 5; k++) { const v = a + (z - a) * k / 5; g.fillText(v.toFixed(1), W - r + 6, Y2(v) + 4); }
      }
    }

    // extreme readings
    g.fillStyle = '#d93025';
    for (const i of idx) if (rows[i].ExtremeFlag && rows[i].Value !== null) {
      g.beginPath(); g.arc(X(this.times[i]), Y(rows[i].Value!), 2.6, 0, Math.PI * 2); g.fill();
    }
    this.scale = { X, x0, x1, W };
  }

  private scale?: { X: (t: number) => number; x0: number; x1: number; W: number };

  /** Keeps the first, min, max and last point of each pixel column. */
  private reduce(pts: Pt[], width: number, x0: number, x1: number): Pt[] {
    if (pts.length <= width * 2) return pts;
    const out: Pt[] = [];
    const per = (x1 - x0) / Math.max(width, 1);
    let col = -1, mn: Pt | null = null, mx: Pt | null = null, first: Pt | null = null, last: Pt | null = null;
    const flush = () => {
      if (!first) return;
      const keep = [first, mn!, mx!, last!].sort((a, b) => a.t - b.t);
      for (const p of keep) if (out[out.length - 1] !== p) out.push(p);
    };
    for (const p of pts) {
      const c = Math.floor((p.t - x0) / per);
      if (c !== col) { flush(); col = c; first = mn = mx = last = p; continue; }
      if (p.v < mn!.v) mn = p;
      if (p.v > mx!.v) mx = p;
      last = p;
    }
    flush();
    return out;
  }

  private line(g: CanvasRenderingContext2D, pts: Pt[], X: (t: number) => number, Y: (v: number) => number, color: string, w: number) {
    if (pts.length < 2) return;
    g.strokeStyle = color; g.lineWidth = w; g.beginPath();
    pts.forEach((p, k) => k ? g.lineTo(X(p.t), Y(p.v)) : g.moveTo(X(p.t), Y(p.v)));
    g.stroke();
  }

  private timeAt(px: number): number {
    const s = this.scale!;
    return s.x0 + (px - this.pad.l) / (s.W - this.pad.l - this.pad.r) * (s.x1 - s.x0);
  }

  move(e: MouseEvent): void {
    if (!this.scale) return;
    const tm = this.timeAt(e.offsetX);
    const idx = this.visible();
    if (!idx.length) return;
    let best = idx[0];
    for (const i of idx) if (Math.abs(this.times[i] - tm) < Math.abs(this.times[best] - tm)) best = i;
    this.hover.set({ x: e.offsetX, y: e.offsetY, row: this.rows()[best] });
  }

  down(e: MouseEvent): void { this.dragFrom = e.offsetX; }

  up(e: MouseEvent): void {
    if (this.dragFrom === null || !this.scale) return;
    const a = Math.min(this.dragFrom, e.offsetX), b = Math.max(this.dragFrom, e.offsetX);
    this.dragFrom = null;
    if (b - a < 8) return;
    this.view = [this.timeAt(a), this.timeAt(b)];
    this.zoomed.set(true);
    this.draw();
  }

  resetZoom(): void { this.view = null; this.zoomed.set(false); this.draw(); }
}
