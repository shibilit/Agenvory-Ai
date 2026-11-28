"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { ApiError } from "./api";

interface UseApi<T> {
  data: T | null;
  error: string | null;
  loading: boolean;
  /** Re-runs the fetch without clearing what is already shown. Stable across renders. */
  refresh: () => void;
}

/**
 * Loads something from the API, with one deliberate property: a refresh does not clear
 * `data`.
 *
 * A dashboard that blanks to skeletons every time it re-polls is unreadable, and on a
 * run detail page it would flash on every progress event. So `loading` is true only for
 * the first load; later refreshes replace the data in place, and a failed refresh leaves
 * the last good value visible beside the error rather than wiping the page.
 *
 * @param fetcher Called to load. Re-created on every render by callers, so it is read
 *   through a ref rather than being a dependency — otherwise this would refetch on
 *   every render.
 * @param key What the fetch actually depends on, as a primitive. A changing key
 *   refetches. An array of dependencies would be the obvious shape, but React's compiler
 *   rules require a literal dependency list, so the caller states its key instead.
 */
export function useApi<T>(fetcher: () => Promise<T>, key: string = ""): UseApi<T> {
  const [data, setData] = useState<T | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [nonce, setNonce] = useState(0);

  const latest = useRef(fetcher);

  // Updated in an effect, not during render: writing a ref while rendering is not safe
  // under React's compiler, and this one only has to be current by the time the fetch
  // effect below runs — which is after this one, since effects run in declaration order.
  useEffect(() => {
    latest.current = fetcher;
  });

  const refresh = useCallback(() => setNonce((n) => n + 1), []);

  useEffect(() => {
    let cancelled = false;

    latest
      .current()
      .then((result) => {
        if (!cancelled) {
          setData(result);
          setError(null);
        }
      })
      .catch((cause: unknown) => {
        if (cancelled) {
          return;
        }

        setError(
          cause instanceof ApiError
            ? cause.message
            : cause instanceof Error
              ? cause.message
              : "Something went wrong.",
        );
      })
      .finally(() => {
        if (!cancelled) {
          setLoading(false);
        }
      });

    return () => {
      cancelled = true;
    };
  }, [key, nonce]);

  return { data, error, loading, refresh };
}
