"use client";

import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useRef,
  useState,
} from "react";
import {
  API_BASE_URL,
  ApiError,
  setAccessToken,
  setUnauthorizedHandler,
} from "./api";

export interface SignedInUser {
  userId: string;
  email: string;
  fullName: string | null;
  organizationId: string;
  organizationName: string;
  role: string;
}

interface AuthState {
  user: SignedInUser | null;
  /** True until the first refresh attempt settles, so the UI does not flash a login form. */
  loading: boolean;
  signIn: (
    email: string,
    password: string,
    organizationId?: string,
  ) => Promise<{ organizations?: Organization[] }>;
  register: (input: {
    email: string;
    password: string;
    fullName?: string;
    organizationName: string;
  }) => Promise<void>;
  signOut: () => Promise<void>;
}

export interface Organization {
  organizationId: string;
  organizationName: string;
  role: string;
}

interface AuthResponse {
  accessToken: string;
  expiresAt: string;
  user: SignedInUser;
}

const AuthContext = createContext<AuthState | null>(null);

/**
 * Holds the session.
 *
 * The access token lives in a module variable in `api.ts` and in nothing else — not
 * localStorage, not a cookie script can read. A cross-site scripting bug then gets a
 * credential that dies in fifteen minutes rather than the long-lived one, which stays
 * in an httpOnly cookie the browser will send to `/api/v1/auth` and nowhere else.
 *
 * The cost of that choice is this provider: because nothing survives a page reload, the
 * app has to ask `/auth/refresh` on mount before it knows whether anyone is signed in.
 */
export function AuthProvider({ children }: { children: React.ReactNode }) {
  const [user, setUser] = useState<SignedInUser | null>(null);
  const [loading, setLoading] = useState(true);

  // Cleared when the session ends, so a pending renewal cannot resurrect it.
  const renewal = useRef<ReturnType<typeof setTimeout> | null>(null);

  const clearRenewal = useCallback(() => {
    if (renewal.current) {
      clearTimeout(renewal.current);
      renewal.current = null;
    }
  }, []);

  // `adopt` schedules a renewal and `renew` adopts its result, so the two are mutually
  // recursive. The timer reaches `renew` through this ref rather than closing over it,
  // which is what keeps either one from having to be declared before the other.
  const renewLater = useRef<() => Promise<boolean>>(() => Promise.resolve(false));

  const adopt = useCallback(
    (response: AuthResponse) => {
      setAccessToken(response.accessToken);
      setUser(response.user);

      clearRenewal();

      // Renew a minute early. Waiting for expiry would mean every request made in the
      // last moments of a token's life races it, and the server allows no clock skew.
      const lifetime = new Date(response.expiresAt).getTime() - Date.now() - 60_000;

      renewal.current = setTimeout(
        () => void renewLater.current(),
        Math.max(lifetime, 30_000),
      );
    },
    [clearRenewal],
  );

  const forget = useCallback(() => {
    clearRenewal();
    setAccessToken(null);
    setUser(null);
  }, [clearRenewal]);

  /**
   * Exchanges the refresh cookie for a new access token.
   *
   * Returns false when there is no usable session — on first load that is simply
   * "nobody is signed in", which is not an error worth showing.
   */
  const renew = useCallback(async (): Promise<boolean> => {
    try {
      const response = await fetch(`${API_BASE_URL}/api/v1/auth/refresh`, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        // The refresh cookie is httpOnly, so it only travels if the request asks for
        // credentials. Without this the app can never restore a session.
        credentials: "include",
        body: "{}",
      });

      if (!response.ok) {
        forget();
        return false;
      }

      adopt((await response.json()) as AuthResponse);
      return true;
    } catch {
      // The API being unreachable is not a signed-out state, but there is nothing to
      // sign in with either, so the UI shows the login form and its error.
      forget();
      return false;
    }
  }, [adopt, forget]);

  useEffect(() => {
    renewLater.current = renew;
  });

  useEffect(() => {
    let cancelled = false;

    // The lint rule cannot see through an async function and assumes this sets state
    // during the effect. It does not: `renew` awaits a network round trip before it
    // touches state, which is the "subscribe to an external system, setState in the
    // callback" shape the rule exists to permit. Restructuring to satisfy the analyser
    // would mean deferring the session restore behind a timer for no reason.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    void renew().finally(() => {
      if (!cancelled) {
        setLoading(false);
      }
    });

    return () => {
      cancelled = true;
      clearRenewal();
    };
  }, [renew, clearRenewal]);

  // A 401 from any API call means the token was rejected -- revoked, or expired past
  // the renewal window. One attempt to renew, because the refresh cookie may still be
  // good and silently recovering is better than bouncing someone to a login form
  // mid-task; if that fails too, the session really is over.
  useEffect(() => {
    setUnauthorizedHandler(() => {
      void renew();
    });

    return () => setUnauthorizedHandler(null);
  }, [renew]);

  const signIn = useCallback(
    async (email: string, password: string, organizationId?: string) => {
      const response = await fetch(`${API_BASE_URL}/api/v1/auth/login`, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        credentials: "include",
        body: JSON.stringify({ email, password, organizationId }),
      });

      if (response.ok) {
        adopt((await response.json()) as AuthResponse);
        return {};
      }

      const problem = await response.json().catch(() => null);

      // Belonging to several organizations is not a failure: the API returns the list
      // and the form asks which one.
      if (response.status === 400 && problem?.organizations) {
        return { organizations: problem.organizations as Organization[] };
      }

      throw new ApiError(
        response.status,
        problem?.detail ??
          problem?.errors?.email?.[0] ??
          problem?.errors?.password?.[0] ??
          "Could not sign in.",
      );
    },
    [adopt],
  );

  const register = useCallback(
    async (input: {
      email: string;
      password: string;
      fullName?: string;
      organizationName: string;
    }) => {
      const response = await fetch(`${API_BASE_URL}/api/v1/auth/register`, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        credentials: "include",
        body: JSON.stringify(input),
      });

      if (!response.ok) {
        const problem = await response.json().catch(() => null);
        const firstError = problem?.errors
          ? Object.values(problem.errors as Record<string, string[]>)[0]?.[0]
          : null;

        throw new ApiError(
          response.status,
          firstError ?? problem?.detail ?? "Could not create the account.",
        );
      }

      adopt((await response.json()) as AuthResponse);
    },
    [adopt],
  );

  const signOut = useCallback(async () => {
    try {
      await fetch(`${API_BASE_URL}/api/v1/auth/logout`, {
        method: "POST",
        credentials: "include",
      });
    } finally {
      // Forget locally whatever the server said. A logout that failed server-side must
      // still clear this tab, or the user watches a dashboard they asked to leave.
      forget();
    }
  }, [forget]);

  const value = useMemo<AuthState>(
    () => ({ user, loading, signIn, register, signOut }),
    [user, loading, signIn, register, signOut],
  );

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth(): AuthState {
  const context = useContext(AuthContext);

  if (!context) {
    throw new Error("useAuth must be used inside an AuthProvider.");
  }

  return context;
}
