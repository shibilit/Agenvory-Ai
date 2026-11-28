"use client";

import { useEffect, useState } from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { Loader2, Play, RefreshCw } from "lucide-react";
import { api, ApiError } from "@/lib/api";
import { useApi } from "@/lib/use-api";
import { formatCost, formatDuration, formatRelative, formatTokens, shortId } from "@/lib/format";
import { EmptyNotice, ErrorNotice, PageHeader } from "@/components/shell";
import { RunStatusBadge } from "@/components/status-badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { Skeleton } from "@/components/ui/skeleton";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table";
import { Textarea } from "@/components/ui/textarea";

/** Statuses that are still moving, so the list keeps polling while any run has one. */
const ACTIVE = new Set(["Pending", "Queued", "Running", "AwaitingApproval"]);

export default function RunsPage() {
  const runs = useApi(() => api.listRuns(50));

  return (
    <>
      <PageHeader
        title="Runs"
        description="Every multi-agent run in this organization. A run is accepted here and executed by the Worker, so it appears as Queued immediately and changes status when a worker claims it."
      >
        <Button variant="outline" size="sm" onClick={runs.refresh}>
          <RefreshCw className="size-4" />
          Refresh
        </Button>
      </PageHeader>

      <StartRun onStarted={runs.refresh} />

      {runs.error ? (
        <div className="mt-6">
          <ErrorNotice error={runs.error} />
        </div>
      ) : null}

      <div className="mt-6">
        {runs.loading ? (
          <div className="space-y-2">
            {[0, 1, 2].map((row) => (
              <Skeleton key={row} className="h-12 w-full" />
            ))}
          </div>
        ) : runs.data && runs.data.length > 0 ? (
          <Card>
            <CardContent className="p-0">
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>Run</TableHead>
                    <TableHead>Status</TableHead>
                    <TableHead>Request</TableHead>
                    <TableHead className="text-right">Tokens</TableHead>
                    <TableHead className="text-right">Cost</TableHead>
                    <TableHead className="text-right">Took</TableHead>
                    <TableHead className="text-right">Started</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {runs.data.map((run) => (
                    <TableRow key={run.runId}>
                      <TableCell>
                        <Link
                          href={`/runs/${run.runId}`}
                          className="font-mono text-xs text-primary hover:underline"
                        >
                          {shortId(run.runId)}
                        </Link>
                      </TableCell>
                      <TableCell>
                        <div className="flex items-center gap-2">
                          <RunStatusBadge status={run.status} />
                          {/*
                            Review state is shown next to the status because a run can
                            be Completed and still not have passed review -- the
                            deliverable exists but the Reviewer wanted changes. Showing
                            only "Completed" would hide that.
                          */}
                          {run.reviewApproved === false ? (
                            <span className="text-xs text-amber-500">unapproved</span>
                          ) : null}
                        </div>
                      </TableCell>
                      <TableCell className="max-w-md truncate text-muted-foreground">
                        {run.goal ?? run.userInput}
                      </TableCell>
                      <TableCell className="text-right font-mono text-xs">
                        {formatTokens(run.inputTokens + run.outputTokens)}
                      </TableCell>
                      <TableCell className="text-right font-mono text-xs">
                        {formatCost(run.estimatedCostUsd)}
                      </TableCell>
                      <TableCell className="text-right font-mono text-xs">
                        {formatDuration(run.durationMs)}
                      </TableCell>
                      <TableCell className="text-right text-xs text-muted-foreground">
                        {formatRelative(run.createdAt)}
                      </TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            </CardContent>
          </Card>
        ) : (
          <EmptyNotice>
            No runs yet. Start one above — you will need the Worker running for anything
            to execute.
          </EmptyNotice>
        )}
      </div>

      {runs.data?.some((run) => ACTIVE.has(run.status)) ? (
        <ActivePoll onTick={runs.refresh} />
      ) : null}
    </>
  );
}

/**
 * Re-reads the list while any run is still moving.
 *
 * The list has no SignalR subscription of its own: the hub is per-run, and joining a
 * group for every row would mean one subscription per run on a page that shows fifty.
 * Polling a summary list every few seconds is the cheaper shape, and the detail page is
 * where live updates actually matter.
 */
function ActivePoll({ onTick }: { onTick: () => void }) {
  // `onTick` is useApi's `refresh`, which is stable, so it can be a real dependency.
  // That matters: an unstable callback here would rebuild the interval on every parent
  // render — and the parent re-renders on each refresh this triggers — so the timer
  // would reset continuously and effectively poll at render speed.
  useEffect(() => {
    const timer = setInterval(onTick, 4000);

    return () => clearInterval(timer);
  }, [onTick]);

  return null;
}

function StartRun({ onStarted }: { onStarted: () => void }) {
  const router = useRouter();
  const [message, setMessage] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function start() {
    const request = message.trim();

    if (request.length === 0) {
      return;
    }

    setBusy(true);
    setError(null);

    try {
      const accepted = await api.startRun(request);
      setMessage("");
      onStarted();
      // Straight to the detail page, which is where progress arrives. The run has only
      // been accepted at this point, not executed.
      router.push(`/runs/${accepted.runId}`);
    } catch (cause) {
      setError(cause instanceof ApiError ? cause.message : "Could not start the run.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <Card>
      <CardContent className="space-y-3 p-5">
        <Textarea
          value={message}
          onChange={(event) => setMessage(event.target.value)}
          placeholder="Compare five gym management platforms on pricing and integrations, then write a strategy report."
          disabled={busy}
          rows={3}
        />

        <div className="flex items-center justify-between gap-4">
          <p className="text-xs text-muted-foreground">
            The Planner breaks this into tasks, the orchestrator runs them in dependency
            order, and the Reviewer checks the result.
          </p>

          <Button onClick={start} disabled={busy || message.trim().length === 0}>
            {busy ? (
              <Loader2 className="size-4 animate-spin" />
            ) : (
              <Play className="size-4" />
            )}
            Start run
          </Button>
        </div>

        {error ? <ErrorNotice error={error} /> : null}
      </CardContent>
    </Card>
  );
}
