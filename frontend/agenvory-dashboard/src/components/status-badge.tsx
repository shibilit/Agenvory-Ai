import { Badge } from "@/components/ui/badge";
import type { ExecutionStatus, RunStatus } from "@/lib/types";

/**
 * Colour by meaning, not by name.
 *
 * `Skipped` is amber rather than grey because a skipped task is a finding: it means a
 * dependency failed and part of the request was never attempted. Grey would read as
 * "nothing to see". `AwaitingApproval` is amber for the same reason — it is a run
 * waiting on a person, not a run in trouble, but it does need someone to look.
 */
const runVariants: Record<
  RunStatus,
  "default" | "secondary" | "outline" | "success" | "warning" | "destructive"
> = {
  Pending: "outline",
  Queued: "outline",
  Running: "default",
  AwaitingApproval: "warning",
  Completed: "success",
  Failed: "destructive",
  Cancelled: "secondary",
};

const executionVariants: Record<
  ExecutionStatus,
  "default" | "secondary" | "outline" | "success" | "warning" | "destructive"
> = {
  Pending: "outline",
  Running: "default",
  Completed: "success",
  Failed: "destructive",
  Skipped: "warning",
  Cancelled: "secondary",
};

export function RunStatusBadge({ status }: { status: RunStatus }) {
  return <Badge variant={runVariants[status] ?? "outline"}>{status}</Badge>;
}

export function ExecutionStatusBadge({ status }: { status: ExecutionStatus }) {
  return <Badge variant={executionVariants[status] ?? "outline"}>{status}</Badge>;
}
