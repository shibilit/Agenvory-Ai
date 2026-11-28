"use client";

import { api } from "@/lib/api";
import { useApi } from "@/lib/use-api";
import { formatCost, formatDateTime, formatTokens } from "@/lib/format";
import { EmptyNotice, ErrorNotice, PageHeader } from "@/components/shell";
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

export default function UsagePage() {
  const usage = useApi(() => api.usage());

  return (
    <>
      <PageHeader
        title="Usage"
        description="Token and estimated-cost totals for this organization over the last 30 days. One user request can fan out into many model calls, so these are per call, not per run."
      />

      {usage.error ? <ErrorNotice error={usage.error} /> : null}

      {usage.loading ? (
        <div className="space-y-4">
          <Skeleton className="h-24 w-full" />
          <Skeleton className="h-40 w-full" />
        </div>
      ) : usage.data ? (
        <div className="space-y-6">
          <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
            <Stat label="Calls" value={usage.data.calls.toLocaleString()} />
            <Stat
              label="Failed calls"
              value={usage.data.failedCalls.toLocaleString()}
            />
            <Stat label="Tokens" value={formatTokens(usage.data.totalTokens)} />
            <Stat
              label="Estimated cost"
              value={formatCost(usage.data.estimatedCostUsd)}
              /*
                Null means a model in this window could not be priced, not that it was
                free. Rendering it as $0.00 would understate a bill, so formatCost says
                "not priced" and this note says why.
              */
              note={
                usage.data.estimatedCostUsd === null
                  ? "A model in this window has no price in ModelPricing, so no total is claimed."
                  : undefined
              }
            />
          </div>

          <p className="text-xs text-muted-foreground">
            {formatDateTime(usage.data.from)} to {formatDateTime(usage.data.to)}
          </p>

          {usage.data.byModel.length > 0 ? (
            <Card>
              <CardContent className="p-0">
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>Model</TableHead>
                      <TableHead className="text-right">Calls</TableHead>
                      <TableHead className="text-right">Input</TableHead>
                      <TableHead className="text-right">Output</TableHead>
                      <TableHead className="text-right">Cost</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {usage.data.byModel.map((model) => (
                      <TableRow key={model.model}>
                        <TableCell className="font-mono text-xs">
                          {model.model}
                        </TableCell>
                        <TableCell className="text-right font-mono text-xs">
                          {model.calls.toLocaleString()}
                        </TableCell>
                        <TableCell className="text-right font-mono text-xs">
                          {formatTokens(model.inputTokens)}
                        </TableCell>
                        <TableCell className="text-right font-mono text-xs">
                          {formatTokens(model.outputTokens)}
                        </TableCell>
                        <TableCell className="text-right font-mono text-xs">
                          {formatCost(model.estimatedCostUsd)}
                        </TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              </CardContent>
            </Card>
          ) : (
            <EmptyNotice>
              No model calls recorded in this window.
            </EmptyNotice>
          )}
        </div>
      ) : null}
    </>
  );
}

function Stat({
  label,
  value,
  note,
}: {
  label: string;
  value: string;
  note?: string;
}) {
  return (
    <Card>
      <CardContent className="p-4">
        <p className="text-xs text-muted-foreground">{label}</p>
        <p className="mt-1 font-mono text-lg">{value}</p>
        {note ? (
          <p className="mt-1.5 text-xs text-amber-500">{note}</p>
        ) : null}
      </CardContent>
    </Card>
  );
}
