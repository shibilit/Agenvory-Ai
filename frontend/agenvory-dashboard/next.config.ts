import type { NextConfig } from "next";

const config: NextConfig = {
  // The dashboard talks to the .NET API over CORS rather than proxying through Next.
  // One transport for everything: the SignalR hub needs a direct connection anyway, so
  // proxying the REST calls would mean two different paths to the same origin and two
  // places for a base URL to be wrong.
  reactStrictMode: true,
  typedRoutes: true,
};

export default config;
