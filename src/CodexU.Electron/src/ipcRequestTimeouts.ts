const DEFAULT_REQUEST_TIMEOUT_MS = 30_000;
const SETTINGS_UPDATE_REQUEST_TIMEOUT_MS = 60_000;

// The sidecar owns the native dialog deadlines and commits local file operations.
// Losing the outer request while a dialog or a write is pending would report a
// failure even if the operation subsequently succeeds. Process exit still rejects it.
const AWAIT_OPERATION_RESULT = new Set([
  'data.backup', 'data.restore', 'data.clearHistory', 'data.exportAggregates',
  'diagnostics.export', 'diagnostics.rebuildIndex', 'rates.export', 'rates.import', 'rates.reset',
]);

/**
 * A startup-setting mutation can consume one 25-second native-host deadline,
 * then another 25-second deadline while compensating an uncertain failure.
 * Keep ten seconds beyond that nested budget for Sidecar dispatch and storage.
 */
export function requestTimeoutForMethod(method: string): number | null {
  if (AWAIT_OPERATION_RESULT.has(method)) return null;
  // Allow the native open dialog its full five-minute host RPC deadline.
  if (method === 'settings.pickClaudeTranscript') return 310_000;
  if (method === 'settings.update') return SETTINGS_UPDATE_REQUEST_TIMEOUT_MS;
  if (method === 'usage.getCombined') return 300_000;
  if (method.startsWith('usage.') || method === 'runtime.select') return 120_000;
  return DEFAULT_REQUEST_TIMEOUT_MS;
}
