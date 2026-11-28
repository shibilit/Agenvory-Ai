/** Shared formatting. Every one of these exists because a naive render was misleading. */

/**
 * Money, or an explicit "not priced".
 *
 * Null means the API could not price a model, not that something was free. Rendering
 * null as $0.00 would understate a bill, which is the one mistake this field exists to
 * prevent — so it has to read as absent.
 */
export function formatCost(usd: number | null | undefined): string {
  if (usd === null || usd === undefined) {
    return "not priced";
  }

  if (usd === 0) {
    return "$0.00";
  }

  // Four decimals: a single cheap call costs well under a cent, and $0.00 against a
  // real call looks like a bug.
  return usd < 0.01 ? `$${usd.toFixed(4)}` : `$${usd.toFixed(2)}`;
}

export function formatTokens(tokens: number | null | undefined): string {
  if (!tokens) {
    return "0";
  }

  return tokens.toLocaleString("en-US");
}

export function formatDuration(ms: number | null | undefined): string {
  if (!ms || ms < 0) {
    return "—";
  }

  if (ms < 1000) {
    return `${ms}ms`;
  }

  const seconds = ms / 1000;

  if (seconds < 60) {
    return `${seconds.toFixed(1)}s`;
  }

  const minutes = Math.floor(seconds / 60);
  const remainder = Math.round(seconds % 60);

  return `${minutes}m ${remainder}s`;
}

/**
 * A timestamp as "x ago", falling back to the date once that stops being useful.
 *
 * Rendered on the client only. Formatting a relative time on the server and hydrating
 * it produces a mismatch warning and, worse, a time that is wrong by however long the
 * page sat in a cache.
 */
export function formatRelative(iso: string | null | undefined): string {
  if (!iso) {
    return "—";
  }

  const then = new Date(iso).getTime();

  if (Number.isNaN(then)) {
    return "—";
  }

  const seconds = Math.round((Date.now() - then) / 1000);

  if (seconds < 0) {
    return "just now";
  }

  if (seconds < 60) {
    return `${seconds}s ago`;
  }

  const minutes = Math.floor(seconds / 60);

  if (minutes < 60) {
    return `${minutes}m ago`;
  }

  const hours = Math.floor(minutes / 60);

  if (hours < 24) {
    return `${hours}h ago`;
  }

  const days = Math.floor(hours / 24);

  if (days < 7) {
    return `${days}d ago`;
  }

  return new Date(iso).toLocaleDateString();
}

export function formatDateTime(iso: string | null | undefined): string {
  if (!iso) {
    return "—";
  }

  const date = new Date(iso);

  return Number.isNaN(date.getTime()) ? "—" : date.toLocaleString();
}

/** The short form of a guid, for a column that cannot fit 36 characters. */
export function shortId(id: string): string {
  return id.slice(0, 8);
}
