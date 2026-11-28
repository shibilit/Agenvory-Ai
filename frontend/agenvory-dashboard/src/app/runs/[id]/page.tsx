"use client";

import { use, useEffect, useState } from "react";
import Link from "next/link";
import { ArrowLeft, Ban, RefreshCw } from "lucide-react";
import { api, ApiError } from "@/lib/api";
import { useApi } from "@/lib/use-api";
import { useRunProgress, type ConnectionState } from "@/lib/use-run-progress";
import {
  formatCost,
  formatDuration,
  formatTokens,
  shortId,
} from "@/lib/format";
import { EmptyNotice, ErrorNotice, PageHeader } from "@/components/shell";
import { PlanGraph } from "@/components/plan-graph";
import { ExecutionStatusBadge, RunStatusBadge } from "@/components/status-badge";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Skeleton } from "@/components/ui/skeleton";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import type { Run, RunProgress } from "@/lib/types";

const CANCELLABLE = new Set(["Pending", "Queued", "Running", "AwaitingApproval"]);

export default function RunPage({ params }: { params: Promise<{ id: string }> }) {
  const { id } = use(params);

  const run = useApi(() => api.getRun(id), id);

  // Every progress event means HTTP would now return something different, so the page
  // re-reads the run. Progress is lossy and carries no output, so it can never be the
  // source of what is shown — only the signal to go and look. `refresh` is stable, so
  // it is handed over directly rather than wrapped.
  const progress = useRunProgress(
    run.data && CANCELLABLE.has(run.data.status) ? id : null,
    run.refresh,
  );

  // Safety net, and not an optional one. Progress is lossy: a run that finishes between
  // this page's first HTTP read and its subscription being established publishes its
  // Finished event to nobody, and the page would then show "Running" with a live badge
  // indefinitely. That is not hypothetical -- it is what a fast-failing run does every
  // time. Polling slowly while the run looks unfinished makes the page eventually
  // correct whatever the hub did; the subscription only makes it quick.
  const status = run.data?.status;
  const { refresh } = run;

  useEffect(() => {
    if (!status || !CANCELLABLE.has(status)) {
      return;
    }

    const timer = setInterval(refresh, 5000);

    return () => clearInterval(timer);
  }, [status, refresh]);

  return (
    <>
      <PageHeader
        title={`Run ${shortId(id)}`}
        description={run.data?.goal || undefined}
      >
        <Button asChild variant="ghost" size="sm">
          <Link href="/runs">
            <ArrowLeft className="size-4" />
            All runs
          </Link>
        </Button>
        <Button variant="outline" size="sm" onClick={run.refresh}>
          <RefreshCw className="size-4" />
          Refresh
        </Button>
        {run.data && CANCELLABLE.has(run.data.status) ? (
          <CancelButton id={id} onCancelled={run.refresh} />
        ) : null}
      </PageHeader>

      {run.error ? <ErrorNotice error={run.error} /> : null}

      {run.loading ? (
        <div className="space-y-4">
          <Skeleton className="h-24 w-full" />
          <Skeleton className="h-64 w-full" />
        </div>
      ) : run.data ? (
        <div className="space-y-6">
          <div className="flex flex-wrap items-center gap-3">
            <RunStatusBadge status={run.data.status} />

            {/*
              Three distinct states, and conflating them would misreport the run: no
              reviewer in the plan, reviewed and approved, or reviewed and still not
              approved after the last allowed revision -- which is a deliverable that
              exists but did not pass.
            */}
            {run.data.reviewApproved === null ? (
              <Badge variant="outline">not reviewed</Badge>
            ) : run.data.reviewApproved ? (
              <Badge variant="success">
                review approved
                {run.data.reviewIterations > 1
                  ? ` after ${run.data.reviewIterations} rounds`
                  : ""}
              </Badge>
            ) : (
              <Badge variant="warning">
                review not approved after {run.data.reviewIterations} rounds
              </Badge>
            )}

            {CANCELLABLE.has(run.data.status) ? (
              <LiveIndicator state={progress.state} />
            ) : null}
          </div>

          {run.data.failureReason ? (
            <div className="rounded-lg border border-destructive/40 bg-destructive/10 p-4 text-sm">
              <p className="font-medium text-destructive">Why it failed</p>
              <p className="mt-1 text-muted-foreground">{run.data.failureReason}</p>
            </div>
          ) : null}

          <div className="grid gap-4 sm:grid-cols-4">
            <Stat label="Tokens" value={formatTokens(run.data.inputTokens + run.data.outputTokens)} />
            <Stat
              label="In / out"
              value={`${formatTokens(run.data.inputTokens)} / ${formatTokens(run.data.outputTokens)}`}
            />
            <Stat label="Estimated cost" value={formatCost(run.data.estimatedCostUsd)} />
            <Stat label="Duration" value={formatDuration(run.data.durationMs)} />
          </div>

          <Tabs defaultValue="timeline">
            <TabsList>
              <TabsTrigger value="timeline">Timeline</TabsTrigger>
              <TabsTrigger value="graph">Plan</TabsTrigger>
              <TabsTrigger value="output">Deliverable</TabsTrigger>
              <TabsTrigger value="live">
                Live
                {progress.events.length > 0 ? ` (${progress.events.length})` : ""}
              </TabsTrigger>
            </TabsList>

            <TabsContent value="timeline">
              <Timeline run={run.data} />
            </TabsContent>

            <TabsContent value="graph">
              <PlanFromExecutions run={run.data} />
            </TabsContent>

            <TabsContent value="output">
              {run.data.finalOutput ? (
                <Card>
                  <CardContent className="p-5">
                    <pre className="overflow-x-auto whitespace-pre-wrap font-mono text-xs leading-relaxed">
                      {run.data.finalOutput}
                    </pre>
                  </CardContent>
                </Card>
              ) : (
                <EmptyNotice>
                  No deliverable. The run has not produced one yet, or it failed before
                  the writing step.
                </EmptyNotice>
              )}
            </TabsContent>

            <TabsContent value="live">
              <LiveFeed events={progress.events} state={progress.state} />
            </TabsContent>
          </Tabs>
        </div>
      ) : null}
    </>
  );
}

