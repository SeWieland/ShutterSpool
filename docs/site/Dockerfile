FROM nginx/nginx-unprivileged:1.30.8-alpine@sha256:00dd7b9d89a7683b2681184cbaa9535aa98d93d3a138ddd9ad323a16f000e35c
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY .output/public/ /srv/manual/
USER 101:101
