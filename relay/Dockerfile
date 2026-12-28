FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Relay.csproj Program.cs ./
RUN dotnet publish Relay.csproj -c Release -o /out
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out .
USER app
CMD ["sh","-c","exec dotnet Relay.dll --urls http://0.0.0.0:${PORT:-8080}"]
