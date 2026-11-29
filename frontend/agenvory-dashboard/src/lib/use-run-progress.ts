"use client";

import { useEffect, useRef, useState } from "react";
import {
  HubConnectionBuilder,
  HubConnectionState,
  LogLevel,
  type HubConnection,
} from "@microsoft/signalr";
import { API_BASE_URL, getAccessToken } from "./api";
import type { RunProgress } from "./types";

export type ConnectionState = "connecting" | "live" | "reconnecting" | "offline";

interface UseRunProgress {
  /** Events received since this hook subscribed to this run, oldest first. */
  events: RunProgress[];
  state: ConnectionState;
  /** The most recent event, or null before anything arrives. */
  latest: RunProgress | null;
}

/**
 * Everything the subscription knows, tagged with the run it belongs to.
 *
 * One object rather than separate `events` and `state`, and tagged rather than reset:
 * when `runId` changes, the stale value is simply not used, so nothing has to be cleared
 * in an effect. Clearing state synchronously inside an effect causes the cascading
 * re-render React's compiler rules reject, and the derived form has no such step.
 */
interface Subscription {
  runId: string | null;
  state: ConnectionState;
  events: RunProgress[];
}

const initial: Subscription = { runId: null, state: "connecting", events: [] };

/**
 * Subscribes to one run's progress over SignalR.
 *
 * Progress is lossy by design — it travels over PostgreSQL NOTIFY, and anything
 * published before this connection existed was never sent to it. So this hook is only
 * ever a way to stay current: the page using it must fetch the run over HTTP to be
 * correct, and `onStageChange` is what tells it to fetch again.
 *
 * @param runId The run to watch, or null to stay disconnected.
 * @param onStageChange Called when an event arrives, so the caller can re-read the run.
 */
export function useRunProgress(
  runId: string | null,
  onStageChange?: (progress: RunProgress) => void,
): UseRunProgress {
  const [subscription, setSubscription] = useState<Subscription>(initial);

  // Held in a ref so a changing callback does not tear down the connection: the
  // consumer's handler is usually an inline arrow function, which is a new identity on
  // every render and in the effect's dependencies would reconnect on each one.
  const handler = useRef(onStageChange);

  useEffect(() => {
    handler.current = onStageChange;
  });

  useEffect(() => {
    if (!runId) {
      return;
    }

    const connection: HubConnection = new HubConnectionBuilder()
      .withUrl(`${API_BASE_URL}/hubs/runs`, {
        // A browser WebSocket cannot set an Authorization header, so SignalR appends
        // this as ?access_token=. Read through the getter on every (re)connection
        // rather than captured once: the token is renewed on a timer, and a captured
        // one would be stale by the first reconnect. The API accepts a query token
        // only on the hub path.
        accessTokenFactory: () => getAccessToken() ?? "",
      })
      // Default backoff, then give up and say so. An indicator reading "reconnecting"
      // forever is how a dashboard ends up silently stale; better to show "offline" and
      // let the page's own refresh carry it.
      .withAutomaticReconnect()
      .configureLogging(LogLevel.Warning)
      .build();

    let cancelled = false;

    /** Applies an update, ignoring anything that arrives for a run no longer watched. */
    const update = (change: (current: Subscription) => Subscription) => {
      if (cancelled) {
        return;
      }

      setSubscription((current) =>
        change(current.runId === runId ? current : { runId, state: "connecting", events: [] }),
      );
    };

    connection.on("runProgress", (progress: RunProgress) => {
      update((current) => ({ ...current, events: [...current.events, progress] }));
      handler.current?.(progress);
    });

    connection.onreconnecting(() =>
      update((current) => ({ ...current, state: "reconnecting" })),
    );

    connection.onclose(() => update((current) => ({ ...current, state: "offline" })));

    connection.onreconnected(() => {
      update((current) => ({ ...current, state: "live" }));

      // Re-join the group: server-side membership is per connection id and does not
      // survive a reconnect, so without this the page comes back and hears nothing.
      void connection
        .invoke("Watch", runId)
        .catch(() => update((current) => ({ ...current, state: "offline" })));
    });

    void connection
      .start()
      .then(() => connection.invoke("Watch", runId))
      .then(() => update((current) => ({ ...current, state: "live" })))
      .catch(() => {
        // The API being down is the ordinary cause. The page still works from its HTTP
        // reads; it just will not update by itself.
        update((current) => ({ ...current, state: "offline" }));
      });

    return () => {
      cancelled = true;

      if (connection.state !== HubConnectionState.Disconnected) {
        void connection.stop();
      }
    };
  }, [runId]);

  // Derived, not stored: a subscription tagged with a different run is stale, and no
  // run at all is offline by definition rather than by an assignment somewhere.
  const current = subscription.runId === runId ? subscription : initial;
  const state: ConnectionState = runId ? current.state : "offline";

  return { events: current.events, state, latest: current.events.at(-1) ?? null };
}