function Stat({ label, value }: { label: string; value: string }) {
  return (
    <Card>
      <CardContent className="p-4">
        <p className="text-xs text-muted-foreground">{label}</p>
        <p className="mt-1 font-mono text-sm">{value}</p>
      </CardContent>
    </Card>
  );
}

function LiveIndicator({ state }: { state: ConnectionState }) {
  const labels: Record<ConnectionState, string> = {
    connecting: "connecting",
    live: "live",
    reconnecting: "reconnecting",
    offline: "not live",
  };

  const colours: Record<ConnectionState, string> = {
    connecting: "bg-muted-foreground",
    live: "bg-emerald-500 animate-pulse",
    reconnecting: "bg-amber-500 animate-pulse",
    offline: "bg-muted-foreground",
  };

  return (
    <span className="flex items-center gap-2 text-xs text-muted-foreground">
      <span className={`size-2 rounded-full ${colours[state]}`} />
      {labels[state]}
    </span>
  );
}

function Timeline({ run }: { run: Run }) {
  if (run.executions.length === 0) {
    return (
      <EmptyNotice>
        Nothing has run yet. Executions are written when the run finishes, so a run in
        progress shows them only at the end — the Live tab is what updates meanwhile.
      </EmptyNotice>
    );
  }

  return (
    <div className="space-y-3">
      {run.executions.map((execution) => (
        <Card key={`${execution.order}-${execution.taskId}`}>
          <CardHeader className="flex-row items-center justify-between gap-4 pb-3">
            <div className="flex items-center gap-3">
              <span className="font-mono text-xs text-muted-foreground">
                {execution.order}
              </span>
              <CardTitle>{execution.agent}</CardTitle>
              <span className="font-mono text-xs text-muted-foreground">
                {execution.taskId}
              </span>
              <ExecutionStatusBadge status={execution.status} />
              {execution.attempts > 1 ? (
                <Badge variant="outline">{execution.attempts} attempts</Badge>
              ) : null}
            </div>

            <div className="flex items-center gap-3 font-mono text-xs text-muted-foreground">
              <span>{formatTokens(execution.inputTokens + execution.outputTokens)} tok</span>
              <span>{formatDuration(execution.durationMs)}</span>
            </div>
          </CardHeader>

          <CardContent className="space-y-3">
            <p className="text-sm text-muted-foreground">{execution.description}</p>

            {execution.failureReason ? (
              <p className="rounded border border-destructive/30 bg-destructive/10 p-3 text-xs text-destructive">
                {execution.failureReason}
              </p>
            ) : null}

            {execution.output ? (
              <details className="group">
                <summary className="cursor-pointer text-xs text-muted-foreground hover:text-foreground">
                  Output ({execution.output.length.toLocaleString()} characters)
                </summary>
                <pre className="mt-2 max-h-80 overflow-auto whitespace-pre-wrap rounded bg-muted/40 p-3 font-mono text-xs leading-relaxed">
                  {execution.output}
                </pre>
              </details>
            ) : null}
          </CardContent>
        </Card>
      ))}
    </div>
  );
}

