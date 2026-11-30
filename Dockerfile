FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Install Node.js & npm so Pixcii.csproj's Tailwind CSS build target runs cleanly
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl ca-certificates gnupg \
    && curl -fsSL https://deb.nodesource.com/setup_22.x | bash - \
    && apt-get install -y --no-install-recommends nodejs \
    && rm -rf /var/lib/apt/lists/*

COPY package.json package-lock.json ./
RUN npm ci

COPY Pixcii.csproj ./
RUN dotnet restore

COPY . .
RUN dotnet publish -c Release -o /app/publish --no-restore \
    && if [ ! -f /app/publish/wwwroot/_framework/blazor.web.js ]; then \
         mkdir -p /app/publish/wwwroot/_framework && \
         BLAZOR_JS=$(find /usr/share/dotnet /root/.nuget -name "blazor.web.js" 2>/dev/null | head -n 1) && \
         test -n "$BLAZOR_JS" && \
         cp "$BLAZOR_JS" /app/publish/wwwroot/_framework/blazor.web.js; \
       fi \
    && test -f /app/publish/wwwroot/_framework/blazor.web.js

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

RUN apt-get update \
    && apt-get install -y --no-install-recommends libgssapi-krb5-2 \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish .

ENV ASPNETCORE_ENVIRONMENT=Production
EXPOSE 8080

CMD ["sh", "-c", "ASPNETCORE_HTTP_PORTS=${PORT:-8080} exec dotnet Pixcii.dll"]
