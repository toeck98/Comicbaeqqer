FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

COPY global.json Directory.Build.props Directory.Packages.props ComicBaeqqer.slnx ./
COPY src/ComicBaeqqer.Core/ComicBaeqqer.Core.csproj src/ComicBaeqqer.Core/
COPY src/ComicBaeqqer.Online/ComicBaeqqer.Online.csproj src/ComicBaeqqer.Online/
COPY src/ComicBaeqqer.Tagging/ComicBaeqqer.Tagging.csproj src/ComicBaeqqer.Tagging/
COPY src/ComicBaeqqer.Web/ComicBaeqqer.Web.csproj src/ComicBaeqqer.Web/
RUN dotnet restore src/ComicBaeqqer.Web/ComicBaeqqer.Web.csproj

COPY src/ src/
# The release workflow passes the version of the tag; it ends up in the assembly and is shown under Einstellungen > System.
# Do NOT pass --no-restore here: in .NET 11, Blazor framework static web assets (_framework/blazor.web.js) are only added to
# project.assets.json when .razor files are present during restore (the earlier restore layer still caches NuGet downloads).
ARG VERSION=0.1.0
RUN dotnet publish src/ComicBaeqqer.Web/ComicBaeqqer.Web.csproj -c Release --self-contained false -p:Version=$VERSION -o /app/publish \
    && test -f /app/publish/wwwroot/_framework/blazor.web.js \
    && rm -f /app/publish/appsettings.json

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
RUN apt-get update \
    && apt-get install -y --no-install-recommends 7zip libfontconfig1 \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app
COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://+:8080
ENV ComicBaeqqer__DataDirectory=/data
ENV ComicBaeqqer__Tools__SevenZip__Path=/usr/bin/7zz

RUN mkdir -p /data /comics
VOLUME ["/data", "/comics"]
EXPOSE 8080

ENTRYPOINT ["dotnet", "ComicBaeqqer.Web.dll"]
