# gannet's web host, with the gannet command alongside it at /app/cli.
# Central package management means the whole repository is copied so restore sees
# Directory.Packages.props and Directory.Build.props.
# Multi-arch: linux/amd64 for most hosts, linux/arm64 for the DGX Spark and other Arm
# machines. The SDK stage runs on the build machine's own platform and cross-publishes
# for the target.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG TARGETARCH
WORKDIR /src
COPY . .
RUN dotnet publish src/Gannet.Web/Gannet.Web.csproj -c Release -a $TARGETARCH -o /app/web \
 && dotnet publish src/Gannet.Cli/Gannet.Cli.csproj -c Release -a $TARGETARCH -o /app/cli

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/web .
COPY --from=build /app/cli /app/cli
COPY --from=build /src/LICENSE /src/THIRD-PARTY-NOTICES.md /app/
COPY --from=build /src/licences /app/licences
ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_gcServer=0 \
    Gannet__Storage__Path=/data
RUN mkdir -p /data && chown "$APP_UID" /data
VOLUME /data
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Gannet.Web.dll"]
