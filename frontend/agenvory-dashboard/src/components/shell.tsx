"use client";

import Link from "next/link";
import { usePathname } from "next/navigation";
import {
  Activity,
  Brain,
  Cpu,
  Gauge,
  Plug,
  Wrench,
} from "lucide-react";
import { cn } from "@/lib/utils";

const links = [
  { href: "/runs", label: "Runs", icon: Activity },
  { href: "/agents", label: "Agents", icon: Cpu },
  { href: "/tools", label: "Tools", icon: Wrench },
  { href: "/mcp", label: "MCP", icon: Plug },
  { href: "/memory", label: "Memory", icon: Brain },
  { href: "/usage", label: "Usage", icon: Gauge },
] as const;

export function Shell({ children }: { children: React.ReactNode }) {
  const pathname = usePathname();

  return (
    <div className="flex min-h-screen flex-col">
      <header className="sticky top-0 z-10 border-b border-border bg-background/80 backdrop-blur">
        <div className="mx-auto flex h-14 max-w-7xl items-center gap-6 px-6">
          <Link href="/runs" className="flex items-center gap-2">
            <span className="size-2 rounded-full bg-primary" />
            <span className="text-sm font-semibold tracking-tight">Agenvory</span>
          </Link>

          <nav className="flex items-center gap-1">
            {links.map(({ href, label, icon: Icon }) => {
              // startsWith, so /runs/<id> keeps Runs highlighted. Exact matching would
              // leave the nav with nothing active on every detail page.
              const active = pathname === href || pathname.startsWith(`${href}/`);

              return (
                <Link
                  key={href}
                  href={href}
                  className={cn(
                    "flex items-center gap-2 rounded-md px-3 py-1.5 text-sm transition-colors",
                    active
                      ? "bg-accent font-medium text-accent-foreground"
                      : "text-muted-foreground hover:text-foreground",
                  )}
                >
                  <Icon className="size-4" />
                  {label}
                </Link>
              );
            })}
          </nav>

          <div className="ml-auto flex items-center gap-2 text-xs text-muted-foreground">
            {/*
              Said plainly rather than hidden. Until Milestone 11 this API has no
              authentication and serves one configured organization, so anyone who can
              reach it can do anything it offers. A dashboard that looked like a
              product here would be misleading about that.
            */}
            <span className="rounded border border-border px-2 py-0.5">
              no auth · single tenant
            </span>
          </div>
        </div>
      </header>

      <main className="mx-auto w-full max-w-7xl flex-1 px-6 py-8">{children}</main>
    </div>
  );
}

export function PageHeader({
  title,
  description,
  children,
}: {
  title: string;
  description?: string;
  children?: React.ReactNode;
}) {
  return (
    <div className="mb-6 flex items-start justify-between gap-4">
      <div>
        <h1 className="text-xl font-semibold tracking-tight">{title}</h1>
        {description ? (
          <p className="mt-1 max-w-2xl text-sm text-muted-foreground">{description}</p>
        ) : null}
      </div>
      {children ? <div className="flex items-center gap-2">{children}</div> : null}
    </div>
  );
}

/**
 * The one place an API failure is rendered.
 *
 * It shows the API's own message, because the common failure in development is the API
 * not running or the origin not being allowed — and "Failed to load" sends someone
 * reading source code to find that out.
 */
export function ErrorNotice({ error }: { error: string }) {
  return (
    <div className="rounded-lg border border-destructive/40 bg-destructive/10 p-4 text-sm">
      <p className="font-medium text-destructive">Could not load this.</p>
      <p className="mt-1 text-muted-foreground">{error}</p>
    </div>
  );
}

export function EmptyNotice({ children }: { children: React.ReactNode }) {
  return (
    <div className="rounded-lg border border-dashed border-border p-8 text-center text-sm text-muted-foreground">
      {children}
    </div>
  );
}