/**
 * Rebuilds the plan graph from the recorded executions.
 *
 * The run endpoint returns executions, not the plan, and executions carry no
 * dependencies — so the edges are not recoverable and this renders the tasks in their
 * recorded order instead. Drawing invented edges would be worse than drawing none.
 */
function PlanFromExecutions({ run }: { run: Run }) {
  const tasks = run.executions
    .filter((execution) => execution.taskId !== "plan")
    .map((execution) => ({
      id: execution.taskId,
      agent: execution.agent,
      description: execution.description,
      dependsOn: [] as string[],
      status: execution.status,
    }));

  if (tasks.length === 0) {
    return (
      <EmptyNotice>
        No plan to draw yet. Use <Link className="text-primary hover:underline" href="/runs">
        Runs</Link> to preview a plan without executing it.
      </EmptyNotice>
    );
  }

  return (
    <div className="space-y-3">
      <PlanGraph tasks={tasks} executions={run.executions} />
      <p className="text-xs text-muted-foreground">
        Rebuilt from the recorded executions, which do not carry their dependencies — so
        tasks are shown without edges. The plan preview on a fresh request does show them.
      </p>
    </div>
  );
}

function LiveFeed({
  events,
  state,
}: {
  events: RunProgress[];
  state: ConnectionState;
}) {
  if (state === "offline" && events.length === 0) {
    return (
      <EmptyNotice>
        Not receiving live progress. The run may already be finished, or the API&apos;s
        hub may be unreachable — either way the Timeline tab is the record of what
        happened.
      </EmptyNotice>
    );
  }

  if (events.length === 0) {
    return (
      <EmptyNotice>
        Connected, waiting for the next event. Anything that happened before this page
        opened was not sent — progress is not replayed.
      </EmptyNotice>
    );
  }

  return (
    <Card>
      <CardContent className="p-0">
        <ol className="divide-y divide-border">
          {[...events].reverse().map((event, index) => (
            <li
              key={`${event.stage}-${event.taskId ?? "run"}-${events.length - index}`}
              className="flex items-start gap-3 px-5 py-3"
            >
              <Badge variant="outline">{event.stage}</Badge>

              <div className="min-w-0 flex-1">
                <div className="flex items-center gap-2 text-sm">
                  {event.agent ? <span className="font-medium">{event.agent}</span> : null}
                  {event.taskId ? (
                    <span className="font-mono text-xs text-muted-foreground">
                      {event.taskId}
                    </span>
                  ) : null}
                  {event.status ? (
                    <span className="text-xs text-muted-foreground">{event.status}</span>
                  ) : null}
                </div>

                {event.detail ? (
                  <p className="mt-0.5 truncate text-xs text-muted-foreground">
                    {event.detail}
                  </p>
                ) : null}
              </div>

              <div className="text-right font-mono text-xs text-muted-foreground">
                {event.totalTasks
                  ? `${event.completedTasks ?? 0}/${event.totalTasks}`
                  : null}
                <div>{formatTokens(event.totalTokens)} tok</div>
              </div>
            </li>
          ))}
        </ol>
      </CardContent>
    </Card>
  );
}

function CancelButton({ id, onCancelled }: { id: string; onCancelled: () => void }) {
  const [busy, setBusy] = useState(false);
  const [outcome, setOutcome] = useState<string | null>(null);

  async function cancel() {
    setBusy(true);

    try {
      const result = await api.cancelRun(id);
      // The API reports what actually happened, which is not always "cancelled": a
      // queued run stops outright, a running one can only be flagged, because nothing
      // in the API can reach into the Worker and halt it.
      setOutcome(result.message);
      onCancelled();
    } catch (cause) {
      setOutcome(cause instanceof ApiError ? cause.message : "Could not cancel.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="flex items-center gap-2">
      {outcome ? (
        <span className="max-w-xs text-xs text-muted-foreground">{outcome}</span>
      ) : null}
      <Button variant="outline" size="sm" onClick={cancel} disabled={busy}>
        <Ban className="size-4" />
        Cancel
      </Button>
    </div>
  );
}
