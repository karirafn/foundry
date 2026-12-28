import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { SuggestionSheetComponent } from './suggestion-sheet';
import { IssueFiling, SuggestionDetail, SuggestionListItem } from '../suggestion.model';
import { buildDetail, buildItem } from '../testing/suggestion.fixture';
import {
  FakeSuggestionSignalR,
  provideFakeSuggestionSignalR,
} from '../testing/fake-suggestion-signalr';

@Component({
  imports: [SuggestionSheetComponent],
  template: `<fd-suggestion-sheet
    [suggestionId]="id()"
    [summary]="summary()"
    (changed)="changed.push($event)"
  />`,
})
class HostComponent {
  readonly id = signal('s-1');
  readonly summary = signal<SuggestionListItem | null>(buildItem());
  readonly changed: SuggestionListItem[] = [];
}

const FILED: IssueFiling = {
  status: 'filed',
  issueNumber: 77,
  issueUrl: 'https://github.com/acme/foundry/issues/77',
  message: null,
  reason: null,
};

async function setup(detail: SuggestionDetail = buildDetail(), filing: IssueFiling | null = null) {
  const hub = new FakeSuggestionSignalR();
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideFakeSuggestionSignalR(hub)],
  });
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(HostComponent);
  document.body.appendChild(fixture.nativeElement);
  fixture.detectChanges();
  http.expectOne('/api/suggestions/s-1').flush(detail);
  flushFiling(http, filing);
  await fixture.whenStable();
  const el = fixture.nativeElement as HTMLElement;
  return { fixture, http, hub, el, host: fixture.componentInstance };
}

function flushFiling(http: HttpTestingController, filing: IssueFiling | null, id = 's-1'): void {
  const req = http.expectOne(`/api/suggestions/${id}/issue`);
  if (filing === null) {
    req.flush({ title: 'Not Found', status: 404 }, { status: 404, statusText: 'Not Found' });
  } else {
    req.flush(filing);
  }
}

function button(el: HTMLElement, label: string): HTMLButtonElement | undefined {
  return Array.from(el.querySelectorAll<HTMLButtonElement>('button')).find(
    (b) => b.closest('dialog') === null && b.textContent?.trim() === label,
  );
}

function text(el: HTMLElement): string {
  return (el.textContent ?? '').replace(/\s+/g, ' ');
}

