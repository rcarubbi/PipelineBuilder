FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY backend/ backend/
RUN dotnet publish backend/src/PipelineBuilder.Presentation/PipelineBuilder.Presentation.csproj \
    --configuration Release \
    --output /app/publish \
    --no-self-contained
RUN dotnet publish backend/src/PipelineBuilder.Cli/PipelineBuilder.Cli.csproj \
    --configuration Release \
    --output /app/cli \
    --no-self-contained

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build --chown=app:app /app/publish .
COPY --from=build --chown=app:app /app/cli ./cli
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "PipelineBuilder.Presentation.dll"]
