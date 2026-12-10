// Hand-written: the status is a discriminated union the OpenAPI generator cannot express.
// Update these types when the GET /api/package-sources contract changes.

export interface PackageSourceRepository {
  id: string;
  slug: string;
}

export interface PackageSourceCredential {
  username: string;
  updatedAt: string;
}

export type PackageSourceStatus =
  | { kind: 'reachableViaCredential' }
  | { kind: 'reachableViaAccount'; accountName: string; host: string }
  | { kind: 'reachableAnonymously' }
  | { kind: 'unreadable'; httpStatus: number | null; reason: string }
  | { kind: 'unchecked' };

export type PackageSourceStatusKind = PackageSourceStatus['kind'];

/**
 * A reachable source whose latest checks timed out or got 5xx/429: it keeps its last result until `blocksAt`
 * (since + one hour), after which it turns unreadable and blocks dispatch.
 */
export interface PackageSourceUnreachable {
  since: string;
  reason: string;
  blocksAt: string;
}

export interface PackageSource {
  id: string;
  url: string;
  repositories: PackageSourceRepository[];
  status: PackageSourceStatus;
  lastCheckedAt: string | null;
  credential: PackageSourceCredential | null;
  /** Non-null only while the status is a reachable kind. */
  unreachable: PackageSourceUnreachable | null;
}

export interface SaveCredentialRequest {
  username: string;
  token: string;
}

export type CredentialField = 'username' | 'token';

export type CredentialFieldErrors = Partial<Record<CredentialField, string>>;

export type PendingCheckAction = 'saved' | 'removed';

export interface PendingCheck {
  baseline: string | null;
  action: PendingCheckAction;
}

export const USERNAME_MAX_LENGTH = 255;
export const TOKEN_MAX_LENGTH = 2048;

const UNREADABLE_RULE_PREFIX = 'package-source-unreadable:';
const UNREACHABLE_GRACE_RULE_PREFIX = 'package-source-unreachable-grace:';

/** The DOM id of a source's card. Every anchor read and write goes through this function. */
export function packageSourceAnchorId(url: string): string {
  // FNV-1a, 32-bit: stable across sessions and short enough for an id.
  let hash = 0x811c9dc5;
  for (let i = 0; i < url.length; i++) {
    hash ^= url.charCodeAt(i);
    hash = Math.imul(hash, 0x01000193);
  }
  return `package-source-${(hash >>> 0).toString(36)}`;
}

/** The source URL an eligibility violation rule names, or null when the rule is about something else. */
export function unreadablePackageSourceUrl(rule: string): string | null {
  return rule.startsWith(UNREADABLE_RULE_PREFIX) ? rule.slice(UNREADABLE_RULE_PREFIX.length) : null;
}

/** The source URL an eligibility warning rule names, or null when the rule is about something else. */
export function unreachableGracePackageSourceUrl(rule: string): string | null {
  return rule.startsWith(UNREACHABLE_GRACE_RULE_PREFIX) ? rule.slice(UNREACHABLE_GRACE_RULE_PREFIX.length) : null;
}

export function isReachable(status: PackageSourceStatus): boolean {
  switch (status.kind) {
    case 'reachableViaCredential':
    case 'reachableViaAccount':
    case 'reachableAnonymously':
      return true;
    case 'unreadable':
    case 'unchecked':
      return false;
    default:
      return assertNever(status);
  }
}

/** The announcement for a source whose pending check resolved. */
export function resolvedAnnouncement(source: PackageSource): string {
  const status = source.status;
  switch (status.kind) {
    case 'reachableViaCredential':
      return `${source.url} is reachable with credential ${source.credential?.username ?? ''}.`;
    case 'reachableViaAccount':
      return `${source.url} is reachable with account ${status.accountName} · ${status.host}.`;
    case 'reachableAnonymously':
      return `${source.url} is reachable without a credential.`;
    case 'unreadable':
      return status.httpStatus !== null
        ? `${source.url} is still unreadable: HTTP ${status.httpStatus}.`
        : `${source.url} is still unreadable: ${status.reason}.`;
    case 'unchecked':
      return `${source.url} has not been checked yet.`;
    default:
      return assertNever(status);
  }
}

