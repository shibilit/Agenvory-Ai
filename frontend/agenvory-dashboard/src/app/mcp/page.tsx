"use client";

import { api } from "@/lib/api";
import { useApi } from "@/lib/use-api";
import { EmptyNotice, ErrorNotice, PageHeader } from "@/components/shell";
import { Badge } from "@/components/ui/badge";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Skeleton } from "@/components/ui/skeleton";

export default function McpPage() {
  const mcp = useApi(() => api.mcpStatus());

  return (
    <>
      <PageHeader
        title="MCP servers"
        description="Configured tool servers. Appearing under a server is exposure; being named in its grants is permission — a newly connected server is visible and unreachable until a grant names an agent."
      />

      {mcp.error ? <ErrorNotice error={mcp.error} /> : null}

      {mcp.loading ? (
        <Skeleton className="h-32 w-full" />
      ) : mcp.data ? (
        <div className="space-y-4">
          <div className="flex flex-wrap items-center gap-3">
            <Badge variant={mcp.data.enabled ? "success" : "outline"}>
              {mcp.data.enabled ? "enabled" : "disabled"}
            </Badge>
            <span className="text-sm text-muted-foreground">
              {mcp.data.connectedServers} of {mcp.data.configuredServers} servers
              connected, {mcp.data.tools} tools discovered
            </span>
          </div>

          {!mcp.data.enabled ? (
            <EmptyNotice>
              MCP is off, which is the default. Set{" "}
              <code className="font-mono">Mcp__Enabled=true</code> and configure a
              server — then connect one, confirm it behaves, and add the next.
            </EmptyNotice>
          ) : mcp.data.servers.length === 0 ? (
            <EmptyNotice>Enabled, but no servers are configured.</EmptyNotice>
          ) : (
            <div className="space-y-3">
              {mcp.data.servers.map((server) => (
                <Card key={server.name}>
                  <CardHeader className="pb-3">
                    <div className="flex items-center gap-2">
                      <CardTitle className="font-mono">{server.name}</CardTitle>
                      <Badge variant={server.connected ? "success" : "destructive"}>
                        {server.connected ? "connected" : "not connected"}
                      </Badge>
                    </div>
                  </CardHeader>

                  <CardContent className="space-y-3">
                    {/*
                      A server that failed to connect is shown with its reason rather
                      than hidden. An agent granted its tools would otherwise look
                      mysteriously incapable, with the cause buried in a startup log.
                    */}
                    {server.problem ? (
                      <p className="rounded border border-destructive/30 bg-destructive/10 p-3 text-xs text-destructive">
                        {server.problem}
                      </p>
                    ) : null}

                    <div>
                      <p className="mb-1.5 text-xs text-muted-foreground">
                        Tools exposed ({server.tools.length})
                      </p>
                      {server.tools.length > 0 ? (
                        <div className="flex flex-wrap gap-1.5">
                          {server.tools.map((tool) => (
                            <Badge
                              key={tool}
                              variant="outline"
                              className="font-mono text-[11px]"
                            >
                              {tool}
                            </Badge>
                          ))}
                        </div>
                      ) : (
                        <p className="text-xs text-muted-foreground">None.</p>
                      )}
                    </div>

                    <div>
                      <p className="mb-1.5 text-xs text-muted-foreground">Granted to</p>
                      {server.grantedTo.length > 0 ? (
                        <div className="flex flex-wrap gap-1.5">
                          {server.grantedTo.map((agent) => (
                            <Badge
                              key={agent}
                              variant="default"
                              className="font-mono text-[11px]"
                            >
                              {agent}
                            </Badge>
                          ))}
                        </div>
                      ) : (
                        <p className="text-xs text-muted-foreground">
                          Nobody. These tools are visible and unreachable.
                        </p>
                      )}
                    </div>
                  </CardContent>
                </Card>
              ))}
            </div>
          )}
        </div>
      ) : null}
    </>
  );
}
