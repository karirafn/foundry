import {
  isReachable,
  packageSourceAccess,
  packageSourceProblem,
  packageSourceStatusTag,
  packageSourceAnchorId,
  resolvedAnnouncement,
  unreachableGracePackageSourceUrl,
  unreadablePackageSourceUrl,
  validateCredential,
} from './package-source.model';
import { OTHER_SOURCE_URL, SOURCE_URL, makeSource } from '../testing/package-source.fixture';

describe('packageSourceAnchorId', () => {
  it('returns the same id for the same URL', () => {
    expect(packageSourceAnchorId(SOURCE_URL)).toBe(packageSourceAnchorId(SOURCE_URL));
  });

  it('returns different ids for different URLs', () => {
    expect(packageSourceAnchorId(SOURCE_URL)).not.toBe(packageSourceAnchorId(OTHER_SOURCE_URL));
  });

  it('returns an id usable as a CSS id selector', () => {
    expect(packageSourceAnchorId(SOURCE_URL)).toMatch(/^package-source-[0-9a-z]+$/);
  });
});

describe('unreadablePackageSourceUrl', () => {
  it('returns the URL a package-source-unreadable rule names', () => {
    expect(unreadablePackageSourceUrl(`package-source-unreadable:${SOURCE_URL}`)).toBe(SOURCE_URL);
  });

  it('returns null for any other rule', () => {
    expect(unreadablePackageSourceUrl('nuget-config-invalid')).toBeNull();
  });
});

describe('unreachableGracePackageSourceUrl', () => {
  it('returns the URL a package-source-unreachable-grace rule names', () => {
    expect(unreachableGracePackageSourceUrl(`package-source-unreachable-grace:${SOURCE_URL}`)).toBe(SOURCE_URL);
  });

  it('returns null for an unreadable rule', () => {
    expect(unreachableGracePackageSourceUrl(`package-source-unreadable:${SOURCE_URL}`)).toBeNull();
    expect(unreadablePackageSourceUrl(`package-source-unreachable-grace:${SOURCE_URL}`)).toBeNull();
  });
});

describe('validateCredential', () => {
  it('accepts a non-empty username and token without trimming', () => {
    expect(validateCredential({ username: ' ', token: ' ' })).toEqual({});
  });

  it('requires both fields', () => {
    expect(validateCredential({ username: '', token: '' })).toEqual({
      username: 'Username is required.',
      token: 'Token is required.',
    });
  });

  it('accepts the maximum lengths', () => {
    expect(validateCredential({ username: 'u'.repeat(255), token: 't'.repeat(2048) })).toEqual({});
  });

  it('rejects values over the maximum lengths', () => {
    expect(validateCredential({ username: 'u'.repeat(256), token: 't'.repeat(2049) })).toEqual({
      username: 'Username must be 255 characters or fewer.',
      token: 'Token must be 2048 characters or fewer.',
    });
  });
});

describe('isReachable', () => {
  it('is true for each reachable kind', () => {
    expect(isReachable({ kind: 'reachableViaCredential' })).toBe(true);
    expect(isReachable({ kind: 'reachableViaAccount', accountName: 'a', host: 'h' })).toBe(true);
    expect(isReachable({ kind: 'reachableAnonymously' })).toBe(true);
  });

  it('is false for unreadable and unchecked', () => {
    expect(isReachable({ kind: 'unreadable', httpStatus: 401, reason: 'r' })).toBe(false);
    expect(isReachable({ kind: 'unchecked' })).toBe(false);
  });
});

describe('resolvedAnnouncement', () => {
  it('names the credential for reachableViaCredential', () => {
    const source = makeSource({
      status: { kind: 'reachableViaCredential' },
      credential: { username: 'ci-reader', updatedAt: '2026-11-16T10:00:00Z' },
    });
    expect(resolvedAnnouncement(source)).toBe(`${SOURCE_URL} is reachable with credential ci-reader.`);
  });

  it('names the account and host for reachableViaAccount', () => {
    expect(resolvedAnnouncement(makeSource())).toBe(
      `${SOURCE_URL} is reachable with account acme-bot · gitlab.example.com.`,
    );
  });

  it('says no credential for reachableAnonymously', () => {
    expect(resolvedAnnouncement(makeSource({ status: { kind: 'reachableAnonymously' } }))).toBe(
      `${SOURCE_URL} is reachable without a credential.`,
    );
  });

  it('names the HTTP status when unreadable with one', () => {
    const source = makeSource({ status: { kind: 'unreadable', httpStatus: 401, reason: 'service index returned 401' } });
    expect(resolvedAnnouncement(source)).toBe(`${SOURCE_URL} is still unreadable: HTTP 401.`);
  });

  it('names the reason when unreadable without a status', () => {
    const source = makeSource({ status: { kind: 'unreadable', httpStatus: null, reason: 'probe timed out' } });
    expect(resolvedAnnouncement(source)).toBe(`${SOURCE_URL} is still unreadable: probe timed out.`);
  });
});

