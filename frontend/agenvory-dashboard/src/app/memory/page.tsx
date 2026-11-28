"use client";

import { useState } from "react";
import { Loader2, Plus, Search, Trash2 } from "lucide-react";
import { api, ApiError } from "@/lib/api";
import { useApi } from "@/lib/use-api";
import { formatDateTime, formatRelative, shortId } from "@/lib/format";
import { EmptyNotice, ErrorNotice, PageHeader } from "@/components/shell";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Skeleton } from "@/components/ui/skeleton";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { Textarea } from "@/components/ui/textarea";
import type { Memory, MemorySearchResult, MemorySource } from "@/lib/types";

/**
 * Provenance drives the colour, because the distinction is the point of recording it: a
 * figure a person entered and a guess a model recorded three runs ago are not the same
 * kind of claim, and the agent one is the one to be careful with.
 */
const sourceVariants: Record<MemorySource, "default" | "warning" | "secondary"> = {
  Operator: "default",
  Agent: "warning",
  System: "secondary",
};

export default function MemoryPage() {
  const memories = useApi(() => api.listMemories({ includeExpired: true }));

  return (
    <>
      <PageHeader
        title="Memory"
        description="What agents will be told in future runs. Recall is ranked full-text search, and it happens once per run — the same memories go to the Planner and every task, each labelled with where it came from."
      />

      <Tabs defaultValue="all">
        <TabsList>
          <TabsTrigger value="all">Stored</TabsTrigger>
          <TabsTrigger value="search">Search</TabsTrigger>
          <TabsTrigger value="add">Record</TabsTrigger>
        </TabsList>

        <TabsContent value="all">
          {memories.error ? <ErrorNotice error={memories.error} /> : null}

          {memories.loading ? (
            <div className="space-y-2">
              {[0, 1, 2].map((row) => (
                <Skeleton key={row} className="h-20 w-full" />
              ))}
            </div>
          ) : memories.data && memories.data.length > 0 ? (
            <div className="space-y-3">
              {memories.data.map((memory) => (
                <MemoryCard
                  key={memory.id}
                  memory={memory}
                  onDeleted={memories.refresh}
                />
              ))}
            </div>
          ) : (
            <EmptyNotice>
              Nothing stored. Runs will proceed without recall, which is simply how this
              behaved before memory existed.
            </EmptyNotice>
          )}
        </TabsContent>

        <TabsContent value="search">
          <SearchPanel />
        </TabsContent>

        <TabsContent value="add">
          <RecordPanel onRecorded={memories.refresh} />
        </TabsContent>
      </Tabs>
    </>
  );
}

function MemoryCard({
  memory,
  onDeleted,
  rank,
}: {
  memory: Memory;
  onDeleted: () => void;
  rank?: number;
}) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function remove() {
    setBusy(true);
    setError(null);

    try {
      await api.deleteMemory(memory.id);
      onDeleted();
    } catch (cause) {
      setError(cause instanceof ApiError ? cause.message : "Could not delete it.");
      setBusy(false);
    }
  }

  return (
    <Card className={memory.expired ? "opacity-60" : undefined}>
      <CardContent className="space-y-3 p-4">
        <div className="flex items-start justify-between gap-4">
          <p className="min-w-0 flex-1 text-sm">{memory.content}</p>

          <Button
            variant="ghost"
            size="icon"
            onClick={remove}
            disabled={busy}
            title="Delete this memory"
          >
            {busy ? (
              <Loader2 className="size-4 animate-spin" />
            ) : (
              <Trash2 className="size-4" />
            )}
          </Button>
        </div>

        <div className="flex flex-wrap items-center gap-2 text-xs">
          <Badge variant={sourceVariants[memory.source] ?? "secondary"}>
            {memory.source === "Agent" ? "agent · unverified" : memory.source}
          </Badge>

          {memory.category ? (
            <Badge variant="outline" className="font-mono">
              {memory.category}
            </Badge>
          ) : null}

          {/*
            Expiry stops a memory being recalled without deleting the record of what an
            agent was once told, so an expired row stays listed and is marked instead of
            disappearing.
          */}
          {memory.expired ? <Badge variant="secondary">expired</Badge> : null}

          {rank !== undefined ? (
            <span className="font-mono text-muted-foreground">
              rank {rank.toFixed(4)}
            </span>
          ) : null}

          {memory.createdByRunId ? (
            <span className="text-muted-foreground">
              from run{" "}
              <a
                href={`/runs/${memory.createdByRunId}`}
                className="font-mono text-primary hover:underline"
              >
                {shortId(memory.createdByRunId)}
              </a>
            </span>
          ) : null}

          <span className="text-muted-foreground">
            recorded {formatRelative(memory.createdAt)}
          </span>

          {memory.expiresAt ? (
            <span className="text-muted-foreground">
              {memory.expired ? "expired" : "expires"}{" "}
              {formatDateTime(memory.expiresAt)}
            </span>
          ) : null}
        </div>

        {error ? <ErrorNotice error={error} /> : null}
      </CardContent>
    </Card>
  );
}

