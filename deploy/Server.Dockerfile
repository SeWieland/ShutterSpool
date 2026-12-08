FROM node:26.14.0-bookworm-slim@sha256:c54438ba7af5c051f986abcbd084d07111a0c442343f3c27941806a4dddcb57c AS web
WORKDIR /source/src/ShutterSpool.Web
COPY src/ShutterSpool.Web/package*.json ./
RUN npm install --global --ignore-scripts "npm@$(node -p 'require("./package.json").engines.npm')" && \
    npm ci --engine-strict --ignore-scripts
COPY src/ShutterSpool.Web/ ./
COPY tools/generate-attribution.mjs /source/tools/generate-attribution.mjs
COPY deploy/images/compose.yaml /source/deploy/images/compose.yaml
COPY THIRD-PARTY-NOTICES.md /source/THIRD-PARTY-NOTICES.md
RUN npm run build && test -s /source/src/ShutterSpool.Server/wwwroot/WEB-DEPENDENCY-NOTICES.md

FROM mcr.microsoft.com/dotnet/sdk:11.0.100-resolute@sha256:df45bb838cf806ad4436aac1bf2246187824dd6b87c7c6d08b35238a33a57112 AS build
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

FROM mcr.microsoft.com/dotnet/aspnet:11.0.0-resolute-chiseled-extra@sha256:7155f29d8f7a7e45497d1b47ff8ea880919f1a8879d02368cd63bec71ef8d5f0
WORKDIR /app
COPY --from=build --chown=1654:1654 /out/ ./
COPY LICENSE ./
COPY --from=web /source/artifacts/attribution/THIRD-PARTY-NOTICES.md /source/artifacts/attribution/sftpgo.json ./
ARG VERSION
ARG COMMIT
LABEL org.opencontainers.image.version=$VERSION org.opencontainers.image.revision=$COMMIT
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "ShutterSpool.Server.dll"]
