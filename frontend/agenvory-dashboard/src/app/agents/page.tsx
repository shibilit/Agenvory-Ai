"use client";

import { api } from "@/lib/api";
import { useApi } from "@/lib/use-api";
import { EmptyNotice, ErrorNotice, PageHeader } from "@/components/shell";
import { Badge } from "@/components/ui/badge";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Skeleton } from "@/components/ui/skeleton";

export default function AgentsPage() {
  const agents = useApi(() => api.listAgents());

  return (
    <>
      <PageHeader
        title="Agents"
        description="The built-in agents, in pipeline order. The tools listed are the effective permissions resolved through the tool policy — what the executor will actually allow — not what each agent declares in code."
      />

      {agents.error ? <ErrorNotice error={agents.error} /> : null}

      {agents.loading ? (
        <div className="grid gap-4 md:grid-cols-2">
          {[0, 1, 2, 3].map((card) => (
            <Skeleton key={card} className="h-40 w-full" />
          ))}
        </div>
      ) : agents.data && agents.data.length > 0 ? (
        <div className="grid gap-4 md:grid-cols-2">
          {agents.data.map((agent) => (
            <Card key={agent.name}>
              <CardHeader className="pb-3">
                <div className="flex items-center gap-2">
                  <CardTitle className="font-mono">{agent.name}</CardTitle>
                  <span className="text-xs text-muted-foreground">{agent.role}</span>
                  {/*
                    Only the automation agent requires approval, because it is the only
                    one that can cause effects outside the system. Worth surfacing where
                    an operator is auditing capabilities.
                  */}
                  {agent.requiresApproval ? (
                    <Badge variant="warning">needs approval</Badge>
                  ) : null}
                </div>
              </CardHeader>

              <CardContent className="space-y-4">
                <p className="text-sm text-muted-foreground">{agent.description}</p>

                <div>
                  <p className="mb-1.5 text-xs text-muted-foreground">May call</p>
                  {agent.allowedTools.length > 0 ? (
                    <div className="flex flex-wrap gap-1.5">
                      {agent.allowedTools.map((tool) => (
                        <Badge
                          key={tool}
                          variant={tool.startsWith("mcp__") ? "secondary" : "outline"}
                          className="font-mono text-[11px]"
                        >
                          {tool}
                        </Badge>
                      ))}
                    </div>
                  ) : (
                    <p className="text-xs text-muted-foreground">
                      Nothing. This agent only reasons.
                    </p>
                  )}
                </div>

                <dl className="grid grid-cols-3 gap-3 border-t border-border pt-3 text-xs">
                  <div>
                    <dt className="text-muted-foreground">Model</dt>
                    <dd className="mt-0.5 font-mono">{agent.model}</dd>
                  </div>
                  <div>
                    <dt className="text-muted-foreground">Max tokens</dt>
                    <dd className="mt-0.5 font-mono">
                      {agent.maxTokens.toLocaleString()}
                    </dd>
                  </div>
                  <div>
                    <dt className="text-muted-foreground">Timeout</dt>
                    <dd className="mt-0.5 font-mono">{agent.timeoutSeconds}s</dd>
                  </div>
                </dl>
              </CardContent>
            </Card>
          ))}
        </div>
      ) : (
        <EmptyNotice>No agents registered.</EmptyNotice>
      )}
    </>
  );
}