function SearchPanel() {
  const [query, setQuery] = useState("");
  const [result, setResult] = useState<MemorySearchResult | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function search() {
    setBusy(true);
    setError(null);

    try {
      setResult(await api.searchMemories(query));
    } catch (cause) {
      setError(cause instanceof ApiError ? cause.message : "Search failed.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="space-y-4">
      <Card>
        <CardContent className="space-y-3 p-4">
          <div className="flex gap-2">
            <Input
              value={query}
              onChange={(event) => setQuery(event.target.value)}
              onKeyDown={(event) => {
                if (event.key === "Enter") {
                  void search();
                }
              }}
              placeholder="Paste a request to see what a run would be given for it"
            />
            <Button onClick={search} disabled={busy}>
              {busy ? (
                <Loader2 className="size-4 animate-spin" />
              ) : (
                <Search className="size-4" />
              )}
              Search
            </Button>
          </div>

          <p className="text-xs text-muted-foreground">
            This runs the same ranked search a run runs, so it answers what an agent
            would actually be told — not what merely looks relevant. An empty query
            returns the most recent memories instead.
          </p>
        </CardContent>
      </Card>

      {error ? <ErrorNotice error={error} /> : null}

      {result ? (
        result.count > 0 ? (
          <div className="space-y-3">
            <p className="text-sm text-muted-foreground">
              {result.count} {result.count === 1 ? "match" : "matches"}
            </p>
            {result.matches.map((match) => (
              <MemoryCard
                key={match.memory.id}
                memory={match.memory}
                rank={match.rank}
                onDeleted={() => setResult(null)}
              />
            ))}
          </div>
        ) : (
          <EmptyNotice>
            Nothing matched. This organization has recorded nothing on the subject —
            which is not the same as the subject being settled.
          </EmptyNotice>
        )
      ) : null}
    </div>
  );
}

function RecordPanel({ onRecorded }: { onRecorded: () => void }) {
  const [content, setContent] = useState("");
  const [category, setCategory] = useState("");
  const [expiresAt, setExpiresAt] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [done, setDone] = useState(false);

  async function record() {
    setBusy(true);
    setError(null);
    setDone(false);

    try {
      await api.createMemory({
        content,
        category: category.trim() || undefined,
        // datetime-local gives no zone, so it is read as local time and sent as an
        // instant. Sending the bare string would have the API read it as UTC and the
        // memory would expire at the wrong hour.
        expiresAt: expiresAt ? new Date(expiresAt).toISOString() : undefined,
      });

      setContent("");
      setCategory("");
      setExpiresAt("");
      setDone(true);
      onRecorded();
    } catch (cause) {
      setError(cause instanceof ApiError ? cause.message : "Could not record it.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <Card>
      <CardContent className="space-y-4 p-5">
        <Textarea
          value={content}
          onChange={(event) => setContent(event.target.value)}
          placeholder="State it so it still makes sense months from now, read by someone with no other context."
          rows={3}
          disabled={busy}
        />

        <div className="grid gap-3 sm:grid-cols-2">
          <div className="space-y-1.5">
            <label className="text-xs text-muted-foreground" htmlFor="category">
              Category (optional)
            </label>
            <Input
              id="category"
              value={category}
              onChange={(event) => setCategory(event.target.value)}
              placeholder="pricing"
              disabled={busy}
            />
          </div>

          <div className="space-y-1.5">
            <label className="text-xs text-muted-foreground" htmlFor="expires">
              Stop recalling after (optional)
            </label>
            <Input
              id="expires"
              type="datetime-local"
              value={expiresAt}
              onChange={(event) => setExpiresAt(event.target.value)}
              disabled={busy}
            />
          </div>
        </div>

        <div className="flex items-center justify-between gap-4">
          <p className="text-xs text-muted-foreground">
            Recorded as <span className="font-mono">Operator</span>. The source is not a
            field a caller can set — provenance a writer chooses is not provenance.
          </p>

          <Button onClick={record} disabled={busy || content.trim().length === 0}>
            {busy ? (
              <Loader2 className="size-4 animate-spin" />
            ) : (
              <Plus className="size-4" />
            )}
            Record
          </Button>
        </div>

        {done ? (
          <p className="text-xs text-emerald-500">
            Recorded. It will be recalled by the next run that matches it.
          </p>
        ) : null}

        {error ? <ErrorNotice error={error} /> : null}
      </CardContent>
    </Card>
  );
}
