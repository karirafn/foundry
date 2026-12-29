export type ResolvedOutcome = 'all' | 'merged' | 'closed';

// ASCII-only lowercasing, as the server's LIKE folds ASCII letters only.
function lowerAscii(text: string): string {
  return text.replace(/[A-Z]/g, (c) => c.toLowerCase());
}

/** Mirrors the server's History filters for an issue that completes while they are set. */
export function matchesResolvedFilters(issue: { title: string; issueNumber: number | string; pullRequestMerged?: boolean | null }, search: string, outcome: ResolvedOutcome): boolean {
  if (outcome === 'merged' && issue.pullRequestMerged !== true) {
    return false;
  }
  if (outcome === 'closed' && issue.pullRequestMerged === true) {
    return false;
  }
  const text = search.trim();
  if (text === '') {
    return true;
  }
  if (lowerAscii(issue.title).includes(lowerAscii(text))) {
    return true;
  }
  const digits = text.startsWith('#') ? text.slice(1) : text;
  return /^[0-9]+$/.test(digits) && Number(digits) <= 2147483647 && Number(digits) === Number(issue.issueNumber);
}