const CREDENTIAL = { username: 'ci-reader', updatedAt: '2026-11-16T09:00:00Z' };
const UNREADABLE = { kind: 'unreadable', httpStatus: 401, reason: 'service index returned 401' } as const;
const CONSEQUENCE = 'Repositories that declare it dispatch nothing. Foundry retries automatically after 15 minutes.';

describe('packageSourceStatusTag', () => {
  it.each([
    { kind: 'reachableViaCredential' },
    { kind: 'reachableViaAccount', accountName: 'acme-bot', host: 'gitlab.example.com' },
    { kind: 'reachableAnonymously' },
  ] as const)('returns null for $kind', (status) => {
    expect(packageSourceStatusTag(makeSource({ status }), null)).toBeNull();
  });

  it('returns an error tag for unreadable', () => {
    expect(packageSourceStatusTag(makeSource({ status: UNREADABLE }), null)).toEqual({
      kind: 'unreadable',
      label: 'Unreadable',
      tone: 'error',
    });
  });

  it('returns a neutral tag for unchecked', () => {
    expect(packageSourceStatusTag(makeSource({ status: { kind: 'unchecked' } }), null)).toEqual({
      kind: 'unchecked',
      label: 'Not checked yet',
      tone: 'neutral',
    });
  });

  it.each([{ kind: 'unreadable', httpStatus: null, reason: 'r' }, { kind: 'reachableAnonymously' }] as const)(
    'returns the checking tag while a check is pending for $kind',
    (status) => {
      expect(packageSourceStatusTag(makeSource({ status }), { baseline: null, action: 'saved' })).toEqual({
        kind: 'checking',
        label: 'Checking…',
        tone: 'neutral',
      });
    },
  );
});

describe('packageSourceAccess', () => {
  it('names the account and host for reachableViaAccount', () => {
    expect(packageSourceAccess(makeSource()).text).toBe('Read via account acme-bot · gitlab.example.com');
  });

  it('names the credential for reachableViaCredential', () => {
    const source = makeSource({ status: { kind: 'reachableViaCredential' }, credential: CREDENTIAL });
    expect(packageSourceAccess(source).text).toBe('Credential ci-reader');
  });

  it('says no credential is needed for reachableAnonymously', () => {
    expect(packageSourceAccess(makeSource({ status: { kind: 'reachableAnonymously' } })).text).toBe('No credential needed');
  });

  it.each([UNREADABLE, { kind: 'unchecked' }] as const)('names the credential for $kind with one', (status) => {
    expect(packageSourceAccess(makeSource({ status, credential: CREDENTIAL })).text).toBe('Credential ci-reader');
  });

  it.each([UNREADABLE, { kind: 'unchecked' }] as const)('says none is registered for $kind without one', (status) => {
    expect(packageSourceAccess(makeSource({ status })).text).toBe('No credential registered');
  });

  it('returns the last check time, or null when never checked', () => {
    expect(packageSourceAccess(makeSource({ lastCheckedAt: '2026-11-16T10:00:00Z' })).checkedAt).toBe('2026-11-16T10:00:00Z');
    expect(packageSourceAccess(makeSource({ lastCheckedAt: null })).checkedAt).toBeNull();
  });
});

describe('packageSourceProblem', () => {
  it.each([
    { kind: 'reachableViaCredential' },
    { kind: 'reachableViaAccount', accountName: 'a', host: 'h' },
    { kind: 'reachableAnonymously' },
    { kind: 'unchecked' },
  ] as const)('returns null for $kind', (status) => {
    expect(packageSourceProblem(makeSource({ status }))).toBeNull();
  });

  it('explains an HTTP failure with the credential and offers Replace credential', () => {
    const source = makeSource({
      status: { kind: 'unreadable', httpStatus: 403, reason: 'search returned 403' },
      credential: CREDENTIAL,
    });
    expect(packageSourceProblem(source)).toEqual({
      message: `Can't read this source with credential ci-reader (HTTP 403): search returned 403. ${CONSEQUENCE}`,
      actionLabel: 'Replace credential',
    });
  });

  it('explains an HTTP failure without a credential and offers Add credential', () => {
    expect(packageSourceProblem(makeSource({ status: UNREADABLE }))).toEqual({
      message: `Can't read this source (HTTP 401): service index returned 401. ${CONSEQUENCE}`,
      actionLabel: 'Add credential',
    });
  });

  it('explains a transport failure without a status', () => {
    const source = makeSource({ status: { kind: 'unreadable', httpStatus: null, reason: 'probe timed out' } });
    expect(packageSourceProblem(source)?.message).toBe(`Can't reach this source: probe timed out. ${CONSEQUENCE}`);
  });
});
