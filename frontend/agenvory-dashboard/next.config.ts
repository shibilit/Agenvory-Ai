import type { NextConfig } from "next";

const config: NextConfig = {
  // The dashboard talks to the .NET API over CORS rather than proxying through Next.
  // One transport for everything: the SignalR hub needs a direct connection anyway, so
  // proxying the REST calls would mean two different paths to the same origin and two
  // places for a base URL to be wrong.
  reactStrictMode: true,
  typedRoutes: true,
  // Traces the dependencies the server actually reaches and emits a self-contained
  // bundle, so the container image carries that rather than the whole node_modules
  // tree. Only used by docker/dashboard.Dockerfile; `npm run dev` is unaffected.
  output: "standalone",
};

export default config;
