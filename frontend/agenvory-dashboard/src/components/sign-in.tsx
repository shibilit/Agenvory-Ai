"use client";

import { useState } from "react";
import { Loader2 } from "lucide-react";
import { ApiError } from "@/lib/api";
import { useAuth, type Organization } from "@/lib/auth";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";

type Mode = "signIn" | "register";

/**
 * The sign-in screen. Shown instead of the console whenever nobody is signed in.
 */
export function SignIn() {
  const { signIn, register } = useAuth();

  const [mode, setMode] = useState<Mode>("signIn");
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [fullName, setFullName] = useState("");
  const [organizationName, setOrganizationName] = useState("");
  const [organizations, setOrganizations] = useState<Organization[] | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function submit(organizationId?: string) {
    setBusy(true);
    setError(null);

    try {
      if (mode === "register") {
        await register({ email, password, fullName, organizationName });
        return;
      }

      const result = await signIn(email, password, organizationId);

      // Belonging to several organizations is not a failure. The API says which, and
      // the form asks rather than picking one on the user's behalf.
      if (result.organizations) {
        setOrganizations(result.organizations);
      }
    } catch (cause) {
      setError(cause instanceof ApiError ? cause.message : "Something went wrong.");
    } finally {
      setBusy(false);
    }
  }

  if (organizations) {
    return (
      <Shell title="Choose an organization">
        <div className="space-y-2">
          {organizations.map((organization) => (
            <Button
              key={organization.organizationId}
              variant="outline"
              className="w-full justify-between"
              disabled={busy}
              onClick={() => void submit(organization.organizationId)}
            >
              <span>{organization.organizationName}</span>
              <span className="text-xs text-muted-foreground">{organization.role}</span>
            </Button>
          ))}
        </div>

        {error ? <Problem error={error} /> : null}
      </Shell>
    );
  }

  return (
    <Shell title={mode === "signIn" ? "Sign in" : "Create an account"}>
      <form
        className="space-y-3"
        onSubmit={(event) => {
          event.preventDefault();
          void submit();
        }}
      >
        <Field label="Email">
          <Input
            type="email"
            value={email}
            onChange={(event) => setEmail(event.target.value)}
            autoComplete="username"
            required
            disabled={busy}
          />
        </Field>

        <Field label="Password">
          <Input
            type="password"
            value={password}
            onChange={(event) => setPassword(event.target.value)}
            autoComplete={mode === "signIn" ? "current-password" : "new-password"}
            required
            disabled={busy}
          />
        </Field>

        {mode === "register" ? (
          <>
            <Field label="Your name">
              <Input
                value={fullName}
                onChange={(event) => setFullName(event.target.value)}
                autoComplete="name"
                disabled={busy}
              />
            </Field>

            <Field label="Organization name">
              <Input
                value={organizationName}
                onChange={(event) => setOrganizationName(event.target.value)}
                placeholder="Acme Ltd"
                required
                disabled={busy}
              />
            </Field>
          </>
        ) : null}

        <Button type="submit" className="w-full" disabled={busy}>
          {busy ? <Loader2 className="size-4 animate-spin" /> : null}
          {mode === "signIn" ? "Sign in" : "Create account"}
        </Button>
      </form>

      {error ? <Problem error={error} /> : null}

      <button
        type="button"
        className="w-full text-center text-xs text-muted-foreground hover:text-foreground"
        onClick={() => {
          setMode(mode === "signIn" ? "register" : "signIn");
          setError(null);
        }}
      >
        {mode === "signIn"
          ? "No account? Create one, and its organization."
          : "Already have an account? Sign in."}
      </button>
    </Shell>
  );
}

function Shell({ title, children }: { title: string; children: React.ReactNode }) {
  return (
    <div className="flex min-h-screen items-center justify-center p-6">
      <Card className="w-full max-w-sm">
        <CardHeader>
          <div className="flex items-center gap-2">
            <span className="size-2 rounded-full bg-primary" />
            <CardTitle className="text-base">Agenvory</CardTitle>
          </div>
          <p className="text-sm text-muted-foreground">{title}</p>
        </CardHeader>

        <CardContent className="space-y-4">{children}</CardContent>
      </Card>
    </div>
  );
}

function Field({ label, children }: { label: string; children: React.ReactNode }) {
  return (
    <label className="block space-y-1.5">
      <span className="text-xs text-muted-foreground">{label}</span>
      {children}
    </label>
  );
}

function Problem({ error }: { error: string }) {
  return (
    <p className="rounded border border-destructive/40 bg-destructive/10 p-3 text-xs text-destructive">
      {error}
    </p>
  );
}
