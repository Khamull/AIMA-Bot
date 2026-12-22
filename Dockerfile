FROM mcr.microsoft.com/playwright/dotnet:v1.57.0-noble AS runtime
WORKDIR /app

RUN curl --fail --silent --show-error --location https://dot.net/v1/dotnet-install.sh --output /tmp/dotnet-install.sh \
    && bash /tmp/dotnet-install.sh --install-dir /usr/share/dotnet --channel 9.0 \
    && rm /tmp/dotnet-install.sh

COPY . .
RUN dotnet publish AIMA-Bot/AIMA-Bot.csproj --configuration Release --output /app/publish

ENV AIMA_DOCKER_MODE=true \
    AIMA_CONFIG_VAULT=/data/config.enc \
    AIMA_STATE_FILE=/data/state.json \
    PLAYWRIGHT_BROWSERS_PATH=/ms-playwright \
    DOTNET_EnableDiagnostics=0

VOLUME ["/data"]
ENTRYPOINT ["dotnet", "/app/publish/AIMA-Bot.dll"]
