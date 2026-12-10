import { HttpClient, HttpErrorResponse, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, catchError, throwError } from 'rxjs';
import {
  AnalysisPayload, AnalysisResult, AppInfo, AskAnswer, Defaults, GroupColumn, GroupCombo, HistoryRun, TimeRange, UploadResult,
} from './models';

/** Calls the ASP.NET Core API (same routes as the Python app). Errors carry the server's message. */
@Injectable({ providedIn: 'root' })
export class ApiService {
  private readonly http = inject(HttpClient);

  private handle<T>(o: Observable<T>): Observable<T> {
    return o.pipe(catchError((e: HttpErrorResponse) => {
      if (e.status === 401) { window.location.href = '/login?next=/'; }
      const msg = (e.error && typeof e.error === 'object' && e.error.error) || e.message || 'The request failed.';
      return throwError(() => new Error(msg));
    }));
  }

  defaults(): Observable<Defaults> { return this.handle(this.http.get<Defaults>('/api/defaults')); }
  appInfo(): Observable<AppInfo> { return this.handle(this.http.get<AppInfo>('/api/app-info')); }

  upload(file: File): Observable<UploadResult> {
    const form = new FormData();
    form.append('file', file, file.name);
    return this.handle(this.http.post<UploadResult>('/api/upload', form));
  }

  columns(token: string, sheet: string): Observable<{ columns: string[]; groups: GroupColumn[]; group_combos: GroupCombo[] }> {
    return this.handle(this.http.get<{ columns: string[]; groups: GroupColumn[]; group_combos: GroupCombo[] }>(
      '/api/columns', { params: new HttpParams().set('token', token).set('sheet', sheet) }));
  }

  timeRange(token: string, sheet: string, timestampColumn: string, filters: Record<string, string>): Observable<TimeRange> {
    const params = new HttpParams().set('token', token).set('sheet', sheet)
      .set('timestamp_column', timestampColumn).set('filters', JSON.stringify(filters));
    return this.handle(this.http.get<TimeRange>('/api/time_range', { params }));
  }

  analyze(payload: AnalysisPayload): Observable<AnalysisResult> {
    return this.handle(this.http.post<AnalysisResult>('/api/analyze', payload));
  }

  view(resultId: string, series: number): Observable<AnalysisResult> {
    return this.handle(this.http.post<AnalysisResult>('/api/analyze/view', { result_id: resultId, series }));
  }

  ask(payload: AnalysisPayload & { question: string; location: string; units: string }): Observable<AskAnswer> {
    return this.handle(this.http.post<AskAnswer>('/api/ask', payload));
  }

  reset(token: string): Observable<unknown> { return this.handle(this.http.post('/api/reset', { token })); }

  aiStatus(): Observable<{ ai_configured: boolean; model: string; provider: string }> {
    return this.handle(this.http.get<{ ai_configured: boolean; model: string; provider: string }>('/api/ai-report/status'));
  }

  historyStatus(): Observable<{ enabled: boolean; auto_save: boolean; error?: string }> {
    return this.handle(this.http.get<{ enabled: boolean; auto_save: boolean; error?: string }>('/api/history/status'));
  }

  saveToHistory(payload: AnalysisPayload): Observable<{ history: { run_id: number; status: string; run_ids?: number[]; errors?: string[] } }> {
    return this.handle(this.http.post<{ history: { run_id: number; status: string; run_ids?: number[]; errors?: string[] } }>(
      '/api/history/save-analysis', payload));
  }

  historyFilters(): Observable<{ sites: string[]; sensors: { site: string; sensor: string; sensor_id: string }[]; periods: { key: string; label: string }[] }> {
    return this.handle(this.http.get<{ sites: string[]; sensors: { site: string; sensor: string; sensor_id: string }[]; periods: { key: string; label: string }[] }>('/api/history/filters'));
  }

  historyRuns(q: { period: string; from?: string; to?: string; site?: string; sensor?: string }): Observable<{ runs: HistoryRun[]; from: string | null; to: string | null }> {
    let params = new HttpParams();
    for (const [k, v] of Object.entries(q)) if (v) params = params.set(k, v);
    return this.handle(this.http.get<{ runs: HistoryRun[]; from: string | null; to: string | null }>('/api/history/runs', { params }));
  }
}
