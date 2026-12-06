# syntax=docker/dockerfile:1
# Build context is the repository root (pnpm workspace): the server shares the content schema with the web editor (@epms/editor).
FROM node:22-alpine
RUN corepack enable
WORKDIR /repo
COPY . .
RUN pnpm install --frozen-lockfile --filter @epms/collab... && chown -R node /repo/apps/collab
WORKDIR /repo/apps/collab
ENV NODE_ENV=production PORT=1234
USER 1000
EXPOSE 1234
CMD ["pnpm", "start"]
