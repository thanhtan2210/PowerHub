# syntax=docker/dockerfile:1
# Build context: src/frontend.
# The build stage runs on the builder's own architecture: the output is static files.
FROM --platform=$BUILDPLATFORM node:24.21.0-alpine AS build
WORKDIR /app
COPY package.json package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY . .
RUN npm run build

# The official image, because nginx-unprivileged still ships an nginx with known Critical vulnerabilities.
FROM nginx:1.30.9-alpine3.24
# Apply Alpine security fixes published after the base image was built, then make nginx run as a
# non-root user: it writes only to /tmp, so the root filesystem can stay read-only.
RUN apk upgrade --no-cache \
    && sed -i '/^user /d' /etc/nginx/nginx.conf \
    && sed -i 's,^pid .*,pid /tmp/nginx.pid;,' /etc/nginx/nginx.conf \
    && sed -i '/^http {/a \    client_body_temp_path /tmp/client_temp;\n    proxy_temp_path /tmp/proxy_temp;\n    fastcgi_temp_path /tmp/fastcgi_temp;\n    uwsgi_temp_path /tmp/uwsgi_temp;\n    scgi_temp_path /tmp/scgi_temp;' /etc/nginx/nginx.conf \
    && grep -q '^pid /tmp/nginx.pid;' /etc/nginx/nginx.conf \
    && grep -q 'client_body_temp_path /tmp' /etc/nginx/nginx.conf
USER 101
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /app/dist /usr/share/nginx/html
EXPOSE 8080
