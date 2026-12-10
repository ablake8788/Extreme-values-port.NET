import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { App } from './app';

describe('App', () => {
  beforeEach(async () => {
    await TestBed.configureTestingModule({ imports: [App], providers: [provideRouter([])] }).compileComponents();
  });

  it('shows the Titanium header and tabs', async () => {
    const fixture = TestBed.createComponent(App);
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('header strong')?.textContent).toContain('Extreme & Change Analytics Lab');
    expect(el.querySelectorAll('nav a').length).toBe(3);
    expect(el.querySelector('iframe.analysis')?.getAttribute('src')).toBe('/classic');
  });
});
