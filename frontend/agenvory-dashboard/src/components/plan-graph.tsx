"use client";

import { useMemo } from "react";
import {
  Background,
  Controls,
  Position,
  ReactFlow,
  type Edge,
  type Node,
} from "@xyflow/react";
import type { Execution, ExecutionStatus } from "@/lib/types";

interface GraphTask {
  id: string;
  agent: string;
  description: string;
  dependsOn: string[];
  status?: ExecutionStatus;
}

/**
 * Colour by outcome, so the shape of a failure is visible at a glance: which task broke,
 * and which were skipped because of it.
 */
const statusStyles: Record<ExecutionStatus | "unknown", string> = {
  Completed: "border-emerald-500/60 bg-emerald-500/10",
  Running: "border-primary bg-primary/15 animate-pulse",
  Failed: "border-destructive/70 bg-destructive/15",
  Skipped: "border-amber-500/60 bg-amber-500/10",
  Cancelled: "border-border bg-muted/40",
  Pending: "border-border bg-card",
  unknown: "border-border bg-card",
};

/**
 * The task plan as a dependency graph.
 *
 * Laid out by hand rather than with a layout library: a validated plan is a DAG whose
 * levels the API already computes, and levels map directly onto columns. Pulling in a
 * graph-layout dependency to rediscover an ordering the server already sent would be
 * work for a worse result.
 */
export function PlanGraph({
  tasks,
  executions,
  levels,
}: {
  tasks: GraphTask[];
  executions?: Execution[];
  levels?: string[][];
}) {
  const { nodes, edges } = useMemo(() => {
    const statusOf = new Map(
      (executions ?? []).map((execution) => [execution.taskId, execution.status]),
    );

    // Levels from the API when it sent them; otherwise everything in one column, which
    // is honest about not knowing the ordering rather than guessing at it.
    const columns = levels?.length
      ? levels
      : [tasks.map((task) => task.id)];

    const position = new Map<string, { x: number; y: number }>();

    columns.forEach((column, columnIndex) => {
      column.forEach((taskId, rowIndex) => {
        position.set(taskId, {
          x: columnIndex * 260,
          y: rowIndex * 110 - ((column.length - 1) * 110) / 2,
        });
      });
    });

    const nodes: Node[] = tasks.map((task) => {
      const status = statusOf.get(task.id) ?? task.status ?? "unknown";

      return {
        id: task.id,
        position: position.get(task.id) ?? { x: 0, y: 0 },
        data: {
          label: (
            <div className="px-1 py-0.5 text-left">
              <div className="font-mono text-[10px] text-muted-foreground">
                {task.id}
              </div>
              <div className="text-xs font-medium">{task.agent}</div>
              <div className="mt-0.5 line-clamp-2 text-[10px] leading-tight text-muted-foreground">
                {task.description}
              </div>
            </div>
          ),
        },
        className: `rounded-md border-2 text-foreground ${statusStyles[status]}`,
        style: { width: 200, fontSize: 12 },
        // Left-to-right, matching the column-per-level layout: dependencies enter from
        // the previous level and leave towards the next.
        sourcePosition: Position.Right,
        targetPosition: Position.Left,
      } satisfies Node;
    });

    const known = new Set(tasks.map((task) => task.id));

    const edges: Edge[] = tasks.flatMap((task) =>
      task.dependsOn
        // A plan that reached here passed validation, so every dependency resolves —
        // but this renders plans that failed validation too, where one may not.
        .filter((dependency) => known.has(dependency))
        .map((dependency) => ({
          id: `${dependency}->${task.id}`,
          source: dependency,
          target: task.id,
          animated: statusOf.get(task.id) === "Running",
        })),
    );

    return { nodes, edges };
  }, [tasks, executions, levels]);

  if (tasks.length === 0) {
    return null;
  }

  return (
    <div className="h-80 w-full overflow-hidden rounded-lg border border-border bg-card">
      <ReactFlow
        nodes={nodes}
        edges={edges}
        fitView
        // The graph is a picture of a plan, not an editor. Letting someone drag a task
        // would imply the layout means something they can change.
        nodesDraggable={false}
        nodesConnectable={false}
        edgesFocusable={false}
        proOptions={{ hideAttribution: false }}
      >
        <Background gap={16} size={1} />
        <Controls showInteractive={false} />
      </ReactFlow>
    </div>
  );
}
