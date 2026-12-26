import { formatDate } from '@angular/common';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { PackageSourceListComponent } from './package-source-list';
import { PackageSource, PendingCheck, packageSourceAnchorId } from '../package-source.model';
import { OTHER_SOURCE_URL, SOURCE_URL, makeSource } from '../../testing/package-source.fixture';

interface Inputs {
  sources?: PackageSource[];
  loading?: boolean;
  error?: string | null;
  removingId?: string | null;
  pendingChecks?: ReadonlyMap<string, PendingCheck>;
  targetUrl?: string | null;
}

function render(inputs: Inputs = {}) {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({ imports: [PackageSourceListComponent], providers: [provideRouter([])] });
  const fixture = TestBed.createComponent(PackageSourceListComponent);
  for (const [key, value] of Object.entries(inputs)) {
    fixture.componentRef.setInput(key, value);
  }
  fixture.detectChanges();
  return { fixture, el: fixture.nativeElement as HTMLElement };
}

function text(el: Element | null): string {
  return (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
}

const UNREADABLE = { kind: 'unreadable', httpStatus: 401, reason: 'service index returned 401' } as const;
const GRACE = { since: '2026-12-10T15:35:00Z', reason: 'probe timed out', blocksAt: '2026-12-10T16:35:00Z' };
const CREDENTIAL = { username: 'ci-reader', updatedAt: '2026-11-16T09:00:00Z' };

describe('PackageSourceListComponent', () => {
  it('shows a three-row skeleton with a status label while loading', () => {
    const { el } = render({ loading: true });

    expect(el.querySelector('fd-skeleton [role="status"]')).not.toBeNull();
    expect(text(el.querySelector('fd-skeleton .sr-only'))).toBe('Loading package sources…');
    expect(el.querySelectorAll('fd-skeleton .skeleton__item').length).toBe(3);
    expect(el.querySelector('fd-spinner')).toBeNull();
  });

  it('shows the load error with a Retry button that emits retry', () => {
    const { fixture, el } = render({ error: 'boom' });
    let retried = 0;
    fixture.componentInstance.retry.subscribe(() => retried++);

    const alert = el.querySelector('[role="alert"]');
    expect(text(alert)).toContain("Couldn't load package sources.");
    alert?.querySelector<HTMLButtonElement>('button')?.click();

    expect(retried).toBe(1);
  });

  it('shows the empty state with a link to repositories and no add button', () => {
    const { el } = render({ sources: [] });

    const empty = el.querySelector('fd-empty-state');
    expect(empty?.parentElement?.getAttribute('role')).toBe('status');
    expect(text(empty?.querySelector('.empty-state__title') ?? null)).toBe('No package sources detected');
    expect(text(empty)).toContain(
      'None of your monitored repositories declares a NuGet source other than nuget.org in its root nuget.config.',
    );
    expect(empty?.querySelector('a')?.getAttribute('href')).toBe('/settings/repositories');
    expect(el.querySelector('button')).toBeNull();
  });

  it('lists sources sorted by URL, each row anchored by its URL', () => {
    const { el } = render({
      sources: [makeSource({ id: 'b', url: SOURCE_URL }), makeSource({ id: 'a', url: OTHER_SOURCE_URL })],
    });

    const items = Array.from(el.querySelectorAll('li.package-source-list__row'));
    expect(items.map((li) => text(li.querySelector('.package-source-list__url')))).toEqual([OTHER_SOURCE_URL, SOURCE_URL]);
    expect(items[1].id).toBe(packageSourceAnchorId(SOURCE_URL));
    expect(items[1].querySelector('.package-source-list__url')?.getAttribute('tabindex')).toBe('-1');
  });

  it('shows no summary callout when every source is reachable', () => {
    const { el } = render({ sources: [makeSource()] });
    expect(el.querySelector('.package-source-list__summary')).toBeNull();
  });

  it('summarises one unreadable source in the singular', () => {
    const { el } = render({ sources: [makeSource({ status: UNREADABLE })] });

    const summary = el.querySelector('.package-source-list__summary');
    expect(text(summary?.querySelector('strong') ?? null)).toBe('1 package source is unreadable.');
    expect(text(summary)).toContain('Repositories that declare them are Ineligible and dispatch nothing until a check succeeds.');
    expect(summary?.getAttribute('role')).toBeNull();
  });

  it('summarises several unreadable sources in the plural', () => {
    const { el } = render({
      sources: [makeSource({ status: UNREADABLE }), makeSource({ id: 'x', url: OTHER_SOURCE_URL, status: UNREADABLE })],
    });
    expect(text(el.querySelector('.package-source-list__summary strong'))).toBe('2 package sources are unreadable.');
  });

  it('offers Add credential for a source without one, emitting editCredential', () => {
    const source = makeSource();
    const { fixture, el } = render({ sources: [source] });
    const emitted: PackageSource[] = [];
    fixture.componentInstance.editCredential.subscribe((s) => emitted.push(s));

    const add = el.querySelector<HTMLButtonElement>('.package-source-list__add-btn')!;
    add.click();

    expect(text(add)).toBe('Add credential');
    expect(add.getAttribute('aria-label')).toBe(`Add credential for ${SOURCE_URL}`);
    expect(el.querySelector('.package-source-list__edit-btn')).toBeNull();
    expect(emitted).toEqual([source]);
  });

  it('offers replace and remove icon buttons for a source with a credential', () => {
    const source = makeSource({ credential: CREDENTIAL });
    const { fixture, el } = render({ sources: [source] });
    const edited: PackageSource[] = [];
    const removed: PackageSource[] = [];
    fixture.componentInstance.editCredential.subscribe((s) => edited.push(s));
    fixture.componentInstance.removeCredential.subscribe((s) => removed.push(s));

    expect(el.querySelector('.package-source-list__add-btn')).toBeNull();
    el.querySelector<HTMLButtonElement>(`[aria-label="Replace credential for ${SOURCE_URL}"]`)!.click();
    el.querySelector<HTMLButtonElement>(`[aria-label="Remove credential for ${SOURCE_URL}"]`)!.click();

    expect(edited).toEqual([source]);
    expect(removed).toEqual([source]);
  });

  it('titles the replace and remove icon buttons with their labels and shows their icons at rest', () => {
    const { el } = render({ sources: [makeSource({ credential: CREDENTIAL })] });

    const edit = el.querySelector<HTMLButtonElement>('.package-source-list__edit-btn')!;
    const del = el.querySelector<HTMLButtonElement>('.package-source-list__delete-btn')!;

    expect(edit.getAttribute('title')).toBe(`Replace credential for ${SOURCE_URL}`);
    expect(del.getAttribute('title')).toBe(`Remove credential for ${SOURCE_URL}`);
    expect(edit.querySelector('svg')).not.toBeNull();
    expect(del.querySelector('svg')).not.toBeNull();
    expect(del.querySelector('fd-spinner')).toBeNull();
    expect(del.disabled).toBe(false);
  });

  describe('while the credential is being removed', () => {
    function renderRemoving() {
      const source = makeSource({ credential: CREDENTIAL });
      const ctx = render({ sources: [source], removingId: source.id });
      const edited: PackageSource[] = [];
      const removed: PackageSource[] = [];
      ctx.fixture.componentInstance.editCredential.subscribe((s) => edited.push(s));
      ctx.fixture.componentInstance.removeCredential.subscribe((s) => removed.push(s));
      const del = ctx.el.querySelector<HTMLButtonElement>(`[aria-label="Removing credential for ${SOURCE_URL}…"]`)!;
      return { ...ctx, edited, removed, del };
    }

    it('disables the delete button and shows a spinner in it', () => {
      const { del } = renderRemoving();
      expect(del.disabled).toBe(true);
      expect(del.querySelector('fd-spinner')).not.toBeNull();
    });

    it('titles the delete button with the removing label in place of its icon', () => {
      const { del } = renderRemoving();
      expect(del.getAttribute('title')).toBe(`Removing credential for ${SOURCE_URL}…`);
      expect(del.querySelector('svg')).toBeNull();
    });

    it('marks the edit button aria-disabled and ignores its clicks', () => {
      const { el, edited } = renderRemoving();
      const edit = el.querySelector<HTMLButtonElement>(`[aria-label="Replace credential for ${SOURCE_URL}"]`)!;
      edit.click();
      expect(edit.getAttribute('aria-disabled')).toBe('true');
      expect(edited).toEqual([]);
    });

    it('emits nothing when the disabled delete button is clicked', () => {
      const { del, removed } = renderRemoving();
      del.click();
      expect(removed).toEqual([]);
    });
  });

  it('links each declaring repository and caps the list at four', () => {
    const repositories = Array.from({ length: 6 }, (_, i) => ({ id: `r${i}`, slug: `acme/repo-${i}` }));
    const { el } = render({ sources: [makeSource({ repositories })] });

    const strip = el.querySelector(`[aria-label="Repositories declaring ${SOURCE_URL}"]`);
    expect(strip?.getAttribute('role')).toBe('group');
    expect(text(strip)).toContain('Declared by');
    const links = Array.from(strip?.querySelectorAll('a') ?? []);
    expect(links.map((a) => a.getAttribute('href'))).toEqual(['/settings/repositories/r0', '/settings/repositories/r1', '/settings/repositories/r2', '/settings/repositories/r3']);
    const overflow = strip?.querySelector('[role="img"]');
    expect(text(overflow ?? null)).toBe('+2');
    expect(overflow?.getAttribute('aria-label')).toBe('2 more repositories: acme/repo-4, acme/repo-5');
  });

  it('marks the row the deep link targets', () => {
    const { el } = render({
      sources: [makeSource(), makeSource({ id: 'x', url: OTHER_SOURCE_URL })],
      targetUrl: SOURCE_URL,
    });

    expect(el.querySelector(`#${packageSourceAnchorId(SOURCE_URL)}`)?.classList).toContain('package-source-list__row--targeted');
    expect(el.querySelector(`#${packageSourceAnchorId(OTHER_SOURCE_URL)}`)?.classList).not.toContain('package-source-list__row--targeted');
  });

  it('shows the access line with the check time and no status tag for a reachable source', () => {
    const { el } = render({ sources: [makeSource()] });

    expect(text(el.querySelector('.package-source-list__meta'))).toContain('Read via account acme-bot · gitlab.example.com · checked');
    expect(el.querySelector('time')?.getAttribute('datetime')).toBe('2026-11-16T10:00:00Z');
    expect(el.querySelector('.package-source-list__status')).toBeNull();
    expect(el.querySelector('.package-source-list__problem')).toBeNull();
  });

  it('shows when a reachable source became unreachable and when it blocks dispatch, in local time', () => {
    const { el } = render({ sources: [makeSource({ unreachable: GRACE })] });

    const grace = el.querySelector('.package-source-list__grace');
    const medium = (iso: string): string => formatDate(iso, 'medium', 'en-US').replace(/\s+/g, ' ');
    expect(text(grace)).toBe(
      `Unreachable since ${medium(GRACE.since)} (probe timed out); blocks dispatch at ${medium(GRACE.blocksAt)} if it continues.`,
    );
    expect(Array.from(grace!.querySelectorAll('time')).map((t) => t.getAttribute('datetime'))).toEqual([GRACE.since, GRACE.blocksAt]);
    expect(text(el.querySelector('.package-source-list__meta'))).toContain('Read via account acme-bot · gitlab.example.com · checked');
    expect(el.querySelector('.package-source-list__status')).toBeNull();
    expect(el.querySelector('.package-source-list__summary')).toBeNull();
    expect(el.querySelector('.package-source-list__problem')).toBeNull();
  });

  it('shows no unreachable line for a source that is not in its grace hour', () => {
    const { el } = render({ sources: [makeSource()] });
    expect(el.querySelector('.package-source-list__grace')).toBeNull();
  });

  it('hides the unreachable line while a check is pending', () => {
    const source = makeSource({ unreachable: GRACE });
    const { el } = render({
      sources: [source],
      pendingChecks: new Map([[source.id, { baseline: source.lastCheckedAt, action: 'saved' }]]),
    });
    expect(el.querySelector('.package-source-list__grace')).toBeNull();
  });

  it('shows an Unreadable tag and a problem block with a Replace credential button', () => {
    const source = makeSource({ status: UNREADABLE, credential: CREDENTIAL });
    const { fixture, el } = render({ sources: [source] });
    const emitted: PackageSource[] = [];
    fixture.componentInstance.editCredential.subscribe((s) => emitted.push(s));

    const problem = el.querySelector('.package-source-list__problem')!;
    const button = problem.querySelector<HTMLButtonElement>('button')!;
    button.click();

    expect(Array.from(el.querySelectorAll('.package-source-list__status')).map((t) => text(t))).toEqual(['Unreadable', 'Unreadable']);
    expect(problem.getAttribute('aria-label')).toBe(`Problem with ${SOURCE_URL}`);
    expect(text(problem)).toContain("Can't read this source with credential ci-reader (HTTP 401): service index returned 401.");
    expect(button.getAttribute('aria-label')).toBe(`Replace credential for ${SOURCE_URL}`);
    expect(emitted).toEqual([source]);
  });

  it('offers Add credential in the problem block when the unreadable source has none', () => {
    const { el } = render({ sources: [makeSource({ status: UNREADABLE })] });
    const button = el.querySelector('.package-source-list__problem button');
    expect(text(button)).toBe('Add credential');
  });

  it('shows a Not checked yet tag and no check time for an unchecked source', () => {
    const { el } = render({ sources: [makeSource({ status: { kind: 'unchecked' }, lastCheckedAt: null })] });

    expect(text(el.querySelector('.package-source-list__status'))).toBe('Not checked yet');
    expect(text(el.querySelector('.package-source-list__meta'))).toBe('No credential registered');
    expect(el.querySelector('time')).toBeNull();
    expect(el.querySelector('.package-source-list__problem')).toBeNull();
  });

  it('replaces the tag, access line and problem with the pending state while a saved credential is checked', () => {
    const source = makeSource({ status: UNREADABLE });
    const { el } = render({
      sources: [source],
      pendingChecks: new Map([[source.id, { baseline: source.lastCheckedAt, action: 'saved' }]]),
    });

    expect(text(el.querySelector('.package-source-list__status'))).toBe('Checking…');
    expect(el.querySelector('.package-source-list__status fd-spinner')).not.toBeNull();
    expect(text(el.querySelector('.package-source-list__meta'))).toBe('Credential saved — checking access…');
    expect(el.querySelector('time')).toBeNull();
    expect(el.querySelector('.package-source-list__problem')).toBeNull();
  });

  it('says the credential was removed while a removal is checked', () => {
    const source = makeSource();
    const { el } = render({
      sources: [source],
      pendingChecks: new Map([[source.id, { baseline: source.lastCheckedAt, action: 'removed' }]]),
    });
    expect(text(el.querySelector('.package-source-list__meta'))).toBe('Credential removed — checking access…');
  });
});