describe('SuggestionSheetComponent', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('labels the reasons as the role reasoning and lists criteria and files', async () => {
    // Act
    const { el } = await setup();

    // Assert
    expect(el.querySelector('#suggestion-reasoning-heading')?.textContent?.trim()).toBe(
      "The role's reasoning",
    );
    expect(text(el)).toContain('Rate budget reads hit the provider on every poll.');
    expect(text(el)).toContain('Cache the budget for one poll interval.');
    expect(
      Array.from(el.querySelectorAll('.suggestion-sheet__list li')).map((li) => li.textContent?.trim()),
    ).toEqual([
      'A poll reads the budget at most once',
      'The cache expires after the interval',
      'src/Modules/Monitoring/RateBudget.cs',
    ]);
  });

  it('shows each cited metric as value / denominator, or the value alone', async () => {
    // Act
    const { el } = await setup();

    // Assert
    const figures = Array.from(
      el.querySelectorAll('.suggestion-sheet__metric .suggestion-sheet__figure'),
    ).map((f) => f.textContent?.trim());
    expect(figures).toEqual(['3 / 120', '1.5']);
    expect(text(el)).toContain('Polls that hit the rate limit');
  });

  it('lists sightings with the role and a link to the run\'s transcript, or a dash', async () => {
    // Act
    const { el } = await setup();

    // Assert
    const sightings = Array.from(el.querySelectorAll('.suggestion-sheet__sighting'));
    expect(sightings).toHaveLength(2);
    expect(text(sightings[0] as HTMLElement)).toContain('Retrospective');
    expect(sightings[0].querySelector('fd-transcript-link button')?.textContent?.trim()).toBe('Audit transcript');
    expect(text(sightings[1] as HTMLElement)).toContain('—');
    expect(sightings[1].querySelector('fd-transcript-link')).toBeNull();
    expect(text(sightings[1] as HTMLElement)).toContain('Not counted');
  });

  it('shows the measurement outcome, window and each entry before and after', async () => {
    // Arrange
    const detail = buildDetail({
      state: 'measured',
      measurement: {
        outcome: 'helped',
        afterWindowStart: '2026-11-10T00:00:00Z',
        afterWindowEnd: '2026-11-24T00:00:00Z',
        entries: [
          {
            label: 'Rate-limited polls',
            definition: 'Polls that hit the rate limit',
            decides: true,
            beforeValue: 3,
            beforeDenominator: 120,
            afterValue: 0,
            afterDenominator: 118,
          },
        ],
      },
    });

    // Act
    const { el } = await setup(detail);

    // Assert
    const section = el.querySelector(
      '[aria-labelledby="suggestion-measurement-heading"]',
    ) as HTMLElement;
    expect(text(section)).toContain('Outcome: Helped');
    expect(text(section)).toContain('Decides the outcome');
    expect(Array.from(section.querySelectorAll('dd')).map((d) => d.textContent?.trim())).toEqual([
      '3 / 120',
      '0 / 118',
    ]);
    expect(text(section)).toContain('2026');
  });

  it('renders model text as text, never as markup', async () => {
    // Act
    const { el } = await setup(buildDetail({ summary: '<script>alert(1)</script><b>bold</b>' }));

    // Assert
    expect(el.querySelector('script, b')).toBeNull();
    expect(text(el)).toContain('<script>alert(1)</script><b>bold</b>');
  });

  it('offers Create issue and Dismiss only while the suggestion is open', async () => {
    // Act
    const open = await setup();
    const openHasActions = !!button(open.el, 'Create issue') && !!button(open.el, 'Dismiss');
    TestBed.resetTestingModule();
    const dismissed = await setup(buildDetail({ state: 'dismissed' }));
    dismissed.host.summary.set(buildItem({ state: 'dismissed' }));
    await dismissed.fixture.whenStable();

    // Assert
    expect(openHasActions).toBe(true);
    expect(button(dismissed.el, 'Create issue')).toBeUndefined();
    expect(button(dismissed.el, 'Dismiss')).toBeUndefined();
  });

  it('offers no Create issue while the suggestion is in vetting', async () => {
    // Act
    const vetting = await setup(buildDetail({ state: 'vetting' }));
    vetting.host.summary.set(buildItem({ state: 'vetting' }));
    await vetting.fixture.whenStable();

    // Assert
    expect(text(vetting.el)).toContain('Vetting');
    expect(button(vetting.el, 'Create issue')).toBeUndefined();
  });

  it('previews the issue, posts the edited draft, then shows the filing status', async () => {
    // Arrange
    const { fixture, http, el } = await setup();

    // Act
    button(el, 'Create issue')!.click();
    http
      .expectOne('/api/suggestions/s-1/issue-preview')
      .flush({ title: 'Preview title', body: 'Preview body' });
    await fixture.whenStable();
    const dialog = el.querySelector('fd-issue-preview-dialog dialog') as HTMLDialogElement;
    const dialogOpened = dialog.open;
    const title = dialog.querySelector('input')!;
    title.value = 'Edited';
    title.dispatchEvent(new Event('input'));
    dialog.querySelector('form')!.dispatchEvent(new Event('submit'));
    const post = http.expectOne('/api/suggestions/s-1/issue');
    post.flush(null, { status: 202, statusText: 'Accepted' });
    await fixture.whenStable();
    const requestedText = text(el.querySelector('.suggestion-sheet__filing') as HTMLElement);
    const disabledWhileRequested = button(el, 'Create issue')!.disabled;
    flushFiling(http, FILED);
    await fixture.whenStable();

    // Assert
    expect(dialogOpened).toBe(true);
    expect(post.request.body).toEqual({ title: 'Edited', body: 'Preview body' });
    expect(dialog.open).toBe(false);
    expect(requestedText).toContain('Filing the issue');
    expect(disabledWhileRequested).toBe(true);
    const link = el.querySelector<HTMLAnchorElement>('.suggestion-sheet__filing a')!;
    expect(link.href).toBe('https://github.com/acme/foundry/issues/77');
    expect(link.textContent?.trim()).toBe('#77');
  });

  it.each([409, 422])(
    'keeps the preview open and shows the problem detail of a %i',
    async (status) => {
      // Arrange
      const { fixture, http, el } = await setup();
      button(el, 'Create issue')!.click();
      http.expectOne('/api/suggestions/s-1/issue-preview').flush({ title: 'T', body: 'B' });
      await fixture.whenStable();
      const dialog = el.querySelector('fd-issue-preview-dialog dialog') as HTMLDialogElement;

      // Act
      dialog.querySelector('form')!.dispatchEvent(new Event('submit'));
      http
        .expectOne('/api/suggestions/s-1/issue')
        .flush({ detail: 'No Foundry repository is set' }, { status, statusText: 'Error' });
      await fixture.whenStable();

      // Assert
      expect(dialog.open).toBe(true);
      expect(dialog.querySelector('[role="alert"]')?.textContent?.trim()).toBe(
        'No Foundry repository is set',
      );
    },
  );

  it('shows a filing without the trigger label with its link and remedy', async () => {
    // Act
    const { el } = await setup(buildDetail(), {
      ...FILED,
      status: 'filed_without_trigger_label',
      message: 'Add the foundry label to the issue so Foundry picks it up',
    });

    // Assert
    const filing = el.querySelector('.suggestion-sheet__filing') as HTMLElement;
    expect(text(filing)).toContain('filed without trigger label');
    expect(text(filing)).toContain('Add the foundry label to the issue so Foundry picks it up');
    expect(filing.querySelector('a')?.getAttribute('href')).toBe(
      'https://github.com/acme/foundry/issues/77',
    );
  });

  it('shows the reason of a failed filing and allows another attempt', async () => {
    // Act
    const { el } = await setup(buildDetail(), {
      status: 'failed',
      issueNumber: null,
      issueUrl: null,
      message: null,
      reason: 'The token cannot create issues',
    });

    // Assert
    expect(text(el.querySelector('.suggestion-sheet__filing') as HTMLElement)).toContain(
      'The token cannot create issues',
    );
    expect(button(el, 'Create issue')!.disabled).toBe(false);
  });

  it('does not link a filed issue URL that is not https', async () => {
    // Act
    const { el } = await setup(buildDetail(), { ...FILED, issueUrl: 'javascript:alert(1)' });

    // Assert
    expect(el.querySelector('.suggestion-sheet__filing a')).toBeNull();
  });

  it('refetches the detail and the filing status when its suggestion is updated, without moving focus', async () => {
    // Arrange
    const { fixture, http, hub, el } = await setup();
    const dismissButton = button(el, 'Dismiss')!;
    dismissButton.focus();

    // Act
    hub.updated.next(buildItem({ id: 'other' }));
    hub.updated.next(buildItem({ sightings: 3 }));
    http.expectOne('/api/suggestions/s-1').flush(buildDetail({ sightings: 3 }));
    flushFiling(http, { ...FILED, status: 'failed', issueUrl: null, reason: 'Rate limited' });
    await fixture.whenStable();

    // Assert
    const sightings = Array.from(el.querySelectorAll('dt')).find(
      (dt) => dt.textContent === 'Sightings',
    )!;
    expect(sightings.nextElementSibling?.textContent?.trim()).toBe('3');
    expect(text(el)).toContain('Rate limited');
    expect(document.activeElement).toBe(dismissButton);
  });

  it('dismisses with the reason, reports the change and refetches', async () => {
    // Arrange
    const { fixture, http, el, host } = await setup();
    button(el, 'Dismiss')!.click();
    await fixture.whenStable();
    const dialog = el.querySelector('fd-dismiss-dialog dialog') as HTMLDialogElement;
    const reason = dialog.querySelector('textarea')!;
    reason.value = ' Not worth it ';
    reason.dispatchEvent(new Event('input'));

    // Act
    dialog.querySelector('form')!.dispatchEvent(new Event('submit'));
    const post = http.expectOne('/api/suggestions/s-1/dismiss');
    const updated = buildItem({ state: 'dismissed', stateReason: 'Not worth it' });
    post.flush(updated);
    http.expectOne('/api/suggestions/s-1').flush(buildDetail({ state: 'dismissed' }));
    await fixture.whenStable();

    // Assert
    expect(post.request.body).toEqual({ reason: 'Not worth it' });
    expect(host.changed).toEqual([updated]);
    expect(dialog.open).toBe(false);
  });

  it('shows the problem detail when the suggestion is no longer open (409)', async () => {
    // Arrange
    const { fixture, http, el } = await setup();
    button(el, 'Dismiss')!.click();
    await fixture.whenStable();
    const dialog = el.querySelector('fd-dismiss-dialog dialog') as HTMLDialogElement;
    const reason = dialog.querySelector('textarea')!;
    reason.value = 'Duplicate';
    reason.dispatchEvent(new Event('input'));

    // Act
    dialog.querySelector('form')!.dispatchEvent(new Event('submit'));
    http
      .expectOne('/api/suggestions/s-1/dismiss')
      .flush(
        { detail: 'The suggestion is issue_created, not open' },
        { status: 409, statusText: 'Conflict' },
      );
    http.expectOne('/api/suggestions/s-1').flush(buildDetail({ state: 'issue_created' }));
    await fixture.whenStable();

    // Assert
    expect(dialog.querySelector('[role="alert"]')?.textContent?.trim()).toBe(
      'The suggestion is issue_created, not open',
    );
  });

  it('says so when the suggestion no longer exists', async () => {
    // Arrange
    const hub = new FakeSuggestionSignalR();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideFakeSuggestionSignalR(hub),
      ],
    });
    const http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(HostComponent);
    fixture.detectChanges();

    // Act
    http.expectOne('/api/suggestions/s-1').flush({}, { status: 404, statusText: 'Not Found' });
    flushFiling(http, null);
    await fixture.whenStable();

    // Assert
    expect(text(fixture.nativeElement)).toContain('This suggestion no longer exists.');
    expect((fixture.nativeElement as HTMLElement).querySelector('fd-load-error')).toBeNull();
  });

  it('shows the load error with a Retry that loads the suggestion again', async () => {
    // Arrange
    const hub = new FakeSuggestionSignalR();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideFakeSuggestionSignalR(hub),
      ],
    });
    const http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(HostComponent);
    const el = fixture.nativeElement as HTMLElement;
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
    fixture.detectChanges();
    http.expectOne('/api/suggestions/s-1').flush('boom', { status: 500, statusText: 'Server Error' });
    flushFiling(http, null);
    await fixture.whenStable();
    fixture.detectChanges();

    // Assert
    expect(el.querySelector('fd-load-error [role="alert"]')?.textContent).toContain("Couldn't load the suggestion.");

    // Act
    el.querySelector<HTMLButtonElement>('fd-load-error button')!.click();

    // Assert
    http.expectOne('/api/suggestions/s-1');
  });

  it('loads the other suggestion when the sheet swaps to it', async () => {
    // Arrange
    const { fixture, http, el, host } = await setup();

    // Act
    host.id.set('s-2');
    host.summary.set(buildItem({ id: 's-2', title: 'Second suggestion' }));
    fixture.detectChanges();
    http
      .expectOne('/api/suggestions/s-2')
      .flush(buildDetail({ id: 's-2', title: 'Second suggestion' }));
    flushFiling(http, null, 's-2');
    await fixture.whenStable();

    // Assert
    expect(el.querySelector('#suggestion-sheet-title')?.textContent?.trim()).toBe('Second suggestion');
    expect(document.activeElement?.id).toBe('suggestion-sheet-title');
  });
});
