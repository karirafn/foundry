/** One fact a post-mortem cited, as it stood when cited. */
export interface DiagnosisEvidence {
  readonly entryId: string;
  readonly definition: string;
  readonly value: number | null;
  readonly runIds: readonly string[];
}

/** A finished issue's newest post-mortem diagnosis. Summary and friction are model text: render as text only. */
export interface Diagnosis {
  readonly issueId: string;
  readonly workerRunId: string;
  readonly category: string;
  readonly summary: string;
  readonly evidence: readonly DiagnosisEvidence[];
  readonly friction: readonly string[];
  readonly diagnosedAt: string;
}

/** What a diagnosis lookup found: a stored diagnosis, none yet, or a failed request. */
export type DiagnosisLookup =
  | { readonly kind: 'found'; readonly diagnosis: Diagnosis }
  | { readonly kind: 'none' }
  | { readonly kind: 'failed' };
