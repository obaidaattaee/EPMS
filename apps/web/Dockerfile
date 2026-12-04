# syntax=docker/dockerfile:1
# Build context is the repository root (pnpm workspace).
FROM node:22-alpine AS build
RUN corepack enable
WORKDIR /repo
# true only for local/CI stacks: includes /dev/design-kit and /dev/sample. Release images keep the default.
ARG VITE_DEV_ROUTES=false
ENV VITE_DEV_ROUTES=$VITE_DEV_ROUTES
COPY . .
RUN pnpm install --frozen-lockfile && pnpm --filter @epms/web build

FROM nginx:1.27-alpine
COPY apps/web/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /repo/apps/web/dist /usr/share/nginx/html
