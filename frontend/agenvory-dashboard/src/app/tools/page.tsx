"use client";

import { api } from "@/lib/api";
import { useApi } from "@/lib/use-api";
import { EmptyNotice, ErrorNotice, PageHeader } from "@/components/shell";
import { Badge } from "@/components/ui/badge";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Skeleton } from "@/components/ui/skeleton";

/** Pretty-prints a tool schema, or shows it unchanged when it will not parse. */
function formatSchema(schema: string): string {
  try {
    return JSON.stringify(JSON.parse(schema), null, 2);
  } catch {
    return schema;
  }
}

export default function ToolsPage() {
  const tools = useApi(() => api.listTools());

  return (
    <>
      <PageHeader
        title="Tools"
        description="Every registered tool. A remote tool reached through MCP is namespaced and goes through the same permission check, schema validation and audit row as a built-in one — nothing above the executor can tell the difference."
      />

      {tools.error ? <ErrorNotice error={tools.error} /> : null}

      {tools.loading ? (
        <div className="space-y-3">
          {[0, 1].map((card) => (
            <Skeleton key={card} className="h-28 w-full" />
          ))}
        </div>
      ) : tools.data && tools.data.length > 0 ? (
        <div className="space-y-3">
          {tools.data.map((tool) => (
            <Card key={tool.name}>
              <CardHeader className="pb-3">
                <div className="flex items-center gap-2">
                  <CardTitle className="font-mono">{tool.name}</CardTitle>
                  {tool.name.startsWith("mcp__") ? (
                    <Badge variant="secondary">via MCP</Badge>
                  ) : null}
                  {tool.requiresApproval ? (
                    <Badge variant="warning">needs approval</Badge>
                  ) : null}
                </div>
              </CardHeader>

              <CardContent className="space-y-3">
                <p className="text-sm text-muted-foreground">{tool.description}</p>

                <details>
                  <summary className="cursor-pointer text-xs text-muted-foreground hover:text-foreground">
                    Input schema
                  </summary>
                  <pre className="mt-2 max-h-64 overflow-auto rounded bg-muted/40 p-3 font-mono text-xs leading-relaxed">
                    {formatSchema(tool.inputSchema)}
                  </pre>
                </details>
              </CardContent>
            </Card>
          ))}
        </div>
      ) : (
        <EmptyNotice>No tools registered.</EmptyNotice>
      )}
    </>
  );
}
