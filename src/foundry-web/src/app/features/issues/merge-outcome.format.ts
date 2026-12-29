// Human-readable labels for Foundry's own merge after checks pass (mergeOutcome / mergeSkippedReason, ADR 0105).
// Unknown values fall back to the raw wire text so a newer backend never renders blank.

const MERGE_SKIPPED_REASON_LABELS: Record<string, string> = {
  not_mergeable: 'not mergeable',
  unauthorized: 'no merge permission',
  head_moved: 'branch moved after checks',
  provider_error: 'provider error',
  fell_behind: 'fell behind',
  catch_up_failed: 'catch-up failed',
  ci_files: 'changes CI files',
  agent_files: 'changes agent instructions',
  person_merged_paths: 'changes paths you merge',
};

export function formatMergeSkippedReason(reason: string | null | undefined): string | null {
  if (reason == null || reason === '') {
    return null;
  }
  return MERGE_SKIPPED_REASON_LABELS[reason] ?? reason;
}