export type PackageSourceStatusTag =
  | { readonly kind: 'unreadable'; readonly label: 'Unreadable'; readonly tone: 'error' }
  | { readonly kind: 'unchecked'; readonly label: 'Not checked yet'; readonly tone: 'neutral' }
  | { readonly kind: 'checking'; readonly label: 'Checking…'; readonly tone: 'neutral' };

const UNREADABLE_TAG: PackageSourceStatusTag = { kind: 'unreadable', label: 'Unreadable', tone: 'error' };
const UNCHECKED_TAG: PackageSourceStatusTag = { kind: 'unchecked', label: 'Not checked yet', tone: 'neutral' };
const CHECKING_TAG: PackageSourceStatusTag = { kind: 'checking', label: 'Checking…', tone: 'neutral' };

/** The one status tag a source row shows, or null when the source is reachable and nothing needs attention. */
export function packageSourceStatusTag(source: PackageSource, pending: PendingCheck | null): PackageSourceStatusTag | null {
  if (pending !== null) {
    return CHECKING_TAG;
  }
  const status = source.status;
  switch (status.kind) {
    case 'unreadable':
      return UNREADABLE_TAG;
    case 'unchecked':
      return UNCHECKED_TAG;
    case 'reachableViaCredential':
    case 'reachableViaAccount':
    case 'reachableAnonymously':
      return null;
    default:
      return assertNever(status);
  }
}

export interface PackageSourceAccess {
  readonly text: string;
  /** The time of the last check, which the row formats; null when the source was never checked. */
  readonly checkedAt: string | null;
}

export function packageSourceAccess(source: PackageSource): PackageSourceAccess {
  const status = source.status;
  const credential = source.credential;
  const checkedAt = source.lastCheckedAt;
  switch (status.kind) {
    case 'reachableViaAccount':
      return { text: `Read via account ${status.accountName} · ${status.host}`, checkedAt };
    case 'reachableAnonymously':
      return { text: 'No credential needed', checkedAt };
    case 'reachableViaCredential':
    case 'unreadable':
    case 'unchecked':
      return {
        text: credential !== null ? `Credential ${credential.username}` : 'No credential registered',
        checkedAt,
      };
    default:
      return assertNever(status);
  }
}

export interface PackageSourceProblem {
  readonly message: string;
  /** Visible button text; the button's aria-label is `${actionLabel} for ${source.url}`. */
  readonly actionLabel: 'Replace credential' | 'Add credential';
}

const UNREADABLE_CONSEQUENCE = 'Repositories that declare it dispatch nothing. Foundry retries automatically after 15 minutes.';

export function packageSourceProblem(source: PackageSource): PackageSourceProblem | null {
  const status = source.status;
  if (status.kind !== 'unreadable') {
    return null;
  }
  const credential = source.credential;
  const cause =
    status.httpStatus === null
      ? `Can't reach this source: ${status.reason}.`
      : `Can't read this source${credential ? ` with credential ${credential.username}` : ''} (HTTP ${status.httpStatus}): ${status.reason}.`;
  return {
    message: `${cause} ${UNREADABLE_CONSEQUENCE}`,
    actionLabel: credential ? 'Replace credential' : 'Add credential',
  };
}

export function validateCredential(request: SaveCredentialRequest): CredentialFieldErrors {
  const errors: CredentialFieldErrors = {};
  if (request.username.length === 0) {
    errors.username = 'Username is required.';
  } else if (request.username.length > USERNAME_MAX_LENGTH) {
    errors.username = `Username must be ${USERNAME_MAX_LENGTH} characters or fewer.`;
  }
  if (request.token.length === 0) {
    errors.token = 'Token is required.';
  } else if (request.token.length > TOKEN_MAX_LENGTH) {
    errors.token = `Token must be ${TOKEN_MAX_LENGTH} characters or fewer.`;
  }
  return errors;
}

export function assertNever(value: never): never {
  throw new Error(`Unhandled package source status: ${JSON.stringify(value)}`);
}
