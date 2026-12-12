import { getFailureCategoryDisplay } from '../../shared/utils/failure-category';

// Human-readable labels for a review that failed open (reviewOutcome / reviewSkippedReason, ADR 0113).
// The reason is the review run's failure category token, so it reads like that category's badge.
// Unknown values fall back to the raw wire text so a newer backend never renders blank.

export function formatReviewSkippedReason(reason: string | null | undefined): string | null {
  if (reason == null || reason === '') {
    return null;
  }
  return getFailureCategoryDisplay(reason)?.label.toLowerCase() ?? reason;
}
