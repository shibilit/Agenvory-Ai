# The Next.js console.
#
# Build from the repository root:
#   docker build -f docker/dashboard.Dockerfile -t agenvory-dashboard .
#
# NEXT_PUBLIC_API_BASE_URL is a BUILD argument, not a runtime variable. Next inlines
# NEXT_PUBLIC_* into the client bundle at build time, so the image is bound to one API
# address and a different environment needs a different build. That is a real
# constraint of this approach rather than an oversight; the alternative is fetching the
# address at runtime from an endpoint the page can always reach, which is worth doing
# the first time one image genuinely has to serve two environments.

FROM node:22-alpine AS deps
WORKDIR /app

# Lockfile only, so this layer survives any source change.
COPY frontend/agenvory-dashboard/package.json frontend/agenvory-dashboard/package-lock.json ./
RUN npm ci

FROM node:22-alpine AS build
WORKDIR /app

ARG NEXT_PUBLIC_API_BASE_URL=http://localhost:5080
ENV NEXT_PUBLIC_API_BASE_URL=${NEXT_PUBLIC_API_BASE_URL}

COPY --from=deps /app/node_modules ./node_modules
COPY frontend/agenvory-dashboard/ ./

# Telemetry off: a build should not phone anywhere.
ENV NEXT_TELEMETRY_DISABLED=1
RUN npm run build

FROM node:22-alpine AS runtime
WORKDIR /app

ENV NODE_ENV=production
ENV NEXT_TELEMETRY_DISABLED=1
ENV PORT=3000

# node:alpine ships a `node` user. Same reasoning as the .NET images.
USER node

# Standalone output: the server plus only the dependencies it actually reached, rather
# than the whole node_modules tree.
COPY --from=build --chown=node:node /app/.next/standalone ./
COPY --from=build --chown=node:node /app/.next/static ./.next/static
COPY --from=build --chown=node:node /app/public ./public

EXPOSE 3000

CMD ["node", "server.js"]
