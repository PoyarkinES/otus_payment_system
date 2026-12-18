FROM node:22-bookworm-slim AS build
WORKDIR /src
COPY Client/package.json Client/package-lock.json ./
RUN npm ci
COPY Client/ ./
ARG VITE_API_BASE_URL=https://62.113.102.140.nip.io
ENV VITE_API_BASE_URL=$VITE_API_BASE_URL
RUN npm run build

FROM nginx:1.27-alpine
COPY Client/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /src/dist /usr/share/nginx/html
EXPOSE 80