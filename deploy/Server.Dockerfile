FROM node:26.15.1-bookworm-slim@sha256:91800df00693b328158b9ed5ed77eb28d63afdba500fed37789eed57dc17e214 AS web
WORKDIR /source/src/ShutterSpool.Web
COPY src/ShutterSpool.Web/package*.json ./
RUN npm install --global --ignore-scripts "npm@$(node -p 'require("./package.json").engines.npm')" && \
    npm ci --engine-strict --ignore-scripts
COPY src/ShutterSpool.Web/ ./
COPY tools/build-git.mjs /source/tools/build-git.mjs
COPY tools/generate-attribution.mjs /source/tools/generate-attribution.mjs
COPY deploy/images/compose.yaml /source/deploy/images/compose.yaml
COPY THIRD-PARTY-NOTICES.md /source/THIRD-PARTY-NOTICES.md
ARG VERSION
ARG COMMIT
RUN test -n "$VERSION" && test -n "$COMMIT" && \
    SHUTTERSPOOL_RELEASE_VERSION="$VERSION" SHUTTERSPOOL_SOURCE_COMMIT="$COMMIT" npm run build && \
    test -s /source/src/ShutterSpool.Server/wwwroot/WEB-DEPENDENCY-NOTICES.md

WORKDIR /source/src/ShutterSpool.Operations.Web
COPY src/ShutterSpool.Operations.Web/package*.json ./
RUN npm ci --engine-strict --ignore-scripts
COPY src/ShutterSpool.Operations.Web/ ./
RUN npm run build && test -s .output/public/index.html && test -s .output/public/WEB-DEPENDENCY-NOTICES.md

FROM mcr.microsoft.com/dotnet/sdk:11.0.101-resolute@sha256:6a14ece77c00a311b43289dd63ba7ae5aec70242374648fb9c32e629a1434f7d AS build
WORKDIR /source
COPY Directory.Build.props Directory.Packages.props global.json ./
COPY src/ShutterSpool.Domain/ src/ShutterSpool.Domain/
COPY src/ShutterSpool.Application/ src/ShutterSpool.Application/
COPY src/ShutterSpool.Infrastructure/ src/ShutterSpool.Infrastructure/
COPY src/ShutterSpool.ServiceDefaults/ src/ShutterSpool.ServiceDefaults/
COPY src/ShutterSpool.Server/ src/ShutterSpool.Server/

COPY tools/collect-dotnet-notices.cs tools/collect-dotnet-notices.cs
COPY tools/dotnet-notices/ tools/dotnet-notices/
COPY --from=web /source/src/ShutterSpool.Server/wwwroot/ src/ShutterSpool.Server/wwwroot/
ARG VERSION
ARG COMMIT
RUN test -n "$VERSION" && test -n "$COMMIT" && \
    dotnet restore src/ShutterSpool.Server --locked-mode && \
    dotnet publish src/ShutterSpool.Server --no-restore -c Release -o /out \
      -p:OpenApiGenerateDocuments=false -p:Version="$VERSION" -p:SourceRevisionId="$COMMIT" && \
    dotnet run --file tools/collect-dotnet-notices.cs -- /out/ShutterSpool.Server.deps.json \
      /root/.nuget/packages tools/dotnet-notices /out/licenses/dotnet

FROM mcr.microsoft.com/dotnet/aspnet:11.0.1-resolute-chiseled-extra@sha256:d593c0a912867bbc887bc558ac2dce9bee7d78a37d9be693bec77e45a8a00d33
WORKDIR /app
COPY --from=build --chown=1654:1654 /out/ ./
COPY --from=web /source/src/ShutterSpool.Operations.Web/.output/public/ ./operations-ui/
COPY LICENSE ./
COPY --from=web /source/artifacts/attribution/THIRD-PARTY-NOTICES.md /source/artifacts/attribution/sftpgo.json ./
ARG VERSION
ARG COMMIT
LABEL org.opencontainers.image.version=$VERSION org.opencontainers.image.revision=$COMMIT
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "ShutterSpool.Server.dll"]
