# syntax=docker/dockerfile:1

# The builder tag is pinned to an exact version so a rebuild is reproducible; the runtime
# tag floats on the major so it picks up security patches. Same split as the .NET images.
FROM node:26.14.0-bookworm-slim AS build
WORKDIR /src

# Next.js phones home with anonymous build telemetry by default. This is a self-hosted
# tool: nothing about this build is Vercel's business.
ENV NEXT_TELEMETRY_DISABLED=1

# Install sees only the manifest and the lockfile, so editing source does not invalidate
# the install layer. `npm ci` fails if package.json and the lockfile disagree.
COPY package.json package-lock.json ./
RUN npm ci

COPY . .
RUN npm run build

# The standalone output bundles only the files the server actually loads, so the runtime
# image carries no npm, no lockfile and no dev dependencies.
FROM node:26-bookworm-slim AS final
WORKDIR /app

ENV NODE_ENV=production \
    NEXT_TELEMETRY_DISABLED=1 \
    PORT=3000 \
    HOSTNAME=0.0.0.0

# `node` (uid 1000) ships with the base image. The app never runs as root.
COPY --from=build --chown=node:node /src/.next/standalone ./
COPY --from=build --chown=node:node /src/.next/static ./.next/static

USER node
EXPOSE 3000
CMD ["node", "server.js"]
